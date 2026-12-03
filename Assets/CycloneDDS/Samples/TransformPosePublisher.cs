using UnityEngine;

namespace CycloneDDS.Samples
{
    [DisallowMultipleComponent]
    public sealed class TransformPosePublisher : MonoBehaviour
    {
        [SerializeField] private string peerIp = "127.0.0.1";
        [SerializeField, Min(0)] private int domainId;
        [SerializeField] private string topic = "rt/object/pose";
        [SerializeField] private string frameId = "world";
        [SerializeField, Min(1)] private int publishRateHz = 30;

        private int _publisher;
        private double _nextPublishTime;

        private void OnEnable()
        {
            // The native plugin has one DDS participant per process.
            if (CddsNative.cdds_is_initialized())
            {
                StopWithError("Stop the active DDS session before enabling this example.");
                return;
            }

            int result = CddsNative.cdds_init(domainId, peerIp);
            if (result != 0)
            {
                StopWithError($"DDS initialization failed: {result}.");
                return;
            }

            _publisher = CddsNative.cdds_create_publisher(topic, DdsMessageType.GeometryPoseStamped, DdsQosPreset.Default);
            if (_publisher <= 0)
            {
                CddsNative.cdds_shutdown();
                StopWithError($"DDS pose writer creation failed: {_publisher}.");
                return;
            }

            _nextPublishTime = Time.unscaledTimeAsDouble;
        }

        private void Update()
        {
            double now = Time.unscaledTimeAsDouble;
            if (now < _nextPublishTime) return;
            _nextPublishTime = now + 1d / publishRateHz;

            transform.GetPositionAndRotation(out var position, out var rotation);
            UnityRosCoordinates.UnityToRos(position, rotation, out double x, out double y, out double z,
                out double qx, out double qy, out double qz, out double qw);
            int result = CddsNative.cdds_publish_pose_stamped(_publisher, DdsConfig.GetCurrentTimestampNs(), frameId,
                x, y, z, qx, qy, qz, qw);
            if (result < 0) StopWithError($"DDS pose publish failed: {result}.");
        }

        private void OnDisable()
        {
            if (_publisher <= 0) return;
            // Shutdown releases the writer and the participant owned by this example.
            CddsNative.cdds_shutdown();
            _publisher = 0;
        }

        private void StopWithError(string message)
        {
            Debug.LogError(message, this);
            enabled = false;
        }
    }
}
