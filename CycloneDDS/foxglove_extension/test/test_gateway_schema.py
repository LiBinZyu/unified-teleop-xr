import json
import unittest

from gateway_messages import message_schema, stamp


class GatewaySchemaTests(unittest.TestCase):
    def test_legacy_xr_headers_use_the_origin(self):
        self.assertEqual(stamp(10, 20, "xr_tracking"),
                         {"stamp": {"sec": 10, "nanosec": 20}, "frame_id": "xr_origin"})
        self.assertEqual(stamp(10, 20, "world")["frame_id"], "world")

    def test_service_properties_remain_json_schema_objects(self):
        properties = {"domain": {"type": "integer"}, "interface": {"type": "string"}}
        request = message_schema("utxr.GatewayRequest", properties)
        self.assertEqual(request.encoding, "json")
        self.assertEqual(json.loads(request.schema.data)["properties"], properties)
