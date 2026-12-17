import assert from "node:assert/strict";
import { test } from "node:test";
import { bodyJoints, bodyTopic, controls, controlValues, fieldsFor, hasVisual, joints, validBodyJoint, validJoint, valueOf } from "./protocol.js";

test("a Joy field at zero or below is available and both stick axes keep their wire order", () => {
  const joy = { axes: [-0.75, 0], buttons: [0] };
  assert.equal(hasVisual("input", joy), true);
  assert.equal(hasVisual("input", { axes: [], buttons: [] }), false);
  assert.deepEqual(controlValues(joy, controls[0]), [-0.75, 0]);
  assert.deepEqual(controlValues(joy, controls[6]), [undefined, undefined]);
  assert.deepEqual(fieldsFor("controller/input").slice(0, 2).map((field) => valueOf(joy, field)), [-0.75, 0]);
});

test("a 26-joint hand requires a valid wrist and masks invalid joint coordinates", () => {
  assert.equal(joints.length, 26);
  assert.deepEqual(joints.slice(0, 3), ["Palm", "Wrist", "ThumbMetacarpal"]);
  const frame = Array(208).fill(0);
  frame.splice(8, 8, 2, 0.25, 0, 0, 0, 0, 0, 1);
  assert.equal(hasVisual("hand", frame), true);
  assert.equal(validJoint(frame, 0), false);
  const fields = fieldsFor("left/hand_joints");
  assert.equal(fields[0].label, "Palm.state");
  assert.equal(fields[8].label, "Wrist.state");
  assert.equal(valueOf(frame, fields[1]), undefined);
  assert.equal(valueOf(frame, fields[8]), 2);
  assert.equal(valueOf(frame, fields[9]), 0.25);
  assert.equal(hasVisual("hand", frame.slice(0, -1)), false);
  frame.splice(0, 8, 2, 0.5, 0, 0, 0, 0, 0, 1);
  frame[8] = 0;
  assert.equal(valueOf(frame, fields[1]), 0.5);
  assert.equal(hasVisual("hand", frame), false);
});

test("an identity rotation at the origin is available but a zero quaternion is not", () => {
  assert.equal(hasVisual("pose", [0, 0, 0, 0, 0, 0, 1]), true);
  assert.equal(hasVisual("pose", [0, 0, 0, 0, 0, 0, 0]), false);
  assert.equal(hasVisual("pose", [null, 0, 0, 0, 0, 0, 1]), false);
});

test("body fields contain only joint poses at the expected offsets", () => {
  assert.equal(bodyJoints.length, 24);
  const frame = Array(168).fill(0);
  frame.splice(0, 7, 0.5, 0, 1, 0, 0, 0, 1);
  frame.splice(161, 7, 1.5, 0, 1, 0, 0, 0, 1);
  assert.equal(hasVisual("body", frame), true);
  assert.equal(validBodyJoint(frame, 0), true);
  assert.equal(validBodyJoint(frame, 1), false);
  assert.equal(validJoint(frame, 0), false);
  assert.equal(hasVisual("body", [...frame, 0]), false);
  assert.equal(hasVisual("body", frame.slice(0, -1)), false);
  const fields = fieldsFor(bodyTopic);
  assert.equal(fields.length, 168);
  assert.equal(fields[0].label, "Pelvis.x");
  assert.equal(valueOf(frame, fields[0]), 0.5);
  assert.equal(fields[7].label, "L_Hip.x");
  assert.equal(valueOf(frame, fields[7]), undefined);
  assert.equal(fields[161].label, "R_Hand.x");
  assert.equal(valueOf(frame, fields[161]), 1.5);
  assert.equal(hasVisual("body", Array(168).fill(0)), false);
});
