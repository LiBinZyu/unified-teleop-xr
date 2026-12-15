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
        [SerializeField] private string hostUrl;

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

            public bool HasAction(long joyStamp, long now)
            {
                if (!Fresh(PoseStamp, now) || !Fresh(joyStamp, now) || !Finite(Grip))
                {
                    Disarm();
                    return false;
                }
                if (Grip <= GripThreshold) _armed = true;
                return _armed && Grip > GripThreshold && PoseStamp != SentPoseStamp;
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
        private Uri _actionUri;
        private HttpClient _http;
        private Task<string> _request;
        private CancellationTokenSource _requestCancellation;
        private double _retryAt;
        private bool _paused;

        private void OnEnable()
        {
            if (!Uri.TryCreate(hostUrl, UriKind.Absolute, out var host) ||
                (host.Scheme != Uri.UriSchemeHttp && host.Scheme != Uri.UriSchemeHttps))
            {
                Debug.LogWarning("Set the VLA Host URL.", this);
                enabled = false;
                return;
            }

            _actionUri = new Uri(host, "/action");
            _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false });
            _retryAt = 0;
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
                    var reply = JsonUtility.FromJson<ActionReply>(completed.GetAwaiter().GetResult());
                    if (reply?.success != true) throw new InvalidOperationException("VLA Host rejected the EEF action.");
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
                bool left = _left.HasAction(_joyStamp, now);
                bool right = _right.HasAction(_joyStamp, now);
                if (_request != null || (!left && !right)) return;

                var json = new StringBuilder("{\"control_mode\":\"eef\",\"action_mode\":\"absolute\"");
                int headerLength = json.Length;
                if (left) AppendArm(json, "left", _left, LeftToolInController);
                if (right) AppendArm(json, "right", _right, RightToolInController);
                if (json.Length == headerLength) return;
                _requestCancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
                _request = PostAction(_http, _actionUri, json.Append('}').ToString(), _requestCancellation.Token);
            }
            catch (Exception error)
            {
                CancelRequest();
                CloseInput();
                _retryAt = time + 1d;
                Debug.LogWarning($"Tianji VLA relay paused: {error.GetBaseException().Message}", this);
            }
        }

        private static void AppendArm(StringBuilder json, string side, Arm arm, Pose tool)
        {
            var inverseBase = Quaternion.Inverse(RobotBaseInXrOrigin.rotation);
            var controllerRotation = arm.Rotation.normalized;
            var eefInXr = arm.Position + controllerRotation * tool.position;
            var position = inverseBase * (eefInXr - RobotBaseInXrOrigin.position);
            var orientation = (inverseBase * controllerRotation * tool.rotation).normalized;
            if (!Finite(position) || !Finite(Quaternion.Dot(orientation, orientation))) return;
            UnityRosCoordinates.UnityToRos(position, orientation, out double x, out double y, out double z,
                out double qx, out double qy, out double qz, out double qw);
            json.AppendFormat(CultureInfo.InvariantCulture,
                ",\"eef_{0}\":[{1:R},{2:R},{3:R},{4:R},{5:R},{6:R},{7:R}]", side, x, y, z, qx, qy, qz, qw);
            if (Finite(arm.Trigger))
                json.AppendFormat(CultureInfo.InvariantCulture, ",\"gripper_{0}\":{1:R}", side, Mathf.Clamp01(arm.Trigger));
            arm.SentPoseStamp = arm.PoseStamp;
        }

        private static async Task<string> PostAction(HttpClient http, Uri url, string json, CancellationToken token)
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
