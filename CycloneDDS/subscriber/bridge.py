"""Read-only Cyclone DDS gateway. Serves the viewer and its HTTP event stream."""

import argparse
import ctypes as C
from dataclasses import dataclass
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import ipaddress
import json
import math
import os
from pathlib import Path
import shutil
import socket
import sys
from threading import Event, Lock, Thread
import time
from xml.sax.saxutils import quoteattr

try:
    import psutil
except ImportError:
    psutil = None


ROOT = Path(__file__).resolve().parent
BUNDLE = ROOT / ".web-build" / "viewer.js"

UINT32, ARRAY, POSE, TWIST_STAMPED, JOY = 14, 17, 29, 33, 50
SENSOR_DATA, RELIABLE, TRANSIENT = 0, 1, 2
BODY_TOPIC = "body/poses"
GOAL_TOPIC = "goal_pose"


def channels():
    yield "head/pose", POSE, SENSOR_DATA
    yield "head/velocity", TWIST_STAMPED, SENSOR_DATA
    yield "head/tracking_state", UINT32, TRANSIENT
    yield "eye/pose", POSE, SENSOR_DATA
    yield "eye/tracking_state", UINT32, TRANSIENT
    for side in ("left", "right"):
        for kind in ("controller", "hand"):
            label = f"{side}/{kind}"
            if kind == "controller":
                yield f"{label}_pose", POSE, SENSOR_DATA
            else:
                yield f"{label}_joints", ARRAY, SENSOR_DATA
            yield f"{label}_velocity", TWIST_STAMPED, SENSOR_DATA
            yield f"{label}_tracking_state", UINT32, TRANSIENT
    yield "controller/input", JOY, RELIABLE
    yield BODY_TOPIC, ARRAY, SENSOR_DATA
    yield GOAL_TOPIC, POSE, RELIABLE


class Header(C.Structure):
    _fields_ = [("sec", C.c_int32), ("nanosec", C.c_uint32), ("frame", C.c_void_p)]


class Sequence(C.Structure):
    _fields_ = [
        ("maximum", C.c_uint32), ("length", C.c_uint32),
        ("buffer", C.c_void_p), ("release", C.c_bool),
    ]

    def values(self, item, limit):
        count = min(self.length, limit)
        if not count or not self.buffer:
            return []
        return list(C.cast(self.buffer, C.POINTER(item * count)).contents)


class Layout(C.Structure):
    _fields_ = [("dim", Sequence), ("data_offset", C.c_uint32)]


class FloatArray(C.Structure):
    _fields_ = [("layout", Layout), ("data", Sequence)]


class Joy(C.Structure):
    _fields_ = [("header", Header), ("axes", Sequence), ("buttons", Sequence)]


def finite(values):
    return [value if math.isfinite(value) else None for value in values]


def check(result, operation):
    if result < 0:
        raise RuntimeError(f"{operation}: DDS error {result}")
    return result


def library_path(override):
    if override:
        return override.expanduser().resolve()
    runtime = ROOT / "runtime"
    if sys.platform == "win32":
        filename = "cdds_plugin.dll"
        unity = ROOT.parents[1] / "Assets/CycloneDDS/Plugins/Windows/x86_64"
        if not (runtime / filename).exists() and (unity / filename).exists():
            runtime.mkdir(exist_ok=True)
            for name in ("ddsc.dll", filename):
                shutil.copy2(unity / name, runtime / name)
    elif sys.platform == "darwin":
        filename = "libcdds_plugin.dylib"
    else:
        filename = "libcdds_plugin.so"
    return runtime / filename


class Native:
    def __init__(self, path):
        if not path.is_file():
            raise RuntimeError(f"DDS plugin not found: {path}. See README.md or use --library.")
        self.search_dir = os.add_dll_directory(str(path.parent)) if sys.platform == "win32" else None
        try:
            self.dll = C.CDLL(str(path))
            self.bind("init", C.c_int, C.c_int, C.c_char_p)
            self.bind("shutdown", None)
            for kind in ("subscriber", "publisher"):
                self.bind(f"create_{kind}", C.c_int, C.c_char_p, C.c_int, C.c_int)
            self.bind("destroy_entity", None, C.c_int)
            self.bind("sample_size", C.c_size_t, C.c_int)
            self.bind("sample_alloc", C.c_void_p, C.c_int)
            self.bind("sample_free", None, C.c_int, C.c_void_p)
            self.bind("take_raw", C.c_int, C.c_int, C.c_void_p, C.c_size_t)
            self.bind("take_uint32", C.c_int, C.c_int, C.POINTER(C.c_uint32))
            self.bind("get_matched_publications", C.c_int, C.c_int)
            for kind in ("pose", "twist"):
                self.bind(f"take_{kind}_stamped", C.c_int, C.c_int, C.POINTER(C.c_int64),
                          C.c_char_p, C.c_int, C.POINTER(C.c_double), C.POINTER(C.c_double))
        except (OSError, AttributeError):
            self.close()
            raise

    def bind(self, name, returns, *arguments):
        function = getattr(self.dll, f"cdds_{name}")
        function.restype = returns
        function.argtypes = arguments
        setattr(self, name, function)

    def close(self):
        if self.search_dir:
            self.search_dir.close()


class Reader:
    def __init__(self, native, name, kind, qos):
        self.native = native
        self.name, self.kind = name, kind
        self.buffer = None
        self.last_sample = None
        self.serial = 0
        self.stamp = C.c_int64()
        self.frame = C.create_string_buffer(256)
        self.first = (C.c_double * 3)()
        self.second = (C.c_double * (4 if kind == POSE else 3))()
        self.scalar = C.c_uint32()
        self.handle = check(native.create_subscriber(f"rt/xr/{name}".encode(), kind, qos), name)
        try:
            if kind in (JOY, ARRAY):
                self.struct = Joy if kind == JOY else FloatArray
                self.size = native.sample_size(kind)
                if self.size != C.sizeof(self.struct):
                    raise RuntimeError(f"{name}: plugin and bridge disagree on native message layout")
                self.buffer = native.sample_alloc(kind)
                if not self.buffer:
                    raise RuntimeError(f"{name}: sample allocation failed")
        except Exception:
            self.close()
            raise

    def close(self):
        if self.buffer:
            self.native.sample_free(self.kind, self.buffer)
        self.native.destroy_entity(self.handle)

    def take(self):
        if self.buffer:
            if not check(self.native.take_raw(self.handle, self.buffer, self.size), self.name):
                return None
            sample = self.struct.from_address(self.buffer)
            if self.kind == JOY:
                return {"axes": finite(sample.axes.values(C.c_float, 8)),
                        "buttons": sample.buttons.values(C.c_int32, 6)}
            length = 24 * 7 if self.name == BODY_TOPIC else 26 * 8
            return finite(sample.data.values(C.c_float, length + 1))
        if self.kind == UINT32:
            return (self.scalar.value if check(
                self.native.take_uint32(self.handle, C.byref(self.scalar)), self.name
            ) else None)
        function = self.native.take_pose_stamped if self.kind == POSE else self.native.take_twist_stamped
        if check(function(self.handle, C.byref(self.stamp), self.frame, len(self.frame),
                          self.first, self.second), self.name):
            return finite([*self.first, *self.second])
        return None

    def update(self, now, stale):
        # Reliable commands can queue up to ten samples. Bound work and send the latest.
        for _ in range(12 if self.kind == JOY or self.name == GOAL_TOPIC else 1):
            value = self.take()
            if value is None:
                break
            self.serial += 1
            self.last_sample = {"seq": self.serial, "data": value}
            self.received_at = now
        if self.last_sample is not None:
            expired = self.name != GOAL_TOPIC and now - self.received_at > stale
            if expired or not self.native.get_matched_publications(self.handle):
                self.last_sample = None
        return self.last_sample


def network_interfaces():
    if psutil is None:
        return []
    stats = psutil.net_if_stats()
    interfaces = {}
    for name, addresses in psutil.net_if_addrs().items():
        if name not in stats or not stats[name].isup:
            continue
        for entry in addresses:
            if entry.family == socket.AF_INET:
                address = ipaddress.IPv4Address(entry.address)
                if not (address.is_unspecified or address.is_multicast):
                    interfaces.setdefault(address, {"name": name, "address": str(address)})
    return [interfaces[address] for address in sorted(
        interfaces, key=lambda address: (address.is_loopback, interfaces[address]["name"].casefold(), address)
    )]


def discovery_config(address, peer):
    if address is None and peer is not None:
        return str(peer).encode()
    interface = (f"<General><Interfaces><NetworkInterface address={quoteattr(address)}/>"
                 "</Interfaces></General>" if address is not None else "")
    discovery = (f"<Discovery><Peers><Peer address={quoteattr(str(peer))}/>"
                 "</Peers></Discovery>" if peer is not None else "")
    return (f'<CycloneDDS xmlns="https://cdds.io/config"><Domain id="any">'
            f'{interface}{discovery}</Domain></CycloneDDS>').encode()


@dataclass
class Feed:
    domain: int
    native: Native
    stale: float
    peer: ipaddress.IPv4Address | ipaddress.IPv6Address | None
    custom_config: bool

    def __post_init__(self):
        self.lock = Lock()
        self.stop = Event()
        self.readers = []
        self.address = None
        self.generation = 0
        self.error = None
        self.set({})

    def set(self, streams):
        self.payload = json.dumps({
            "domain": self.domain, "generation": self.generation, "streams": streams, "error": self.error,
        }, separators=(",", ":"), allow_nan=False).encode()

    def open(self, address):
        configuration = None if self.custom_config else discovery_config(address, self.peer)
        try:
            check(self.native.init(self.domain, configuration), "create DDS participant")
            for name, kind, qos in channels():
                self.readers.append(Reader(self.native, name, kind, qos))
        except Exception:
            self.close()
            raise

    def close(self):
        for reader in self.readers:
            reader.close()
        self.readers.clear()
        self.native.shutdown()

    @property
    def network_lock(self):
        if self.custom_config:
            return "A custom Cyclone DDS configuration controls the network interface."
        if psutil is None:
            return "Install the subscriber Python requirements and restart the gateway to switch interfaces."
        return None

    def network_settings(self):
        interfaces = network_interfaces() if self.network_lock is None else []
        with self.lock:
            return {"address": self.address, "interfaces": interfaces, "locked": self.network_lock}

    def switch_interface(self, address):
        if self.network_lock is not None:
            raise ValueError(self.network_lock)
        if address is not None and address not in {item["address"] for item in network_interfaces()}:
            raise ValueError("This IPv4 address is not on an active gateway interface. Refresh the list.")
        with self.lock:
            if self.stop.is_set():
                raise RuntimeError("The gateway is shutting down.")
            if address == self.address and self.error is None:
                return
            previous = self.address
            self.generation += 1
            self.close()
            try:
                self.open(address)
            except RuntimeError as error:
                try:
                    self.open(previous)
                except RuntimeError as rollback:
                    self.error = f"Could not restore the previous DDS interface: {rollback}"
                else:
                    self.error = None
                self.set({})
                raise RuntimeError(
                    f"Could not switch DDS interface: {error}. {self.error or 'Previous selection restored.'}"
                ) from error
            self.address = address
            self.error = None
            self.set({})

    def poll(self):
        while not self.stop.is_set():
            now = time.monotonic()
            with self.lock:
                if self.error is None:
                    try:
                        active = {}
                        for reader in self.readers:
                            sample = reader.update(now, self.stale)
                            if sample is not None:
                                active[reader.name] = sample
                        self.set(active)
                    except Exception as error:
                        print(error, file=sys.stderr)
                        self.error = str(error)
                        self.set({})
            self.stop.wait(max(0, 1 / 30 - (time.monotonic() - now)))


def load_web_assets():
    try:
        bundle = BUNDLE.read_bytes()
    except FileNotFoundError as error:
        raise RuntimeError("Viewer bundle missing. Run npm ci and npm run build in subscriber first.") from error
    return {
        "/": ("text/html; charset=utf-8", (ROOT / "page.html.in").read_bytes()),
        "/style.css": ("text/css; charset=utf-8", (ROOT / "style.css").read_bytes()),
        "/viewer.js": ("text/javascript; charset=utf-8", bundle),
        "/assets/mosh_cmu_7516_f_lbs_10_207_0_v1.0.2.fbx": (
            "application/octet-stream", (ROOT / "assets/mosh_cmu_7516_f_lbs_10_207_0_v1.0.2.fbx").read_bytes()
        ),
    }


class Handler(BaseHTTPRequestHandler):
    def allowed_origin(self, required=False):
        host = self.headers.get("Host")
        origin = self.headers.get("Origin")
        return host in self.server.allowed_hosts and (
            origin == f"http://{host}" or (not required and origin is None)
        )

    def local_client(self):
        address = ipaddress.ip_address(self.client_address[0])
        return address.is_loopback or self.client_address[0] == self.server.server_address[0]

    def send_json(self, status, message):
        payload = json.dumps(message, separators=(",", ":")).encode()
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Cache-Control", "no-store")
        self.send_header("Content-Length", str(len(payload)))
        self.end_headers()
        self.wfile.write(payload)

    def do_GET(self):
        if not self.allowed_origin():
            self.send_error(403)
            return
        if self.path == "/api/network":
            if not self.local_client():
                self.send_json(403, {"error": "Open the viewer on the gateway host to switch interfaces."})
                return
            try:
                settings = self.server.feed.network_settings()
            except OSError as error:
                self.send_json(500, {"error": f"Cannot list gateway interfaces: {error}"})
            else:
                self.send_json(200, settings)
            return
        if self.path == "/events":
            self.send_events()
            return
        asset = self.server.web_assets.get(self.path)
        if asset is None:
            self.send_error(404)
            return
        content_type, content = asset
        self.send_response(200)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(content)))
        self.end_headers()
        self.wfile.write(content)

    def do_POST(self):
        if self.path != "/api/network":
            self.send_error(404)
            return
        if not self.allowed_origin(required=True) or not self.local_client():
            self.send_json(403, {"error": "Interface changes require a local, same-origin request."})
            return
        if self.headers.get_content_type() != "application/json":
            self.send_json(415, {"error": "Expected application/json."})
            return
        try:
            length = int(self.headers.get("Content-Length", "0"))
            if not 0 < length <= 128:
                raise ValueError()
            self.connection.settimeout(3)
            request = json.loads(self.rfile.read(length))
            if not isinstance(request, dict) or request.keys() != {"address"}:
                raise ValueError()
            address = request["address"]
            if address is not None:
                if not isinstance(address, str):
                    raise ValueError()
                address = str(ipaddress.IPv4Address(address))
        except (ValueError, TimeoutError):
            self.send_json(400, {"error": "Expected a local IPv4 address or null for Automatic."})
            return
        try:
            self.server.feed.switch_interface(address)
        except ValueError as error:
            self.send_json(400, {"error": str(error)})
        except (OSError, RuntimeError) as error:
            self.send_json(500, {"error": str(error)})
        else:
            self.send_json(200, {"address": address})

    def send_events(self):
        self.connection.settimeout(3)
        self.send_response(200)
        self.send_header("Content-Type", "text/event-stream")
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        last = None
        sent = 0
        try:
            while not self.server.feed.stop.is_set():
                with self.server.feed.lock:
                    payload = self.server.feed.payload
                now = time.monotonic()
                if payload != last or now - sent >= 0.5:
                    self.wfile.write(b"data: " + payload + b"\n\n")
                    last, sent = payload, now
                self.server.feed.stop.wait(1 / 30)
        except (ConnectionError, TimeoutError):
            pass

    def log_message(self, _format, *_args):
        pass


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--domain", type=int, default=0)
    parser.add_argument("--bind", type=ipaddress.IPv4Address, default="127.0.0.1",
                        help="HTTP bind address. Use the gateway's LAN IP to share the viewer.")
    parser.add_argument("--port", type=int, default=8765)
    parser.add_argument("--stale-ms", type=int, default=1000)
    parser.add_argument("--library", type=Path)
    discovery = parser.add_mutually_exclusive_group()
    discovery.add_argument("--config", type=Path, help="Cyclone DDS XML configuration file")
    discovery.add_argument("--peer", type=ipaddress.ip_address, help="XR publisher IP for unicast discovery")
    args = parser.parse_args()
    if not 0 <= args.domain <= 232 or not 0 <= args.port <= 65535 or args.stale_ms < 100:
        parser.error("expected domain 0–232, port 0–65535 and stale-ms ≥100")
    if args.bind.is_unspecified or args.bind.is_multicast:
        parser.error("--bind requires a specific local IPv4 address")
    if args.config:
        try:
            os.environ["CYCLONEDDS_URI"] = args.config.read_text(encoding="utf-8-sig").strip()
        except (OSError, UnicodeError, ValueError) as error:
            parser.error(f"cannot read DDS configuration: {error}")

    native, worker, feed = None, None, None
    try:
        web_assets = load_web_assets()
        native = Native(library_path(args.library))
        custom_config = bool(args.config or (not args.peer and os.getenv("CYCLONEDDS_URI")))
        feed = Feed(args.domain, native, args.stale_ms / 1000, args.peer, custom_config)
        feed.open(None)
        address = str(args.bind)
        with ThreadingHTTPServer((address, args.port), Handler) as server:
            server.web_assets, server.feed = web_assets, feed
            addresses = (address, "localhost") if address == "127.0.0.1" else (address,)
            server.allowed_hosts = {f"{host}:{server.server_port}" for host in addresses}
            if server.server_port == 80:
                server.allowed_hosts.update(addresses)
            worker = Thread(target=feed.poll, daemon=True)
            worker.start()
            print(f"http://{address}:{server.server_port}/  ·  DDS domain {args.domain}", flush=True)
            server.serve_forever()
    except KeyboardInterrupt:
        return 0
    except (OSError, RuntimeError, AttributeError) as error:
        print(f"Subscriber: {error}", file=sys.stderr)
        return 1
    finally:
        if feed:
            feed.stop.set()
        if worker:
            worker.join()
        if feed:
            with feed.lock:
                feed.close()
        if native:
            native.close()
    return 0


if __name__ == "__main__":
    sys.exit(main())
