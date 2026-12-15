import assert from "node:assert/strict";
import { test } from "node:test";

import { PREVIEW_SCENE, previewPanel } from "../src/preview.mts";

test("mount a fresh 3D panel on the XR origin with only the scene enabled", () => {
  assert.equal(PREVIEW_SCENE, "/xr/scene");
  const panel = previewPanel(["/xr/scene", "/xr/head/pose", "/xr/left/hand_joints", "/foxglove/scene"]);
  assert.equal(panel.position, "sibling");
  assert.equal(panel.type, "3D");
  assert.equal(panel.updateIfExists, false);
  const config = panel.getState();
  assert.equal(config.fixedFrame, "world");
  assert.equal(config.followTf, "xr_origin");
  assert.deepEqual(config.cameraState.targetOffset, [0, 0, 0]);
  assert.equal(config.layers.grid.frameId, "xr_origin");
  assert.deepEqual(config.layers.grid.position, [0, 0, 0]);
  assert.equal(config.layers.grid.visible, false);
  assert.equal(config.scene.transforms.visible, false);
  assert.equal(config.scene.transforms.showLabel, false);
  assert.deepEqual(config.topics, {
    "/xr/scene": { visible: true },
    "/xr/head/pose": { visible: false },
    "/xr/left/hand_joints": { visible: false },
    "/foxglove/scene": { visible: false },
  });
});
