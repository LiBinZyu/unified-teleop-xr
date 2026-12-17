using System;
using System.Globalization;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CycloneDDS;
using UnityEngine;

namespace UTXR.Tianji
{
    [AddComponentMenu("UTXR/Tianji VLA Host Relay")]
    [DisallowMultipleComponent]
    public sealed class TianjiVlaHostRelay : MonoBehaviour
    {
        private const string HostUrl = "http://6.6.7.100:8000";

        private static readonly Pose RobotBaseInXrOrigin = Pose.identity;
        private static readonly Pose LeftToolInController = Pose.identity;
        private static readonly Pose RightToolInController = Pose.identity;

        private const long InputTimeoutNs = 250_000_000;
        private const float GripThreshold = 0.5f;
        private const uint PoseTrackingBits = 3;

        [StructLayout(LayoutKind.Sequential)]
        private struct JoySample
        {
            public DdsTime Stamp;
            public IntPtr Frame;
            public DdsSequence Axes, Buttons;
        }

        [Serializable]
        private class ActionReply
        {
            public bool success;
            public bool suppressed;
            public string error;
            public string reason;
        }

        [Serializable]
        private class BackendReply
        {
            public bool ok;
            public ActionReply data;
        }

        [Serializable]
        private class InterventionStatus
        {
            public bool active;
            public bool transitioning;
            public bool outcome_unknown;
        }

        private sealed class Arm
        {
            public int PoseReader, TrackingReader;
            public long PoseStamp, SentPoseStamp;
            public Vector3 Position;
            public Quaternion Rotation;
            public float Grip = float.NaN, Trigger = float.NaN;
            private bool _armed;

            public void Open(string side)
            {
                PoseReader = Subscribe($"rt/xr/{side}/controller_pose", DdsMessageType.GeometryPoseStamped, DdsQosPreset.SensorData);
                TrackingReader = Subscribe($"rt/xr/{side}/controller_tracking_state", DdsMessageType.StdUInt32, DdsQosPreset.StateTransient);
            }

            public void ReadPose(DdsRawSample sample)
            {
                if (sample.Take(PoseReader))
                {
                    var pose = Marshal.PtrToStructure<GeometryPoseStamped>(sample.Pointer);
                    var p = pose.pose.position;
                    var q = pose.pose.orientation;
                    UnityRosCoordinates.RosToUnity(p.x, p.y, p.z, q.x, q.y, q.z, q.w, out Position, out Rotation);
                    float norm = Quaternion.Dot(Rotation, Rotation);
                    PoseStamp = pose.header.frame_id == "xr_origin" && Finite(Position) &&
                        Finite(norm) && norm > 0.0001f ? pose.header.stamp.ToNanoseconds() : 0;
                }
                int result = CddsNative.cdds_take_uint32(TrackingReader, out uint flags);
                if (result < 0) throw new InvalidOperationException($"Tracking-state read failed ({result}).");
                if (result == 1 && (flags & PoseTrackingBits) != PoseTrackingBits) PoseStamp = 0;
            }

            public bool HasNewPose => PoseStamp != SentPoseStamp;

            public bool IsEnabled(long joyStamp, long now)
            {
                if (!Fresh(PoseStamp, now) || !Fresh(joyStamp, now) || !Finite(Grip))
                {
                    Disarm();
                    return false;
                }
                if (Grip <= GripThreshold) _armed = true;
                return _armed && Grip > GripThreshold;
            }

            public void Disarm() => _armed = false;

            public void Close()
            {
                CddsNative.cdds_destroy_entity(PoseReader);
                CddsNative.cdds_destroy_entity(TrackingReader);
                PoseReader = TrackingReader = 0;
                PoseStamp = SentPoseStamp = 0;
                Disarm();
            }
        }

        private readonly Arm _left = new(), _right = new();
        private DdsRawSample _pose, _joy;
        private int _joyReader;
        private long _joyStamp;
        private Uri _actionUri, _backendUri;
        private HttpClient _http;
        private Task<string> _request;
        private CancellationTokenSource _requestCancellation;
        private double _retryAt;
        private bool _paused;
        private bool _sourceSelectionStarted, _sourcesSelected;
        private int _lastActionSides;

        private void OnEnable()
        {
            var host = new Uri(HostUrl);
            _actionUri = new Uri(host, "/action");
            _backendUri = new UriBuilder(host.Scheme, host.Host, 8080).Uri;
            _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false });
            _retryAt = 0;
            _sourceSelectionStarted = _sourcesSelected = false;
        }

        private void LateUpdate()
        {
            if (_paused || _http == null) return;
            if (!CddsNative.cdds_is_initialized())
            {
                CloseInput();
                CancelRequest();
                return;
            }
            double time = Time.realtimeSinceStartupAsDouble;
            try
            {
                if (_request?.IsCompleted == true)
                {
                    var completed = _request;
                    CancelRequest();
                    string body = completed.GetAwaiter().GetResult();
                    if (!_sourcesSelected)
                    {
                        _sourcesSelected = true;
                    }
                    else
                    {
                        var reply = JsonUtility.FromJson<ActionReply>(body);
                        if (reply?.success != true)
                            throw new InvalidOperationException(reply?.error ?? "VLA Host rejected the EEF action.");
                        if (reply.suppressed)
                        {
                            _left.Disarm();
                            _right.Disarm();
                            Debug.LogWarning($"VLA Host suppressed the EEF action: {reply.reason}", this);
                        }
                    }
                }
                if (_joyReader == 0)
                {
                    if (time < _retryAt) return;
                    _pose = new DdsRawSample(DdsMessageType.GeometryPoseStamped);
                    _joy = new DdsRawSample(DdsMessageType.SensorJoy);
                    _left.Open("left");
                    _right.Open("right");
                    _joyReader = Subscribe("rt/xr/controller/input", DdsMessageType.SensorJoy, DdsQosPreset.Default);
                }

                _left.ReadPose(_pose);
                _right.ReadPose(_pose);
                if (_joy.Take(_joyReader))
                {
                    var joy = Marshal.PtrToStructure<JoySample>(_joy.Pointer);
                    _joyStamp = joy.Stamp.ToNanoseconds();
                    _left.Grip = Axis(joy.Axes, 3);
                    _right.Grip = Axis(joy.Axes, 7);
                    _left.Trigger = Axis(joy.Axes, 2);
                    _right.Trigger = Axis(joy.Axes, 6);
                }

                long now = DdsConfig.GetCurrentTimestampNs();
                bool left = _left.IsEnabled(_joyStamp, now);
                bool right = _right.IsEnabled(_joyStamp, now);
                if (_request != null || (!left && !right)) return;

                if (!_sourcesSelected)
                {
                    if (_sourceSelectionStarted) return;
                    _sourceSelectionStarted = true;
                    _requestCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    _request = SelectEefSources(_http, _actionUri, _backendUri, _requestCancellation.Token);
                    return;
                }

                int sides = (left ? 1 : 0) | (right ? 2 : 0);
                if (sides == _lastActionSides && !(left && _left.HasNewPose) && !(right && _right.HasNewPose)) return;

                // Each action replaces the full pair of EEF targets.
                var json = new StringBuilder("{\"control_mode\":\"eef\"");
                int sentSides = 0;
                if (left && AppendArm(json, "left", _left, LeftToolInController)) sentSides |= 1;
                if (right && AppendArm(json, "right", _right, RightToolInController)) sentSides |= 2;
                if (sentSides == 0) return;
                _requestCancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
                _request = PostJson(_http, _actionUri, json.Append('}').ToString(), _requestCancellation.Token);
                _lastActionSides = sentSides;
            }
            catch (Exception error)
            {
                CancelRequest();
                CloseInput();
                _retryAt = time + 1d;
                Debug.LogWarning($"Tianji VLA relay paused: {error.GetBaseException().Message}", this);
            }
        }

        private static bool AppendArm(StringBuilder json, string side, Arm arm, Pose tool)
        {
            var inverseBase = Quaternion.Inverse(RobotBaseInXrOrigin.rotation);
            var controllerRotation = arm.Rotation.normalized;
            var eefInXr = arm.Position + controllerRotation * tool.position;
            var position = inverseBase * (eefInXr - RobotBaseInXrOrigin.position);
            var orientation = (inverseBase * controllerRotation * tool.rotation).normalized;
            if (!Finite(position) || !Finite(Quaternion.Dot(orientation, orientation))) return false;
            UnityRosCoordinates.UnityToRos(position, orientation, out double x, out double y, out double z,
                out double qx, out double qy, out double qz, out double qw);
            json.AppendFormat(CultureInfo.InvariantCulture,
                ",\"eef_{0}\":[{1:R},{2:R},{3:R},{4:R},{5:R},{6:R},{7:R}]", side, x, y, z, qx, qy, qz, qw);
            if (Finite(arm.Trigger))
                json.AppendFormat(CultureInfo.InvariantCulture, ",\"gripper_{0}\":{1:R}", side, Mathf.Clamp01(arm.Trigger));
            arm.SentPoseStamp = arm.PoseStamp;
            return true;
        }

        private static async Task<string> SelectEefSources(HttpClient http, Uri host, Uri backend, CancellationToken token)
        {
            using var response = await http.GetAsync(new Uri(host, "/intervention/status"), token);
            response.EnsureSuccessStatusCode();
            var status = JsonUtility.FromJson<InterventionStatus>(await response.Content.ReadAsStringAsync());
            if (status == null || status.active || status.transitioning || status.outcome_unknown)
                throw new InvalidOperationException("VLA Host intervention status does not allow switching sources.");

            await SelectSource(http, backend, "set_ik_input", "{\"input\":2}", token);
            await SelectSource(http, backend, "set_input", "{\"input\":1}", token);
            return string.Empty;
        }

        private static async Task SelectSource(HttpClient http, Uri backend, string endpoint, string json, CancellationToken token)
        {
            string body = await PostJson(http, new Uri(backend, $"/api/v1/control/{endpoint}"), json, token);
            var reply = JsonUtility.FromJson<BackendReply>(body);
            if (reply?.ok != true || reply.data?.success != true)
                throw new InvalidOperationException($"{endpoint}: {reply?.data?.error ?? "Backend rejected the input selection."}");
        }

        private static async Task<string> PostJson(HttpClient http, Uri url, string json, CancellationToken token)
        {
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var response = await http.PostAsync(url, content, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        }

        private void OnApplicationPause(bool paused)
        {
            _paused = paused;
            if (!paused) return;
            CancelRequest();
            CloseInput();
        }

        private void OnDisable()
        {
            CancelRequest();
            CloseInput();
            _http?.Dispose();
            _http = null;
        }

        private void CancelRequest()
        {
            if (_request == null) return;
            _requestCancellation.Cancel();
            _requestCancellation.Dispose();
            // Observe failures even when the component stops before LateUpdate can handle the result.
            _ = _request.ContinueWith(task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted);
            _request = null;
            _requestCancellation = null;
        }

        private void CloseInput()
        {
            if (_pose == null && _joy == null) return;
            _left.Close();
            _right.Close();
            CddsNative.cdds_destroy_entity(_joyReader);
            _joyReader = 0;
            _joyStamp = 0;
            _lastActionSides = 0;
            _joy?.Dispose();
            _pose?.Dispose();
            _joy = _pose = null;
        }

        private static int Subscribe(string topic, DdsMessageType type, DdsQosPreset qos)
        {
            int handle = CddsNative.cdds_create_subscriber(topic, type, qos);
            if (handle <= 0) throw new InvalidOperationException($"Subscribe to {topic} failed ({handle}).");
            return handle;
        }

        private static bool Fresh(long stamp, long now) => Math.Abs(now - stamp) < InputTimeoutNs;
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);

        private static float Axis(DdsSequence axes, int index) =>
            axes.buffer != IntPtr.Zero && axes.length > index
                ? BitConverter.Int32BitsToSingle(Marshal.ReadInt32(axes.buffer, index * sizeof(float)))
                : float.NaN;
    }
}
