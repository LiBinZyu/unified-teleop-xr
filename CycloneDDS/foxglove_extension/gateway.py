"""Bridge the existing UTXR DDS topics to a Foxglove WebSocket connection."""

import argparse
import ctypes as C
from dataclasses import dataclass
import ipaddress
import json
import os
from pathlib import Path
import platform
from queue import Empty, Full, Queue
import socket
import sys
import sysconfig
import time

import foxglove
from foxglove.websocket import Capability, Service, ServiceSchema
import psutil

if __package__:
    from . import _dds as dds
    from .gateway_messages import Telemetry, json_channel, message_schema
else:
    sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "subscriber"))
    import bridge as dds
    from gateway_messages import Telemetry, json_channel, message_schema


STATUS = "/utxr/gateway/status"
CONFIGURE = "/utxr/gateway/configure"


def interfaces():
    statistics = psutil.net_if_stats()
    result = []
    for name, entries in psutil.net_if_addrs().items():
        if name not in statistics or not statistics[name].isup:
            continue
        for entry in entries:
            if entry.family != socket.AF_INET:
                continue
            address = ipaddress.IPv4Address(entry.address)
            if not (address.is_unspecified or address.is_multicast or address.is_reserved):
                result.append({"name": name, "address": str(address), "loopback": address.is_loopback,
                               "link_local": address.is_link_local})
    return sorted(result, key=lambda item: (
        item["loopback"], item["link_local"], item["name"].casefold(), ipaddress.IPv4Address(item["address"]),
    ))


@dataclass(frozen=True)
class Settings:
    domain: int = 0
    address: str = ""

    def __post_init__(self):
        if type(self.domain) is not int or not 0 <= self.domain <= 232:
            raise ValueError("Domain ID must be an integer from 0 to 232.")
        if not isinstance(self.address, str) or (self.address and str(ipaddress.IPv4Address(self.address)) != self.address):
            raise ValueError("Select a local IPv4 address or Automatic.")


def bind_addresses(settings, available):
    if settings.address:
        if any(item["address"] == settings.address for item in available):
            return (settings.address,)
        raise ValueError(f"{settings.address} is no longer on an active local interface.")
    addresses = [item["address"] for item in available if not item["loopback"]]
    if not addresses:
        addresses = [item["address"] for item in available if item["loopback"]]
    if not addresses:
        raise ValueError("No active IPv4 interface is available.")
    return tuple(dict.fromkeys(addresses))


def cyclone_config(addresses, peer=None):
    nic = "".join(f'<NetworkInterface address="{address}"/>' for address in addresses)
    peers = f'<Peers><Peer address="{peer}"/></Peers>' if peer else ""
    multicast = "false" if all(ipaddress.IPv4Address(address).is_loopback for address in addresses) else "default"
    return (f'<CycloneDDS><Domain id="any"><General><Interfaces>{nic}</Interfaces>'
            f'<AllowMulticast>{multicast}</AllowMulticast></General><Discovery>'
            f'<ParticipantIndex>auto</ParticipantIndex>{peers}</Discovery></Domain></CycloneDDS>')


class Native(dds.Native):
    def __init__(self, path):
        super().__init__(path)
        self.set_environment = None
        if sys.platform == "win32":
            try:
                self.set_environment = C.CDLL(str(path.parent / "ddsc.dll")).ddsrt_setenv
                self.set_environment.argtypes = [C.c_char_p, C.c_char_p]
                self.set_environment.restype = C.c_int32
            except (AttributeError, OSError):
                pass

    def open_domain(self, domain, config):
        xml = config.encode()
        if self.set_environment is not None:
            dds.check(self.set_environment(b"CYCLONEDDS_URI", xml), "set DDS configuration")
        elif sys.platform == "win32":
            # The plugin also supports DLLs with no separately loaded ddsc.dll.
            if len(xml) >= 1024:
                raise RuntimeError("Too many interfaces for this plugin build. Select one IPv4 address.")
            dds.check(self.init(domain, xml), "create DDS participant")
            return
        else:
            os.environ["CYCLONEDDS_URI"] = config
        dds.check(self.init(domain, None), "create DDS participant")


class Gateway:
    def __init__(self, native, settings, peer, configurable):
        self.native = native
        self.settings = settings
        self.peer = peer
        self.configurable = configurable
        self.requests = Queue(maxsize=1)
        self.telemetry = Telemetry(dds)
        self.status = json_channel(STATUS, "utxr.GatewayStatus", {
            "domain": {"type": "integer"}, "interface": {"type": "string"}, "state": {"type": "string"},
            "hostname": {"type": "string"}, "platform": {"type": "string"}, "configurable": {"type": "boolean"},
            "matched_topics": {"type": "integer"}, "active_topics": {"type": "array", "items": {"type": "string"}},
            "matched_channels": {"type": "array", "items": {"type": "string"}},
            "interfaces": {"type": "array", "items": {"type": "object", "properties": {
                "address": {"type": "string"}, "name": {"type": "string"}, "loopback": {"type": "boolean"},
                "link_local": {"type": "boolean"}, "bound": {"type": "boolean"},
            }}}, "request": {"type": "string"}, "request_error": {"type": "string"}, "error": {"type": "string"},
        })
        self.readers = []
        self.addresses = ()
        self.available = []
        self.last_seen = {}
        self.error = ""
        self.request_id = ""
        self.request_error = ""

    def service(self):
        return Service(CONFIGURE, schema=ServiceSchema("utxr.GatewayConfiguration",
            request=message_schema("utxr.GatewayRequest", {
                "domain": {"type": "integer"}, "interface": {"type": "string"}, "request": {"type": "string"},
            }), response=message_schema("utxr.GatewayReply", {
                "success": {"type": "boolean"}, "message": {"type": "string"},
            })), handler=self.configure)

    def configure(self, request):
        try:
            if not self.configurable:
                raise ValueError("Configure DDS settings on the gateway host.")
            if request.encoding != "json" or len(request.payload) > 1024:
                raise ValueError("Expected a JSON gateway settings request.")
            message = json.loads(request.payload)
            if not isinstance(message, dict):
                raise ValueError("Expected gateway settings.")
            token = message.get("request")
            if not isinstance(token, str) or not 1 <= len(token) <= 80:
                raise ValueError("Request identifier is invalid.")
            settings = Settings(message.get("domain"), message.get("interface"))
            self.requests.put_nowait((token, settings))
        except Full:
            return b'{"success":false,"message":"Another configuration is pending."}'
        except (ValueError, UnicodeError) as error:
            return json.dumps({"success": False, "message": str(error)}).encode()
        return b'{"success":true,"message":"Queued"}'

    def close_readers(self):
        for reader in self.readers:
            reader.close()
        self.readers.clear()
        self.native.shutdown()
        self.last_seen.clear()
        self.telemetry.clear()
        self.addresses = ()

    def open_readers(self, settings, addresses):
        self.native.open_domain(settings.domain, cyclone_config(addresses, self.peer))
        for name, kind, qos in dds.channels():
            self.readers.append(dds.Reader(self.native, name, kind, qos))
        self.settings, self.addresses = settings, addresses

    def apply(self, settings):
        previous, previous_addresses = self.settings, self.addresses
        addresses = bind_addresses(settings, self.available)
        if self.readers and (settings, addresses) == (previous, previous_addresses):
            return
        self.close_readers()
        try:
            self.open_readers(settings, addresses)
        except (OSError, RuntimeError) as error:
            self.close_readers()
            if previous_addresses:
                try:
                    self.open_readers(previous, previous_addresses)
                except (OSError, RuntimeError) as rollback:
                    self.close_readers()
                    raise RuntimeError(f"{error}. Restoring the previous setup also failed: {rollback}.") from error
            raise

    def refresh(self):
        self.available = interfaces()
        try:
            token, settings = self.requests.get_nowait()
        except Empty:
            settings, token = self.settings, ""
        try:
            self.apply(settings)
        except (OSError, ValueError, RuntimeError) as error:
            if token:
                self.request_error = str(error)
            if not token or not self.readers:
                self.error = str(error)
            if not token and self.readers and not set(self.addresses).intersection(
                    item["address"] for item in self.available):
                self.close_readers()
        else:
            self.error = ""
            if token:
                self.request_error = ""
        if token:
            self.request_id = token

    def heartbeat(self):
        now = time.monotonic()
        matched = {reader.name for reader in self.readers if self.native.get_matched_publications(reader.handle) > 0}
        self.telemetry.repeat_tracking(matched)
        active = sorted(f"/xr/{name}" for name, received in self.last_seen.items() if now - received < 3)
        state = "error" if not self.readers else "active" if active else "discovered" if matched else "waiting"
        self.status.log({
            "domain": self.settings.domain, "interface": self.settings.address, "state": state,
            "hostname": socket.gethostname(), "platform": f"{platform.system()} {platform.machine()}",
            "configurable": self.configurable, "matched_topics": len(matched), "active_topics": active,
            "matched_channels": sorted(f"/xr/{name}" for name in matched),
            "interfaces": [{**item, "bound": item["address"] in self.addresses} for item in self.available],
            "request": self.request_id, "request_error": self.request_error, "error": self.error,
        })

    def run(self):
        next_heartbeat = 0.0
        while True:
            now = time.monotonic()
            if now >= next_heartbeat:
                self.refresh()
                self.heartbeat()
                next_heartbeat = now + 1
            try:
                for reader in self.readers:
                    sample = reader.take()
                    if sample is not None:
                        self.last_seen[reader.name] = now
                        self.telemetry.log(reader, sample)
            except RuntimeError as error:
                self.error = str(error)
                self.close_readers()
                self.heartbeat()
            self.telemetry.flush_scene()
            time.sleep(max(0.001, 1 / 60 - (time.monotonic() - now)))


def native_path(override):
    if override is not None:
        return override.expanduser().resolve()
    source = Path(__file__).resolve().parent
    root = source.parent
    windows_x64 = sys.platform == "win32" and sysconfig.get_platform() == "win-amd64"
    filename = {"win32": "cdds_plugin.dll", "darwin": "libcdds_plugin.dylib"}.get(sys.platform, "libcdds_plugin.so")
    packaged = source / "native"
    if packaged.is_dir():
        machine = platform.machine().lower()
        if sys.platform == "win32":
            if not windows_x64:
                raise RuntimeError("Use x64 Python on Windows. Windows ARM64 can run it under x64 emulation.")
            architecture = "x64"
        else:
            architecture = {"x86_64": "x64", "amd64": "x64", "aarch64": "arm64", "arm64": "arm64"}.get(machine)
        if architecture is None or C.sizeof(C.c_void_p) != 8 or hasattr(sys, "getandroidapilevel"):
            raise RuntimeError(f"No packaged DDS runtime for {sys.platform} {machine}.")
        target = f"{sys.platform}-{architecture}"
        path = packaged / target / filename
        if not path.is_file():
            raise RuntimeError(f"This package has no DDS runtime for {target}; use a build for that host.")
        return path
    if windows_x64:
        runtime = root / "subscriber" / "runtime" / "cdds_plugin.dll"
        if runtime.is_file():
            return runtime
        return root.parent / "Assets/CycloneDDS/Plugins/Windows/x86_64/cdds_plugin.dll"
    return root / "subscriber" / "runtime" / filename


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--domain", type=int, default=0, help="DDS Domain ID (default: 0)")
    parser.add_argument("--interface", default="", help="Gateway IPv4 to bind (default: active IPv4 interfaces)")
    parser.add_argument("--peer", type=ipaddress.IPv4Address, help="Optional headset IPv4 for mutual unicast discovery")
    parser.add_argument("--host", type=ipaddress.IPv4Address, default=ipaddress.IPv4Address("127.0.0.1"),
                        help="Foxglove WebSocket bind address. DDS listens independently.")
    parser.add_argument("--port", type=int, default=8766)
    parser.add_argument("--library", type=Path, help="Native cdds_plugin library built for this host and Python ABI")
    args = parser.parse_args()
    if not 1 <= args.port <= 65535:
        parser.error("Port must be 1–65535.")
    try:
        settings = Settings(args.domain, args.interface)
        native = Native(native_path(args.library))
    except (ValueError, AttributeError, OSError, RuntimeError) as error:
        parser.exit(1, f"{error}\nUse --library with the host's CycloneDDS plugin if needed.\n")
    try:
        gateway = Gateway(native, settings, args.peer, args.host.is_loopback)
        server = foxglove.start_server(name="UTXR DDS gateway", host=str(args.host), port=args.port,
            supported_encodings=["json"], capabilities=[Capability.Services] if gateway.configurable else [],
            services=[gateway.service()] if gateway.configurable else [])
        try:
            print(f"Foxglove: ws://{args.host}:{server.port} | DDS domain {settings.domain}", flush=True)
            gateway.run()
        finally:
            server.stop()
            gateway.close_readers()
    except KeyboardInterrupt:
        pass
    finally:
        native.close()


if __name__ == "__main__":
    main()
