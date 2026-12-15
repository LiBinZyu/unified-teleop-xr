using System;
using UnityEngine;
using UTXR.BodyTracking;

namespace UTXR.Publishing
{
    /// <summary>Raw body poses from an explicitly assigned coordinate system. Never starts a provider.</summary>
    [DisallowMultipleComponent]
    public sealed class XRBodyPoseDataSource : MonoBehaviour
    {
        public BodyTrackingCoordinateSystem coordinateSystem;
        public Capture OpenCapture() => new(coordinateSystem);

        public sealed class Capture : IXRDataCapture
        {
            private BodyTrackingCoordinateSystem _coordinates;
            public XRBodyFrame Frame { get; }
            internal Capture(BodyTrackingCoordinateSystem coordinates)
            {
                if (coordinates == null || coordinates.skeletonFactory?.generatedJoints == null || coordinates.skeletonFactory.generatedJoints.Length == 0)
                    throw new XRProviderUnavailableException("The body skeleton is unavailable or not initialized.");
                _coordinates = coordinates;
                Frame = new XRBodyFrame(coordinates.skeletonFactory.generatedJoints.Length);
            }

            public void Refresh()
            {
                Frame.IsValid = false;
                Array.Clear(Frame.Poses, 0, Frame.Poses.Length);
                if (_coordinates == null || _coordinates.skeletonFactory?.generatedJoints == null ||
                    _coordinates.skeletonFactory.generatedJoints.Length != Frame.Poses.Length)
                    throw new InvalidOperationException("The captured body skeleton was removed or its joint count changed.");
                if (!_coordinates.IsTrackingDataValid) return;

                // Providers can swap the transforms for the same joint slots when tracking becomes valid.
                for (int i = 0; i < Frame.Poses.Length; ++i)
                {
                    if (!_coordinates.GetJointWorldPose(i, out var position, out var rotation))
                        throw new InvalidOperationException($"Body joint {i} is missing from a valid skeleton.");
                    Frame.Poses[i] = new Pose(position, rotation);
                }
                Frame.IsValid = true;
            }
            public void Dispose() => _coordinates = null;
        }
    }
}
