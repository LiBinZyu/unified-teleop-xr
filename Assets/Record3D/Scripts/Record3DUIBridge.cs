using Network.InterfaceInfo;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using UTXR.Prefs;

namespace Record3D
{
    public class Record3DUIBridge : MonoBehaviour
    {
        [Header("Target Manager (Optional, defaults to Instance)")]
        [SerializeField] private Record3DManager _manager;

        [Header("Network Configuration")]
        [Tooltip("TMP_InputField for iOS device IP (Target IP)")]
        [SerializeField] private TMP_InputField _targetIpInputField;
        [Tooltip("TMP_Dropdown for selecting local network interface")]
        [SerializeField] private TMP_Dropdown _interfaceDropdown;

        [Header("Pipeline Overall Switch (Toggle)")]
        [SerializeField] private Toggle _record3dToggle;

        [Header("Sliders")]
        [SerializeField] private Slider _ingestFpsSlider;
        [SerializeField] private Slider _meshLodSlider;
        [SerializeField] private Slider _pointStepSlider;
        [SerializeField] private Slider _pointSizeSlider;
        [SerializeField] private Slider _ditherRangeSlider;

        [Header("Slider Value Labels")]
        [SerializeField] private TMP_Text _ingestFpsText;
        [SerializeField] private TMP_Text _meshLodText;
        [SerializeField] private TMP_Text _pointStepText;
        [SerializeField] private TMP_Text _pointSizeText;
        [SerializeField] private TMP_Text _ditherRangeText;

        [Header("Dropdown")]
        [SerializeField] private TMP_Dropdown _renderingModeDropdown;

        [Header("Live Video Controls")]
        [SerializeField] private Slider _stereoFlowSlider;
        [SerializeField] private TMP_Text _stereoFlowText;
        [SerializeField] private Toggle _stereoVideoToggle;
        [SerializeField] private Slider _windowDistanceSlider;
        [SerializeField] private TMP_Text _windowDistanceText;
        [SerializeField] private Slider _imageRotationSlider;
        [SerializeField] private TMP_Text _imageRotationText;

        [Header("Buttons")]
        [SerializeField] private Button _startPipelineButton;
        [SerializeField] private Button _stopPipelineButton;
        [SerializeField] private Button _resetPoseButton;

        private readonly PrefBindings _bindings = new();
        private Record3DManager _target;
        private bool _started;

        private void Start()
        {
            _started = true;
            BindControls();
        }

        private void OnEnable()
        {
            if (_started) BindControls();
        }

        private void OnDisable()
        {
            _bindings.Clear();
            if (_stereoVideoToggle != null && _target != null)
            {
                _stereoVideoToggle.onValueChanged.RemoveListener(_target.SetStereoVideoEnabled);
                _target.OnStereoVideoChanged -= SyncStereoToggle;
            }
            NetworkInterfacePrefBridge.UnbindDropdown(_interfaceDropdown);
            if (_startPipelineButton != null) _startPipelineButton.onClick.RemoveListener(StartPipeline);
            if (_stopPipelineButton != null) _stopPipelineButton.onClick.RemoveListener(StopPipeline);
            if (_resetPoseButton != null) _resetPoseButton.onClick.RemoveListener(ResetPose);
        }

        private void BindControls()
        {
            _target = _manager != null ? _manager : Record3DManager.Instance;
            if (_target == null)
            {
                Debug.LogError("Record3D UI requires an active Record3DManager.", this);
                return;
            }

            _bindings.Add(PrefsUI.Bind(_targetIpInputField, Record3DPrefs.TargetIp, _target.DeviceIp, ApplyTargetIp,
                value => value.Length != 0));
            _bindings.Add(PrefsUI.Bind(_record3dToggle, Record3DPrefs.Enabled,
                PlayerPrefsManager.Get(Record3DPrefs.Enabled), ApplyPipelineEnabled));
            _bindings.Add(PrefsUI.Bind(_ingestFpsSlider, Record3DPrefs.IngestFps, _target.IngestFps, value => _target.IngestFps = value));
            _bindings.Add(PrefsUI.Bind(_meshLodSlider, Record3DPrefs.MeshLod, _target.MeshLod, value => _target.MeshLod = value));
            _bindings.Add(PrefsUI.Bind(_pointStepSlider, Record3DPrefs.PointStep, _target.PointStep, value => _target.PointStep = value));
            _bindings.Add(PrefsUI.Bind(_pointSizeSlider, Record3DPrefs.PointSize, _target.PointSize, value => _target.PointSize = value));
            _bindings.Add(PrefsUI.Bind(_ditherRangeSlider, Record3DPrefs.DitherRange, _target.DitherRange, value => _target.DitherRange = value));
            _bindings.Add(PrefsUI.Bind(_renderingModeDropdown, Record3DPrefs.Mode, _target.RenderingMode, _target.SwitchRenderingMode));

            _bindings.Add(PrefsUI.Bind(_ingestFpsText, Record3DPrefs.IngestFps, _target.IngestFps, "{0}"));
            _bindings.Add(PrefsUI.Bind(_meshLodText, Record3DPrefs.MeshLod, _target.MeshLod, "{0}"));
            _bindings.Add(PrefsUI.Bind(_pointStepText, Record3DPrefs.PointStep, _target.PointStep, "{0}"));
            _bindings.Add(PrefsUI.Bind(_pointSizeText, Record3DPrefs.PointSize, _target.PointSize, "{0:0.0}"));
            _bindings.Add(PrefsUI.Bind(_ditherRangeText, Record3DPrefs.DitherRange, _target.DitherRange, "{0:0.0000}"));

            BindVideoControls();
            RefreshInterfaceDropdown();
            if (_startPipelineButton != null) _startPipelineButton.onClick.AddListener(StartPipeline);
            if (_stopPipelineButton != null) _stopPipelineButton.onClick.AddListener(StopPipeline);
            if (_resetPoseButton != null) _resetPoseButton.onClick.AddListener(ResetPose);
        }

        private void BindVideoControls()
        {
            if (_stereoFlowSlider != null)
            {
                SetStereoFlow((int)_target.StereoFlow);
                _bindings.Add(PrefsUI.Bind(_stereoFlowSlider, (int)_target.StereoFlow, SetStereoFlow));
            }
            if (_stereoVideoToggle != null)
            {
                SyncStereoToggle(_target.StereoVideoEnabled);
                _stereoVideoToggle.onValueChanged.AddListener(_target.SetStereoVideoEnabled);
                _target.OnStereoVideoChanged += SyncStereoToggle;
            }
            if (_windowDistanceSlider != null)
            {
                SetWindowDistance(_target.StereoDistanceMeters);
                _bindings.Add(PrefsUI.Bind(_windowDistanceSlider, _target.StereoDistanceMeters, SetWindowDistance));
            }
            if (_imageRotationSlider != null)
            {
                SetImageRotation(_target.ImageRotation);
                _bindings.Add(PrefsUI.Bind(_imageRotationSlider, Record3DPrefs.ImageRotation, _target.ImageRotation, SetImageRotation));
            }
        }

        private void SetStereoFlow(int index)
        {
            _target.StereoFlow = (Record3DStereoFlow)index;
            if (_stereoFlowText != null)
                _stereoFlowText.text = _target.StereoFlow switch
                {
                    Record3DStereoFlow.RowFlowV2 => "High",
                    Record3DStereoFlow.RowFlowV3Sym => "Best",
                    _ => "Fast"
                };
        }

        private void SyncStereoToggle(bool enabled) => _stereoVideoToggle.isOn = enabled;

        private void SetWindowDistance(float distance)
        {
            _target.StereoDistanceMeters = distance;
            if (_windowDistanceText != null) _windowDistanceText.SetText("{0:0.00} m", _target.StereoDistanceMeters);
        }

        private void SetImageRotation(int quarterTurns)
        {
            _target.ImageRotation = quarterTurns;
            if (_imageRotationText != null) _imageRotationText.SetText("{0:0}°", _target.ImageRotation * 90);
        }

        private void RefreshInterfaceDropdown()
        {
            if (_interfaceDropdown == null) return;
            NetworkInterfacePrefBridge.BindDropdown(_interfaceDropdown, Record3DPrefs.InterfaceId,
                _target.InterfaceId, (info, _) => _target.InterfaceId = info.Id, _target.DeviceIp);
        }

        private void ApplyTargetIp(string ip)
        {
            string interfaceId = _target.InterfaceId;
            if (NetworkInfoService.FindInterfaceBySubnet(ip, out var matched, out _))
            {
                interfaceId = matched.Id;
                PlayerPrefsManager.Set(Record3DPrefs.InterfaceId, interfaceId);
            }
            _target.SetTargetNetwork(ip, interfaceId);
            RefreshInterfaceDropdown();
        }

        private void ApplyPipelineEnabled(bool value)
        {
            if (value == _target.IsPipelineRunning) return;
            if (value) _target.StartPipeline();
            else _target.StopPipeline();
        }

        private void StartPipeline() => SetPipelineEnabled(true);
        private void StopPipeline() => SetPipelineEnabled(false);
        private void ResetPose() => _target.ResetPose();

        private void SetPipelineEnabled(bool value)
        {
            PlayerPrefsManager.Set(Record3DPrefs.Enabled, value);
            if (_record3dToggle != null) _record3dToggle.SetIsOnWithoutNotify(value);
            ApplyPipelineEnabled(value);
        }
    }
}
