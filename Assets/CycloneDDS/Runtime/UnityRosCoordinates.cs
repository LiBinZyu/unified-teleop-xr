using UnityEngine;

namespace CycloneDDS
{
    /// <summary>Converts positions and rotations between Unity and ROS coordinate conventions.</summary>
    public static class UnityRosCoordinates
    {
        /// <summary>
        /// Convert position and orientation from Unity left-handed (X right, Y up, Z forward)
        /// to standard ROS right-handed coordinates (X forward, Y left, Z up).
        /// </summary>
        public static void UnityToRos(Vector3 pos, Quaternion rot,
            out double x, out double y, out double z,
            out double qx, out double qy, out double qz, out double qw)
        {
            UnityToRos(pos, out x, out y, out z);
            UnityToRos(rot, out qx, out qy, out qz, out qw);
        }

        /// <summary>
        /// Convert position only from Unity left-handed to standard ROS right-handed coordinates.
        /// </summary>
        public static void UnityToRos(Vector3 pos, out double x, out double y, out double z)
        {
            x = pos.z;
            y = -pos.x;
            z = pos.y;
        }

        /// <summary>
        /// Convert rotation only from Unity left-handed to standard ROS right-handed coordinates.
        /// </summary>
        public static void UnityToRos(Quaternion rot, out double qx, out double qy, out double qz, out double qw)
        {
            qx = -rot.z;
            qy = rot.x;
            qz = -rot.y;
            qw = rot.w;
        }

        /// <summary>
        /// Convert position and orientation from standard ROS right-handed coordinates
        /// back to Unity left-handed.
        /// </summary>
        public static void RosToUnity(double x, double y, double z,
            double qx, double qy, double qz, double qw,
            out Vector3 pos, out Quaternion rot)
        {
            pos = new Vector3((float)(-y), (float)z, (float)x);
            rot = new Quaternion((float)qy, (float)(-qz), (float)(-qx), (float)qw);
        }

        /// <summary>
        /// Create a GeometryPoint from Unity Vector3, with optional ROS coordinate conversion.
        /// </summary>
        public static GeometryPoint ToGeometryPoint(Vector3 pos, bool convertToRos = true)
        {
            if (convertToRos)
            {
                UnityToRos(pos, out double x, out double y, out double z);
                return new GeometryPoint { x = x, y = y, z = z };
            }
            return new GeometryPoint { x = pos.x, y = pos.y, z = pos.z };
        }

        /// <summary>
        /// Create a GeometryQuaternion from Unity Quaternion, with optional ROS coordinate conversion.
        /// </summary>
        public static GeometryQuaternion ToGeometryQuaternion(Quaternion rot, bool convertToRos = true)
        {
            if (convertToRos)
            {
                UnityToRos(rot, out double qx, out double qy, out double qz, out double qw);
                return new GeometryQuaternion { x = qx, y = qy, z = qz, w = qw };
            }
            return new GeometryQuaternion { x = rot.x, y = rot.y, z = rot.z, w = rot.w };
        }

        /// <summary>
        /// Create a GeometryPose from Unity position and rotation, with optional ROS coordinate conversion.
        /// </summary>
        public static GeometryPose ToGeometryPose(Vector3 pos, Quaternion rot, bool convertToRos = true)
        {
            return new GeometryPose
            {
                position = ToGeometryPoint(pos, convertToRos),
                orientation = ToGeometryQuaternion(rot, convertToRos)
            };
        }
    }
}
