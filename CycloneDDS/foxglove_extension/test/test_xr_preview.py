import unittest
from unittest.mock import Mock, patch

import xr_preview


class TrackingPreviewTests(unittest.TestCase):
    def test_origin_is_an_entity_at_zero(self):
        with patch("xr_preview.SceneEntity", side_effect=dict), patch("xr_preview.TextPrimitive", side_effect=dict):
            origin = xr_preview.origin_marker(xr_preview.Timestamp.now())
        self.assertEqual(origin["frame_id"], "xr_origin")
        label, = origin["texts"]
        self.assertEqual(label["text"], "XR Origin (0, 0, 0)")
        self.assertEqual(label["pose"].encode(), xr_preview.pose_message((0, 0, 0, 0, 0, 0, 1)).encode())

    def test_finger_chains_use_the_wrist_and_palm_is_only_an_arrow(self):
        fingers = ((2, 3, 4, 5), (6, 7, 8, 9, 10), (11, 12, 13, 14, 15),
                   (16, 17, 18, 19, 20), (21, 22, 23, 24, 25))
        for side in ("left", "right"):
            with self.subTest(side=side), patch("xr_preview.SceneEntity", side_effect=dict), \
                    patch("xr_preview.ArrowPrimitive", side_effect=dict), \
                    patch("xr_preview.bone", wraps=xr_preview.bone) as bone:
                poses = [(index, 1, 2, 0, 0, 0, 1) for index in range(26)]
                values = [value for pose in poses for value in (2, *pose)]
                entity, wrist = xr_preview.tracked_entity(f"{side}/hand_joints", values, xr_preview.Timestamp.now())
                expected = [(parent, child) for finger in fingers for parent, child in zip((1, *finger), finger)]
                self.assertEqual([(start[0], end[0]) for (start, end, *_), _ in bone.call_args_list], expected)
                self.assertEqual(len(entity["spheres"]), 25)
                self.assertEqual(len(entity["cylinders"]), 24)
                self.assertEqual(len(entity["arrows"]), 1)
                self.assertNotIn("triangles", entity)
                self.assertEqual(wrist, poses[1])
                arrow, = entity["arrows"]
                self.assertEqual(arrow["pose"].encode(), xr_preview.pose_message(poses[0]).encode())

    def test_losing_palm_does_not_disconnect_the_fingers(self):
        values = [value for index in range(26) for value in (2, index, 1, 2, 0, 0, 0, 1)]
        values[:8] = [0] * 8
        with patch("xr_preview.SceneEntity", side_effect=dict):
            entity, _ = xr_preview.tracked_entity("left/hand_joints", values, xr_preview.Timestamp.now())
        self.assertEqual(len(entity["cylinders"]), 24)
        self.assertEqual(entity["arrows"], [])

    def test_head_uses_the_original_pose_without_a_cube(self):
        pose = (1, 2, 3, 0, 0, 0, 1)
        with patch("xr_preview.SceneEntity", side_effect=dict), patch("xr_preview.ArrowPrimitive", side_effect=dict):
            entity, sample = xr_preview.tracked_entity("head/pose", pose, xr_preview.Timestamp.now())
        self.assertEqual(entity["frame_id"], "xr_origin")
        self.assertEqual(sample, pose)
        self.assertEqual(entity["cubes"], [])
        arrow, = entity["arrows"]
        self.assertEqual(arrow["pose"].encode(), xr_preview.pose_message(pose).encode())

    def test_flush_connects_xr_origin_to_world_and_displays_devices_in_the_same_frame(self):
        channels = Mock()
        with patch("xr_preview.SceneUpdateChannel", return_value=channels.scene) as scene_channel, \
                patch("xr_preview.FrameTransformsChannel", return_value=channels.frames), \
                patch("xr_preview.SceneUpdate", side_effect=dict), \
                patch("xr_preview.SceneEntity", side_effect=dict), \
                patch("xr_preview.FrameTransforms", side_effect=dict), \
                patch("xr_preview.FrameTransform", side_effect=dict), \
                patch("xr_preview.time.monotonic", side_effect=[0, 0.5, 1]):
            preview = xr_preview.TrackingPreview()
            scene_channel.assert_called_once_with("/xr/scene")
            preview.pending["head/pose"] = (1, 2, 3, 0, 0, 0, 1)
            preview.pending["body/poses"] = [0] * 168
            preview.pending["left/hand_joints"] = [2, 4, 5, 6, 0, 0, 0, 1, 2, 7, 8, 9, 0, 0, 0, 1] + [0] * 192
            preview.flush()
            transform_batch = channels.frames.log.call_args.args[0]["transforms"]
            entities = channels.scene.log.call_args.args[0]["entities"]
            root, device, wrist = transform_batch
            self.assertEqual((root["parent_frame_id"], root["child_frame_id"]), ("world", "xr_origin"))
            self.assertEqual(root["translation"].encode(), xr_preview.Vector3().encode())
            self.assertEqual(root["rotation"].encode(), xr_preview.Quaternion(w=1).encode())
            self.assertEqual((device["parent_frame_id"], device["child_frame_id"]), ("xr_origin", "utxr/head/pose"))
            self.assertEqual((wrist["parent_frame_id"], wrist["child_frame_id"]), ("xr_origin", "utxr/left/hand_joints/joint_1"))
            self.assertEqual(wrist["translation"].encode(), xr_preview.Vector3(x=7, y=8, z=9).encode())
            self.assertEqual([(entity["id"], entity["frame_id"]) for entity in entities],
                             [("xr_origin_marker", "xr_origin"), ("head/pose", "xr_origin"), ("body/poses", "xr_origin"),
                              ("left/hand_joints", "xr_origin")])
            self.assertTrue(all(entity["timestamp"] is root["timestamp"] for entity in entities))
            self.assertEqual(channels.mock_calls[0][0], "frames.log")
            preview.flush()
            self.assertEqual(channels.scene.log.call_count, 1)
            preview.flush()
            [idle] = channels.frames.log.call_args.args[0]["transforms"]
            self.assertEqual((idle["parent_frame_id"], idle["child_frame_id"]), ("world", "xr_origin"))
            self.assertEqual(len(channels.scene.log.call_args.args[0]["entities"]), 1)
