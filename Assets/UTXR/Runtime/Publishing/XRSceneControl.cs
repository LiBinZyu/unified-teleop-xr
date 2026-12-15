using System;
using CycloneDDS;
using CycloneDDS.Foxglove;
using UnityEngine;
using Logger = UTXR.Core.Logger;

namespace UTXR.Publishing
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(FoxgloveSceneView))]
    public sealed class XRSceneControl : MonoBehaviour, IXRDataCapture
    {
        [SerializeField] private XRInputDdsRouter router;
        [SerializeField, ReadOnly] private string goalTopic = XRPublishConfiguration.GoalPoseTopic;

        private FoxgloveSceneView _scene;
        private XRPublishConfiguration _inputs;
        private Pose _pending;
        private float _minimumAimDistanceSquared;
        private bool _aiming, _queued;

        internal FoxgloveSceneView Scene => _scene;
        private bool GoalEnabled { get; set; }
        private string DdsTopic => "rt" + goalTopic;

        private void OnEnable()
        {
            _scene = GetComponent<FoxgloveSceneView>();
            _inputs = router != null ? router.Configuration : null;
            if (_inputs == null || !ValidTopic(goalTopic) ||
                !ValidFrame(_scene.FixedFrame) || !ValidSceneTransform())
            {
                Report("Invalid router, topic, fixed frame or Scene transform.", LogType.Error);
                enabled = false;
                return;
            }

            router.PublishingChanged += OnPublishingChanged;
            _inputs.MessagesChanged += OnMessagesChanged;
            OnMessagesChanged();
        }

        private static bool ValidTopic(string value)
        {
            if (string.IsNullOrEmpty(value) || value[0] != '/' || value.Length < 2) return false;
            int tokenStart = 1;
            for (int i = 1; i < value.Length; i++)
            {
                char c = value[i];
                if (c == '/' && i > tokenStart && i + 1 < value.Length) { tokenStart = i + 1; continue; }
                if (c == '_' || c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' ||
                    (i > tokenStart && c is >= '0' and <= '9')) continue;
                return false;
            }
            return true;
        }

        private static bool ValidFrame(string value) =>
            !string.IsNullOrWhiteSpace(value) && value[0] != '/' && value.IndexOfAny(new[] { ' ', '\t', '\n' }) < 0;

        internal bool ValidSceneTransform() =>
            Vector3.Dot(transform.up, Vector3.up) > .99999f && (transform.lossyScale - Vector3.one).sqrMagnitude < .00001f;

        internal XRPublishRoute BuildGoalRoute()
        {
            var view = _scene != null ? _scene : GetComponent<FoxgloveSceneView>();
            if (!ValidTopic(goalTopic) || !ValidFrame(view.FixedFrame))
                throw new InvalidOperationException("Invalid Goal Pose topic or fixed frame.");
            var source = new XRPublishSource("Scene goal pose", () => this);
            return XRPublishRoute.Create<XRSceneControl>(source,
                new XRPublishChannel(DdsTopic, DdsMessageType.GeometryPoseStamped, DdsQosPreset.Default,
                    convertCoordinates: true, frameId: view.FixedFrame),
                "Confirmed Scene pose", static scene => scene.TakeGoal());
        }

        void IXRDataCapture.Refresh() { }
        void IDisposable.Dispose() => CancelInteraction();

        private XRPublishSample? TakeGoal()
        {
            if (!_queued) return null;
            _queued = false;
            if (!Ready || !router.HasReader(DdsTopic))
            {
                _scene.GoalMarker = null;
                Report("Goal discarded before writing: navigation unavailable or no DDS reader.", LogType.Warning);
                return null;
            }

            Report("Sending goal.", LogType.Log);
            return new XRPublishSample(vector: _pending.position, rotation: _pending.rotation);
        }

        internal bool Ready => GoalEnabled && isActiveAndEnabled && _scene != null && _scene.isActiveAndEnabled &&
            _scene.IsReceiving && router != null && router.IsPublishing && !_inputs.HasManualStickInput && ValidSceneTransform();

        internal bool BeginGoal(Vector3 point, float minimumAimDistance)
        {
            if (!Ready || _aiming || _queued || !float.IsFinite(point.sqrMagnitude)) return false;
            point.y = 0f;
            _minimumAimDistanceSquared = minimumAimDistance * minimumAimDistance;
            _scene.GoalMarker = (point, null);
            _aiming = true;
            return true;
        }

        internal void AimGoal(Vector3 point)
        {
            if (!_aiming || _scene.GoalMarker is not { } marker) return;
            Vector3 direction = point - marker.Position;
            direction.y = 0f;
            float distanceSquared = direction.sqrMagnitude;
            marker.Heading = float.IsFinite(distanceSquared) && distanceSquared >= _minimumAimDistanceSquared
                ? Quaternion.LookRotation(direction) : null;
            _scene.GoalMarker = marker;
        }

        internal void EndGoal(bool confirm)
        {
            if (!_aiming) return;
            _aiming = false;
            if (confirm && Ready && _scene.GoalMarker is { } marker && marker.Heading is Quaternion heading)
            {
                if (router.HasReader(DdsTopic))
                {
                    _pending = new Pose(marker.Position, heading);
                    _queued = true;
                    return;
                }
                Report("Goal rejected: no DDS reader.", LogType.Warning);
            }
            _scene.GoalMarker = null;
        }

        internal void CancelInteraction()
        {
            EndGoal(false);
            if (_queued) _scene.GoalMarker = null;
            _queued = false;
        }

        private void OnPublishingChanged(bool publishing)
        {
            if (!publishing) CancelInteraction();
        }

        private void OnMessagesChanged()
        {
            bool next = _inputs.goalPoseMessage.enabled;
            if (next == GoalEnabled) return;
            GoalEnabled = next;
            if (!next)
            {
                CancelInteraction();
                if (_scene != null) _scene.GoalMarker = null;
            }
        }

        private void OnApplicationFocus(bool focused) { if (!focused) CancelInteraction(); }
        private void OnApplicationPause(bool paused) { if (paused) CancelInteraction(); }

        private void OnDisable()
        {
            CancelInteraction();
            if (router != null) router.PublishingChanged -= OnPublishingChanged;
            if (_inputs != null) _inputs.MessagesChanged -= OnMessagesChanged;
            if (_scene != null) _scene.GoalMarker = null;
            GoalEnabled = false;
        }

        private void Report(string message, LogType type) =>
            Logger.LogApp($"[XRSceneControl] Scene={name} Topic={goalTopic} Frame={_scene?.FixedFrame}: {message}", type);
    }
}
