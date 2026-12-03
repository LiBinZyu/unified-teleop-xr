import ipaddress
import json
from socket import AF_INET, AF_INET6
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, patch
from xml.etree import ElementTree

import bridge


class NetworkTests(unittest.TestCase):
    def test_only_lists_active_ipv4_addresses(self):
        psutil = Mock()
        psutil.net_if_stats.return_value = {
            name: SimpleNamespace(isup=name != "disconnected")
            for name in ("Wi-Fi", "en0", "lo", "disconnected")
        }
        psutil.net_if_addrs.return_value = {
            "Wi-Fi": [SimpleNamespace(family=AF_INET, address="192.168.8.154")],
            "en0": [SimpleNamespace(family=AF_INET, address="10.0.0.5"),
                    SimpleNamespace(family=AF_INET6, address="fe80::1")],
            "lo": [SimpleNamespace(family=AF_INET, address="127.0.0.1")],
            "disconnected": [SimpleNamespace(family=AF_INET, address="10.1.2.3")],
        }
        with patch.object(bridge, "psutil", psutil):
            self.assertEqual(bridge.network_interfaces(), [
                {"name": "en0", "address": "10.0.0.5"},
                {"name": "Wi-Fi", "address": "192.168.8.154"},
                {"name": "lo", "address": "127.0.0.1"},
            ])

    def test_explicit_interface_preserves_discovery_peer(self):
        peer = ipaddress.ip_address("192.168.8.50")
        self.assertEqual(bridge.discovery_config(None, peer), b"192.168.8.50")
        configuration = ElementTree.fromstring(bridge.discovery_config("192.168.8.154", peer))
        namespace = {"dds": "https://cdds.io/config"}
        interface = configuration.find(".//dds:NetworkInterface", namespace)
        discovery_peer = configuration.find(".//dds:Peer", namespace)
        self.assertEqual(interface.get("address"), "192.168.8.154")
        self.assertEqual(discovery_peer.get("address"), str(peer))


class SwitchTests(unittest.TestCase):
    address = "192.168.8.154"

    def setUp(self):
        self.native = Mock()
        self.native.init.return_value = 0
        self.feed = bridge.Feed(0, self.native, 1, None, False)
        self.reader = Mock()
        patchers = (
            patch.object(bridge, "psutil", Mock()),
            patch.object(bridge, "network_interfaces", return_value=[{"address": self.address}]),
            patch.object(bridge, "Reader", return_value=self.reader),
        )
        for patcher in patchers:
            patcher.start()
            self.addCleanup(patcher.stop)
        self.feed.open(None)

    def test_restarts_dds_and_resets_event_generation(self):
        self.feed.set({"head/pose": {"seq": 1}})
        self.feed.switch_interface(self.address)
        self.native.shutdown.assert_called_once()
        self.reader.close.assert_called()
        self.assertEqual(self.feed.address, self.address)
        self.assertEqual(json.loads(self.feed.payload)["generation"], 1)
        self.assertEqual(json.loads(self.feed.payload)["streams"], {})

        self.feed.switch_interface(None)
        self.assertIsNone(self.feed.address)
        self.assertEqual(self.native.init.call_args.args[1], bridge.discovery_config(None, None))

    def test_failed_switch_restores_previous_configuration(self):
        self.native.init.side_effect = [-1, 0]
        with self.assertRaisesRegex(RuntimeError, "Previous selection restored"):
            self.feed.switch_interface(self.address)
        self.assertIsNone(self.feed.address)
        self.assertIsNone(json.loads(self.feed.payload)["error"])
        self.assertEqual(self.native.init.call_args.args[1], bridge.discovery_config(None, None))

    def test_rejects_unknown_interface_and_preserves_custom_config(self):
        with self.assertRaisesRegex(ValueError, "not on an active"):
            self.feed.switch_interface("192.168.8.99")
        self.feed.custom_config = True
        with self.assertRaisesRegex(ValueError, "custom Cyclone DDS configuration"):
            self.feed.switch_interface(self.address)
        self.native.shutdown.assert_not_called()
