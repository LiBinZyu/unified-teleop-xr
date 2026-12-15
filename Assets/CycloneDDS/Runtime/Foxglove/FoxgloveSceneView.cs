using System.Threading.Tasks;
using UnityEngine;

namespace CycloneDDS.Foxglove
{
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(50)]
    [AddComponentMenu("CycloneDDS/Foxglove Scene View")]
    public sealed class FoxgloveSceneView : MonoBehaviour
    {
        [SerializeField, ReadOnly] private string sceneTopic = "rt/foxglove/scene";
        [SerializeField, ReadOnly] private string transformsTopic = "rt/foxglove/frame_transforms";
        [SerializeField, ReadOnly] private string fixedFrame = "world";
        [Tooltip("Optional TF relative to the fixed frame. Leave empty to frame the whole scene.")]
        [SerializeField, ReadOnly] private string followFrame = "";
        public bool renderScene = true;

        private FoxgloveSceneSubscription _subscription;
        private FoxgloveSceneSubscription.Frame _currentFrame;
        private FoxglovePrimitiveRenderer _renderer;
        private Task _closing;
        private bool _truncated, _paused;
        private bool _measureBounds;
        private double _nextBoundsMeasurement;
        private Bounds? _sceneBounds;
        public (Vector3 Position, Quaternion? Heading)? GoalMarker { get; set; }

        public string FixedFrame => fixedFrame;
        public bool TryGetMapBounds(out Bounds bounds, out Vector3 center)
        {
            bounds = default;
            center = default;
            if (!IsReceiving || _subscription.Error != null) return false;
            if (Time.unscaledTimeAsDouble >= _nextBoundsMeasurement) _measureBounds = true;
            if (_sceneBounds is not Bounds sceneBounds) return false;
            bounds = sceneBounds;
            if (string.IsNullOrEmpty(followFrame)) { center = bounds.center; return true; }
            if (followFrame == fixedFrame) return true;
            var frame = _currentFrame;
            if (frame == null || !frame.HasFollowPose ||
                System.Diagnostics.Stopwatch.GetTimestamp() - frame.Received > System.Diagnostics.Stopwatch.Frequency / 5)
                return false;
            frame.FollowPose.ToUnity(out center, out _);
            return float.IsFinite(center.sqrMagnitude);
        }

        public bool IsReceiving => _subscription?.Receiving == true;
        public int DrawnPrimitiveCount { get; private set; }
        public string LastError { get; private set; }

        public void SetRenderingEnabled(bool value) => renderScene = value;

        private void OnEnable()
        {
            var primitiveShader = Resources.Load<Shader>("FoxglovePrimitive");
            var modelMaterial = Resources.Load<Material>("FoxgloveModel");
            if (primitiveShader == null || modelMaterial == null || string.IsNullOrWhiteSpace(sceneTopic) ||
                string.IsNullOrWhiteSpace(transformsTopic) || string.IsNullOrWhiteSpace(fixedFrame) ||
                (!string.IsNullOrEmpty(followFrame) && string.IsNullOrWhiteSpace(followFrame)))
            {
                Debug.LogError($"[FoxgloveScene] Scene={name} Topic={sceneTopic} Frame={fixedFrame}: invalid shader, model material, topics or frames.", this);
                enabled = false;
                return;
            }
            _renderer = new FoxglovePrimitiveRenderer(primitiveShader, modelMaterial);
        }

        private void LateUpdate()
        {
            DrawnPrimitiveCount = 0;
            if (_paused) return;
            if (_closing != null && !_closing.IsCompleted) return;
            _closing = null;
            if (_subscription == null)
            {
                LastError = null;
                _truncated = false;
                _subscription = new FoxgloveSceneSubscription(sceneTopic, transformsTopic, fixedFrame,
                    followFrame == fixedFrame ? null : followFrame);
            }

            var error = _subscription.Error;
            if (error != null)
            {
                if (LastError == null)
                {
                    LastError = error.Message;
                    Debug.LogException(error, this);
                }
                return;
            }

            var frame = _currentFrame = _subscription.Latest();
            if (!_truncated && frame.Truncated != 0)
                Debug.LogWarning("Foxglove Scene exceeded its visible primitive limit.", this);
            _truncated = frame.Truncated != 0;
            if (renderScene)
            {
                DrawnPrimitiveCount = _renderer.Draw(transform, frame, _measureBounds, out var bounds);
                if (_measureBounds)
                {
                    _sceneBounds = bounds;
                    _measureBounds = false;
                    _nextBoundsMeasurement = Time.unscaledTimeAsDouble + 1d;
                }
                if (GoalMarker is { } goal) _renderer.DrawGoal(transform, goal.Position, goal.Heading);
            }
            if (!renderScene || !IsReceiving) ClearBounds();
        }

        private void ClearBounds()
        {
            _sceneBounds = null;
            _measureBounds = false;
            _nextBoundsMeasurement = 0d;
        }

        private void StopReceiving()
        {
            ClearBounds();
            _currentFrame = null;
            if (_subscription == null) return;
            _closing = _subscription.Stop();
            _subscription = null;
        }

        private void OnDisable()
        {
            StopReceiving();
            _renderer?.Dispose();
            _renderer = null;
            DrawnPrimitiveCount = 0;
        }

        private void OnApplicationPause(bool paused)
        {
            _paused = paused;
            if (paused) StopReceiving();
        }
    }
}
