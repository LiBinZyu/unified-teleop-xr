using System;
using CycloneDDS;
using UnityEngine;
using UnityEngine.XR.Hands;
using UTXR.Devices;

namespace UTXR.Publishing
{
    /// <summary>Application wire schemas. Encodes raw poses without changing the source or DDS core.</summary>
    internal static class XRPublishEncoding
    {
        public const int BodyPoseWidth = 7;

        public static void Hand(XRHandFrame frame, float[] buffer)
        {
            Array.Clear(buffer, 0, buffer.Length);
            for (int i = 0; i < XRHandFrame.JointCount; ++i)
            {
                // OpenXR puts Palm before Wrist. Unity XR Hands uses the same finger order.
                int source = i switch
                {
                    0 => XRHandJointID.Palm.ToIndex(),
                    1 => XRHandJointID.Wrist.ToIndex(),
                    _ => i
                };
                int offset = i * 8;
                buffer[offset] = frame.States[source];
                if (frame.PoseValid[source]) Pose(frame.Poses[source], buffer, offset + 1);
            }
        }

        public static void Body(XRBodyFrame frame, float[] buffer)
        {
            if (!frame.IsValid)
            {
                Array.Clear(buffer, 0, buffer.Length);
                return;
            }

            for (int i = 0; i < frame.Poses.Length; ++i)
                Pose(frame.Poses[i], buffer, i * BodyPoseWidth);
        }

        private static void Pose(Pose pose, float[] buffer, int offset)
        {
            if (!XRDeviceStateCore.IsFinite(pose.position) || !XRDeviceStateCore.IsFinite(pose.rotation))
                throw new InvalidOperationException($"Non-finite pose at record offset {offset}.");
            UnityRosCoordinates.UnityToRos(pose.position, pose.rotation, out var x, out var y, out var z, out var qx, out var qy, out var qz, out var qw);
            buffer[offset] = (float)x; buffer[offset + 1] = (float)y; buffer[offset + 2] = (float)z;
            buffer[offset + 3] = (float)qx; buffer[offset + 4] = (float)qy; buffer[offset + 5] = (float)qz; buffer[offset + 6] = (float)qw;
        }
    }
}
