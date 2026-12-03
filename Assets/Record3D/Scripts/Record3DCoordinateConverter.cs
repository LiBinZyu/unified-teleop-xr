using System;
using UnityEngine;

namespace Record3D
{
    /// <summary>
    /// Utility for converting Record3D poses (right-handed) to Unity coordinates (left-handed)
    /// and computing pinhole camera unprojection parameters.
    /// </summary>
    public static class Record3DCoordinateConverter
    {
        public static Vector3 ConvertPosition(float tx, float ty, float tz)
        {
            return new Vector3(tx, ty, -tz);
        }

        public static Vector3 ConvertPosition(Vector3 position)
        {
            return new Vector3(position.x, position.y, -position.z);
        }

        public static Quaternion ConvertRotation(float qx, float qy, float qz, float qw)
        {
            return new Quaternion(-qx, -qy, qz, qw);
        }

        public static Quaternion ConvertRotation(Quaternion rotation)
        {
            return new Quaternion(-rotation.x, -rotation.y, rotation.z, rotation.w);
        }

        public static void ConvertPose(
            float[] rawPose,
            out Vector3 position,
            out Quaternion rotation,
            out Matrix4x4 poseMatrix)
        {
            if (rawPose == null || rawPose.Length < 7)
            {
                position = Vector3.zero;
                rotation = Quaternion.identity;
                poseMatrix = Matrix4x4.identity;
                return;
            }

            position = ConvertPosition(rawPose[4], rawPose[5], rawPose[6]);
            rotation = Quaternion.Normalize(ConvertRotation(rawPose[0], rawPose[1], rawPose[2], rawPose[3]));
            poseMatrix = Matrix4x4.TRS(position, rotation, Vector3.one);
        }

        public static bool TryComputeUnprojection(float[] intrinsicMatrix, int currentW, int currentH, int origW, int origH,
            out Vector4 unprojection)
        {
            unprojection = default;
            if (intrinsicMatrix == null || intrinsicMatrix.Length < 9 ||
                currentW <= 0 || currentH <= 0 || origW <= 0 || origH <= 0)
                return false;

            float fx = intrinsicMatrix[0] * currentW / origW;
            float fy = intrinsicMatrix[4] * currentH / origH;
            float cx = intrinsicMatrix[6] * currentW / origW;
            float cy = intrinsicMatrix[7] * currentH / origH;
            if (!float.IsFinite(fx) || !float.IsFinite(fy) || !float.IsFinite(cx) || !float.IsFinite(cy) ||
                fx <= 1e-4f || fy <= 1e-4f)
                return false;

            unprojection = new Vector4(1f / fx, 1f / fy, -cx / fx, -cy / fy);
            return true;
        }

        internal static bool IsValidPose(float[] pose)
        {
            if (pose == null || pose.Length < 7)
                return false;

            for (int i = 0; i < 7; i++)
                if (!float.IsFinite(pose[i])) return false;

            float normSquared = pose[0] * pose[0] + pose[1] * pose[1] + pose[2] * pose[2] + pose[3] * pose[3];
            return normSquared > 0.99f && normSquared < 1.01f;
        }
    }
}
