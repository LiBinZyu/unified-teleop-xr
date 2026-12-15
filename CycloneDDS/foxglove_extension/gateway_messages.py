"""Foxglove message encoding for the existing UTXR subscriber samples."""

import ctypes as C
import json

import foxglove

if __package__:
    from .xr_preview import TrackingPreview, XR_ORIGIN
else:
    from xr_preview import TrackingPreview, XR_ORIGIN


def object_schema(properties):
    return {"type": "object", "properties": properties}


def json_schema(name, properties):
    return foxglove.Schema(name=name, encoding="jsonschema", data=json.dumps(object_schema(properties)).encode())


def message_schema(name, properties):
    return foxglove.MessageSchema(encoding="json", schema=json_schema(name, properties))


def json_channel(topic, name, properties):
    return foxglove.Channel(topic, message_encoding="json", schema=json_schema(name, properties))


NUMBER = {"type": "number"}
INTEGER = {"type": "integer"}
VECTOR = object_schema(dict.fromkeys("xyz", NUMBER))
QUATERNION = object_schema(dict.fromkeys("xyzw", NUMBER))
HEADER = object_schema({"stamp": object_schema({"sec": INTEGER, "nanosec": INTEGER}), "frame_id": {"type": "string"}})
TWIST = {"linear": VECTOR, "angular": VECTOR}
POSE = {"position": VECTOR, "orientation": QUATERNION}
FLOATS = {"type": "array", "items": NUMBER}


def vector(values):
    return dict(zip("xyz", values))


def stamp(sec, nanosec, frame):
    if frame == "xr_tracking":
        frame = XR_ORIGIN
    return {"stamp": {"sec": sec, "nanosec": nanosec}, "frame_id": frame}


def as_ros2(dds, reader, value):
    kind = reader.kind
    if kind == dds.UINT32:
        return {"data": value}
    if kind == dds.ARRAY:
        layout = reader.struct.from_address(reader.buffer).layout
        return {"data": value, "layout": {"dim": [], "data_offset": layout.data_offset}}
    if kind == dds.JOY:
        header = reader.struct.from_address(reader.buffer).header
        frame = C.string_at(header.frame).decode("utf-8", errors="replace") if header.frame else ""
        return {**value, "header": stamp(header.sec, header.nanosec, frame)}
    payload = {"linear": vector(value[:3]), "angular": vector(value[3:6])}
    if kind == dds.TWIST:
        return payload
    sec, nanosec = divmod(reader.stamp.value, 1_000_000_000)
    header = stamp(sec, nanosec, reader.frame.value.decode("utf-8", errors="replace"))
    if kind == dds.POSE:
        return {"header": header, "pose": {"position": vector(value[:3]), "orientation": dict(zip("xyzw", value[3:7]))}}
    return {"header": header, "twist": payload}


class Telemetry:
    def __init__(self, dds):
        self.dds = dds
        definitions = {
            dds.UINT32: ("std_msgs/msg/UInt32", {"data": INTEGER}),
            dds.ARRAY: ("std_msgs/msg/Float32MultiArray", {
                "data": FLOATS, "layout": object_schema({"data_offset": INTEGER, "dim": {"type": "array", "items":
                    object_schema({"label": {"type": "string"}, "size": INTEGER, "stride": INTEGER})}}),
            }),
            dds.JOY: ("sensor_msgs/msg/Joy", {"header": HEADER, "axes": FLOATS, "buttons": {"type": "array", "items": INTEGER}}),
            dds.POSE: ("geometry_msgs/msg/PoseStamped", {"header": HEADER, "pose": object_schema(POSE)}),
            dds.TWIST: ("geometry_msgs/msg/Twist", TWIST),
            dds.TWIST_STAMPED: ("geometry_msgs/msg/TwistStamped", {"header": HEADER, "twist": object_schema(TWIST)}),
        }
        self.channels = {name: json_channel(f"/xr/{name}", *definitions[kind]) for name, kind, _ in dds.channels()}
        self.preview = TrackingPreview()
        self.tracking = {}

    def clear(self):
        self.tracking.clear()
        self.preview.clear()

    def repeat_tracking(self, matched):
        for name in list(self.tracking):
            if name in matched:
                self.channels[name].log(self.tracking[name])
            else:
                del self.tracking[name]

    def log(self, reader, value):
        kind, name, dds = reader.kind, reader.name, self.dds
        message = as_ros2(dds, reader, value)
        self.channels[name].log(message)
        if kind == dds.UINT32:
            self.tracking[name] = message
        if kind in (dds.POSE, dds.ARRAY):
            self.preview.pending[name] = value

    def flush_scene(self):
        self.preview.flush()
