// Topics are relative to rt/xr/. See XRPublishConfiguration and XRPublishEncoding.
export const inputTopic = "controller/input";
export const bodyTopic = "body/poses";
export const visuals = [
  { topic: "head/pose", label: "Head", kind: "pose", color: "#ffffff" },
  { topic: "eye/pose", label: "Eye", kind: "pose", color: "#ffcc83" },
  { topic: "left/controller_pose", label: "Left controller", kind: "pose", side: "left", color: "#64d2ff" },
  { topic: "right/controller_pose", label: "Right controller", kind: "pose", side: "right", color: "#83e9a2" },
  { topic: "left/hand_joints", label: "Left hand", kind: "hand", color: "#64d2ff" },
  { topic: "right/hand_joints", label: "Right hand", kind: "hand", color: "#83e9a2" },
  { topic: bodyTopic, label: "Body Tracking", kind: "body" },
  { topic: inputTopic, label: "Controller Input", kind: "input" },
];
export const handTopics = visuals.filter(({ kind }) => kind === "hand").map(({ topic }) => topic);

const fingers = ["Index", "Middle", "Ring", "Little"];
const segments = ["Metacarpal", "Proximal", "Intermediate", "Distal", "Tip"];
export const joints = [
  "Wrist", "Palm",
  ...segments.filter((segment) => segment !== "Intermediate").map((segment) => "Thumb" + segment),
  ...fingers.flatMap((finger) => segments.map((segment) => finger + segment)),
];

// Wire order from BodyDataProvider_Spec.md. The SMPL FBX uses the same names.
export const bodyJoints = [
  "Pelvis", "L_Hip", "R_Hip", "Spine1", "L_Knee", "R_Knee", "Spine2", "L_Ankle",
  "R_Ankle", "Spine3", "L_Foot", "R_Foot", "Neck", "L_Collar", "R_Collar",
  "Head", "L_Shoulder", "R_Shoulder", "L_Elbow", "R_Elbow", "L_Wrist",
  "R_Wrist", "L_Hand", "R_Hand",
];

export const controls = [
  { id: "left-stick", label: "Stick", side: "left", key: "axes", indices: [0, 1] },
  { id: "left-click", label: "Stick click", side: "left", key: "buttons", indices: [4] },
  { id: "left-trigger", label: "Trigger", side: "left", key: "axes", indices: [2] },
  { id: "left-grip", label: "Grip", side: "left", key: "axes", indices: [3] },
  { id: "x", label: "X", side: "left", key: "buttons", indices: [0] },
  { id: "y", label: "Y", side: "left", key: "buttons", indices: [1] },
  { id: "right-stick", label: "Stick", side: "right", key: "axes", indices: [4, 5] },
  { id: "right-click", label: "Stick click", side: "right", key: "buttons", indices: [5] },
  { id: "right-trigger", label: "Trigger", side: "right", key: "axes", indices: [6] },
  { id: "right-grip", label: "Grip", side: "right", key: "axes", indices: [7] },
  { id: "a", label: "A", side: "right", key: "buttons", indices: [2] },
  { id: "b", label: "B", side: "right", key: "buttons", indices: [3] },
];

export const poseFields = ["x", "y", "z", "qx", "qy", "qz", "qw"];
const twistFields = ["linear.x", "linear.y", "linear.z", "angular.x", "angular.y", "angular.z"];
const joyFields = controls.flatMap(({ label, side, key, indices }) => indices.map((index, axis) => ({
  label: `${side === "left" ? "Left" : "Right"} ${label.length === 1 ? label : label.toLowerCase()}${indices.length === 2 ? (axis ? " Y" : " X") : ""}`,
  key, index,
})));

function arrayFields(names) {
  return names.map((label, index) => ({ label, index }));
}

function jointFields(names, header, kind) {
  return [
    ...arrayFields(header),
    ...names.flatMap((name, joint) => {
      const offset = header.length + joint * 8;
      return [
        { label: `${name}.state`, index: offset },
        ...poseFields.map((key, index) => ({ label: `${name}.${key}`, index: offset + index + 1, joint, kind })),
      ];
    }),
  ];
}

const handFields = jointFields(joints, [], "hand");
const bodyFields = jointFields(bodyJoints, ["version", "valid", "joint_count"], "body");
const poseChannels = arrayFields(poseFields);
const twistChannels = arrayFields(twistFields);
const stateChannel = [{ label: "data" }];

export function fieldsFor(topic) {
  if (topic === inputTopic) return joyFields;
  if (topic === bodyTopic) return bodyFields;
  if (topic.endsWith("pose")) return poseChannels;
  if (topic.endsWith("velocity")) return twistChannels;
  if (topic.endsWith("hand_joints")) return handFields;
  if (topic.endsWith("tracking_state")) return stateChannel;
  return [];
}

export function valueOf(data, field) {
  if (field.key) return data?.[field.key]?.[field.index];
  if (field.index !== undefined) {
    if (field.kind === "hand" && !validJoint(data, field.joint)) return undefined;
    if (field.kind === "body" && !validBodyJoint(data, field.joint)) return undefined;
    return data?.[field.index];
  }
  return data;
}

export function controlValues(data, control) {
  return control.indices.map((index) => data?.[control.key]?.[index]);
}

export function controllerTracked(state) {
  const poseBits = 3; // Unity InputTrackingState.Position | Rotation
  return (state & poseBits) === poseBits;
}

export function validPose(values, start = 0) {
  if (!Array.isArray(values) || values.length < start + 7) return false;
  for (let i = start; i < start + 7; i++) {
    if (!Number.isFinite(values[i])) return false;
  }
  return Math.hypot(values[start + 3], values[start + 4], values[start + 5], values[start + 6]) > 1e-8;
}

export function validJoint(values, index) {
  return values?.length === joints.length * 8
    && (values[index * 8] & 2) !== 0 && validPose(values, index * 8 + 1);
}

export function validBodyJoint(values, index) {
  const offset = 3 + index * 8;
  return values?.length === 3 + bodyJoints.length * 8
    && values[0] === 1 && values[1] === 1 && values[2] === bodyJoints.length
    && values[offset] === 1 && validPose(values, offset + 1);
}

export function readRosPose(data, offset, position, orientation) {
  // ROS X forward/Y left/Z up → Three X right/Y up/Z back.
  position.set(-data[offset + 1], data[offset + 2], -data[offset]);
  orientation.set(-data[offset + 4], data[offset + 5], -data[offset + 3], data[offset + 6]).normalize();
}

export function hasVisual(kind, data) {
  if (kind === "pose") return validPose(data);
  if (kind === "hand") return validJoint(data, 0);
  if (kind === "body") return bodyJoints.some((_, index) => validBodyJoint(data, index));
  return controls.some((control) => controlValues(data, control).some(Number.isFinite));
}
