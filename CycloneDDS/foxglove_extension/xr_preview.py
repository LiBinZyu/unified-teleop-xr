"""Build Foxglove geometry directly from the UTXR wire positions."""

from math import hypot, isfinite
import time

from foxglove.channels import FrameTransformsChannel, SceneUpdateChannel
from foxglove.messages import (ArrowPrimitive, Color, CubePrimitive, CylinderPrimitive, Duration,
                               FrameTransform, FrameTransforms, LinePrimitive, Point3, Pose,
                               Quaternion, SceneEntity, SceneUpdate, SpherePrimitive, TextPrimitive,
                               Timestamp, Vector3)


WORLD = "world"
XR_ORIGIN = "xr_origin"
IDENTITY_POSE = (0, 0, 0, 0, 0, 0, 1)
DEVICE_TAGS = {
    "head/pose": "Head",
    "eye/pose": "Eye",
    "left/hand_joints": "Left hand",
    "right/hand_joints": "Right hand",
    "left/controller_pose": "Left controller",
    "right/controller_pose": "Right controller",
}
# OpenXR wire order. Each metacarpal attaches to the wrist.
HAND_WRIST = 1
HAND_PARENTS = (
    None, None,                  # Palm and wrist
    HAND_WRIST, 2, 3, 4,        # Thumb
    HAND_WRIST, 6, 7, 8, 9,     # Index
    HAND_WRIST, 11, 12, 13, 14, # Middle
    HAND_WRIST, 16, 17, 18, 19, # Ring
    HAND_WRIST, 21, 22, 23, 24, # Little
)
HAND_DIAMETERS = (0.0, 0.028, 0.017, 0.015, 0.012, 0.010,
                  0.016, 0.015, 0.012, 0.010, 0.008,
                  0.017, 0.016, 0.013, 0.011, 0.009,
                  0.016, 0.015, 0.012, 0.010, 0.008,
                  0.013, 0.012, 0.010, 0.008, 0.007)
# SMPL 24-joint order used by /xr/body/poses.
BODY_PARENTS = (None, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 9, 9, 12, 13, 14, 16, 17, 18, 19, 20, 21)
BODY_DIAMETERS = (0.065, 0.053, 0.053, 0.052, 0.038, 0.038, 0.049, 0.030,
                  0.030, 0.045, 0.025, 0.025, 0.042, 0.033, 0.033, 0.055,
                  0.037, 0.037, 0.027, 0.027, 0.022, 0.022, 0.020, 0.020)

LEFT = (0.23, 0.73, 0.96)
RIGHT = (0.42, 0.90, 0.63)
BODY = (0.65, 0.69, 0.76)
HEAD = (0.86, 0.92, 1.0)
EYE = (1.0, 0.69, 0.30)


def color(rgb, alpha=1.0):
    return Color(r=rgb[0], g=rgb[1], b=rgb[2], a=alpha)


def wire_pose(values):
    if len(values) != 7 or not all(value is not None and isfinite(value) for value in values):
        return None
    if hypot(*values[3:]) <= 1e-8:
        return None
    return tuple(values)


def hand_poses(values):
    if len(values) != len(HAND_PARENTS) * 8:
        return ()
    # Keep missing joints in their original slots so a finger never connects to another finger.
    return tuple(wire_pose(values[i + 1:i + 8]) if values[i] is not None and int(values[i]) & 2 else None
                 for i in range(0, len(values), 8))


def body_poses(values):
    if len(values) != len(BODY_PARENTS) * 7:
        return ()
    return tuple(wire_pose(values[i:i + 7]) for i in range(0, len(values), 7))


def position(values):
    return Vector3(x=values[0], y=values[1], z=values[2])


def orientation(values):
    return Quaternion(x=values[3], y=values[4], z=values[5], w=values[6])


def pose_message(values):
    return Pose(position=position(values), orientation=orientation(values))


def bone(start, end, width_start, width_end, tint):
    dx, dy, dz = (end[i] - start[i] for i in range(3))
    length = hypot(dx, dy, dz)
    if length <= 1e-5:
        return None
    # A CylinderPrimitive is aligned with its local +Z axis.
    x, y, w = -dy / length, dx / length, 1.0 + dz / length
    scale = hypot(x, y, w)
    rotation = Quaternion(x=1) if scale < 1e-10 else Quaternion(x=x / scale, y=y / scale, w=w / scale)
    middle = Vector3(x=(start[0] + end[0]) * 0.5, y=(start[1] + end[1]) * 0.5, z=(start[2] + end[2]) * 0.5)
    width = max(width_start, width_end)
    return CylinderPrimitive(pose=Pose(position=middle, orientation=rotation),
                             size=Vector3(x=width, y=width, z=length),
                             bottom_scale=width_start / width, top_scale=width_end / width, color=tint)


def skeleton(poses, parents, diameters, tint):
    joints, bones = [], []
    for index, joint in enumerate(poses):
        if joint is None:
            continue
        size = diameters[index]
        joints.append(SpherePrimitive(pose=pose_message(joint), size=Vector3(x=size, y=size, z=size), color=tint))
        parent = parents[index]
        if parent is not None and poses[parent] is not None:
            segment = bone(poses[parent], joint, diameters[parent], size, tint)
            if segment is not None:
                bones.append(segment)
    return joints, bones


def pose_arrow(pose, tint, length):
    return ArrowPrimitive(pose=pose, shaft_length=length * 0.7, head_length=length * 0.3,
                          shaft_diameter=length * 0.1, head_diameter=length * 0.24, color=tint)


def origin_marker(timestamp):
    pose = Pose(position=Vector3(), orientation=Quaternion(w=1))
    axes = (
        (Point3(x=0.16), color((0.96, 0.30, 0.30))),
        (Point3(y=0.16), color((0.32, 0.78, 0.44))),
        (Point3(z=0.16), color((0.31, 0.60, 1.0))),
    )
    lines = [LinePrimitive(pose=pose, points=[Point3(), end], thickness=2.0, scale_invariant=True,
                           color=tint) for end, tint in axes]
    label = TextPrimitive(pose=pose, text="XR Origin (0, 0, 0)", billboard=True, font_size=13,
                          scale_invariant=True, color=color((0.95, 0.96, 1.0)))
    return SceneEntity(id="xr_origin_marker", frame_id=XR_ORIGIN, timestamp=timestamp,
                       frame_locked=True, lines=lines, texts=[label])


def device_tag(name, sample, tint):
    label_pose = Pose(position=Vector3(x=sample[0], y=sample[1], z=sample[2] + 0.04),
                      orientation=Quaternion(w=1))
    return TextPrimitive(pose=label_pose, text=DEVICE_TAGS[name], billboard=True, font_size=13,
                         scale_invariant=True, color=tint)


def tracked_entity(name, values, timestamp):
    common = {"id": name, "frame_id": XR_ORIGIN, "timestamp": timestamp, "lifetime": Duration(0, 350_000_000)}
    if name.endswith("hand_joints"):
        poses = hand_poses(values)
        if not poses:
            return SceneEntity(**common), None
        tint = color(LEFT if name.startswith("left/") else RIGHT)
        palm, wrist, *fingers = poses
        joints, bones = skeleton((None, wrist, *fingers), HAND_PARENTS, HAND_DIAMETERS, tint)
        arrows = [pose_arrow(pose_message(palm), tint, 0.028)] if palm is not None else []
        label_anchor = wrist or next((pose for pose in poses if pose is not None), None)
        texts = [device_tag(name, label_anchor, tint)] if label_anchor is not None else []
        return SceneEntity(**common, spheres=joints, cylinders=bones, arrows=arrows, texts=texts), wrist
    elif name == "body/poses":
        poses = body_poses(values)
        joints, bones = skeleton(poses, BODY_PARENTS, BODY_DIAMETERS, color(BODY, 0.8))
        arrows = [pose_arrow(pose_message(poses[0]), color(BODY), 0.045)] if poses and poses[0] is not None else []
        return SceneEntity(**common, spheres=joints, cylinders=bones, arrows=arrows), None
    else:
        source = wire_pose(values)
        if source is None:
            return SceneEntity(**common), None
        pose = pose_message(source)
        if name == "eye/pose":
            ray = LinePrimitive(pose=pose, points=[Point3(), Point3(x=1.0)], color=color(EYE),
                                thickness=2.0, scale_invariant=True)
            return SceneEntity(**common, lines=[ray], texts=[device_tag(name, source, color(EYE))]), source
        head = name == "head/pose"
        rgb = HEAD if head else (LEFT if name.startswith("left/") else RIGHT)
        cubes = [] if head else [CubePrimitive(pose=pose, size=Vector3(x=0.045, y=0.038, z=0.033),
                                              color=color(rgb, 0.65))]
        arrow = pose_arrow(pose, color(rgb), 0.05 if head else 0.035)
        return SceneEntity(**common, arrows=[arrow], cubes=cubes,
                           texts=[device_tag(name, source, color(rgb))]), source


def frame_transform(timestamp, parent, child, sample):
    return FrameTransform(timestamp=timestamp, parent_frame_id=parent, child_frame_id=child,
                          translation=position(sample), rotation=orientation(sample))


class TrackingPreview:
    def __init__(self):
        self.scene = SceneUpdateChannel("/xr/scene")
        self.frames = FrameTransformsChannel("/utxr/preview_frame")
        self.pending = {}
        self.next_update = 0.0
        self.next_idle_update = 0.0

    def clear(self):
        self.pending.clear()

    def flush(self):
        now = time.monotonic()
        if now < (self.next_update if self.pending else self.next_idle_update):
            return
        if self.pending:
            self.next_update = now + 1 / 30
        self.next_idle_update = now + 1
        timestamp = Timestamp.now()
        entities = [origin_marker(timestamp)]
        transforms = [frame_transform(timestamp, WORLD, XR_ORIGIN, IDENTITY_POSE)]
        for name, values in self.pending.items():
            entity, sample = tracked_entity(name, values, timestamp)
            entities.append(entity)
            if sample is not None:
                suffix = f"/joint_{HAND_WRIST}" if name.endswith("hand_joints") else ""
                transforms.append(frame_transform(timestamp, XR_ORIGIN, f"utxr/{name}{suffix}", sample))
        self.frames.log(FrameTransforms(transforms=transforms))
        self.scene.log(SceneUpdate(entities=entities))
        self.pending.clear()
