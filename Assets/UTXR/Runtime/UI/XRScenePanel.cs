using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.UI;
using UTXR.Publishing;

namespace UTXR.UI
{
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(60)]
    [RequireComponent(typeof(Canvas), typeof(TrackedDeviceGraphicRaycaster), typeof(GraphicRaycaster))]
    public sealed class XRScenePanel : MonoBehaviour
    {
        private const float SceneRayDistance = 30f;
        private const float SceneAimDistance = .12f;
        private const float MapAimFraction = .025f;
        private const float CameraSmoothTime = .25f;
        [SerializeField] private RawImage map;

        private XRSceneControl _control;
        private Canvas _canvas;
        private UIPointerSurfaceInput _mapInput;
        private Camera _camera;
        private RenderTexture _texture;
        private XRUIInputModule _sceneModule;
        private PointerEventData _scenePointer;
        private bool _mapGesture, _framing;
        private Vector3 _frameCenter, _cameraTarget, _cameraVelocity;
        private float _zoomTarget, _zoomVelocity, _frameFloor;
        private Bounds _framedBounds;

        private void Awake()
        {
            _control = GetComponentInParent<XRSceneControl>();
            _canvas = GetComponent<Canvas>();
            if (_control != null && _control.gameObject.layer == LayerMask.NameToLayer("UTXR Scene") &&
                map != null && map.transform.IsChildOf(transform) && map.raycastTarget && map.TryGetComponent(out _mapInput)) return;
            UTXR.Core.Logger.LogApp($"[XRScenePanel] Scene={name}: assign the map RawImage with UIPointerSurfaceInput and a Scene control on the UTXR Scene layer.", LogType.Error);
            enabled = false;
        }

        private void OnEnable()
        {
            if (_mapInput == null) return;
            _mapInput.Pressed.AddListener(OnMapPress);
            _mapInput.Dragged.AddListener(OnMapDrag);
            _mapInput.Released.AddListener(OnMapRelease);
            _mapInput.Canceled.AddListener(CancelMapGoal);
        }

        private void LateUpdate()
        {
            var scene = _control.Scene;
            if (_canvas.isActiveAndEnabled && map.isActiveAndEnabled && scene != null && scene.isActiveAndEnabled &&
                scene.renderScene && scene.TryGetMapBounds(out var bounds, out var center))
            {
                center.y = 0;
                if (!_mapGesture)
                {
                    if (_camera == null || bounds != _framedBounds || center != _frameCenter) FrameCamera(bounds, center);
                    UpdateCameraPosition();
                }
                _camera.enabled = true;
            }
            else if (_camera != null) _camera.enabled = false;

            if (_mapGesture && (!_camera.enabled || !_control.Ready)) _mapInput.CancelGesture();
            if (_sceneModule == null) return;
            if (!_control.Ready || !_sceneModule.isActiveAndEnabled || !_canvas.isActiveAndEnabled) DisarmSceneGoal();
            else if (_scenePointer != null)
            {
                if (TryScenePoint(_scenePointer, out Vector3 point)) _control.AimGoal(point);
                else DisarmSceneGoal();
            }
        }

        private void CreateCamera()
        {
            var cameraObject = new GameObject("Scene Navigation Camera");
            cameraObject.transform.SetParent(_control.transform, false);
            cameraObject.transform.localRotation = Quaternion.Euler(90, 0, 0);
            _camera = cameraObject.AddComponent<Camera>();
            _camera.cullingMask = 1 << _control.gameObject.layer;
            _camera.orthographic = true;
            _camera.nearClipPlane = .05f;
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = Color.clear;
            _camera.stereoTargetEye = StereoTargetEyeMask.None;
            _texture = new RenderTexture(512, 512, 24, RenderTextureFormat.ARGB32) { name = "UTXR Navigation Map" };
            _camera.targetTexture = _texture;
            map.texture = _texture;
        }

        private void FrameCamera(Bounds bounds, Vector3 center)
        {
            _framedBounds = bounds;
            _frameCenter = center;
            Vector3 delta = center - bounds.center;
            float halfWidth = bounds.extents.x + Mathf.Abs(delta.x);
            float halfDepth = bounds.extents.z + Mathf.Abs(delta.z);
            float height = Mathf.Max(0f, bounds.max.y) + 1f;
            _zoomTarget = Mathf.Max(.25f, Mathf.Max(halfWidth, halfDepth) * 1.1f);
            _cameraTarget = center + Vector3.up * height;
            _frameFloor = Mathf.Min(0f, bounds.min.y);
            _framing = true;
            if (_camera != null) return;
            CreateCamera();
            _camera.transform.localPosition = _cameraTarget;
            _camera.orthographicSize = _zoomTarget;
            _cameraVelocity = Vector3.zero;
            _zoomVelocity = 0f;
        }

        private void UpdateCameraPosition()
        {
            float dt = Time.unscaledDeltaTime;
            if (!_framing || dt <= 0f) return;
            var cameraTransform = _camera.transform;
            Vector3 position = Vector3.SmoothDamp(cameraTransform.localPosition, _cameraTarget, ref _cameraVelocity,
                CameraSmoothTime, Mathf.Infinity, dt);
            float size = Mathf.SmoothDamp(_camera.orthographicSize, _zoomTarget, ref _zoomVelocity,
                CameraSmoothTime, Mathf.Infinity, dt);
            if ((position - _cameraTarget).sqrMagnitude < 1e-8f && Mathf.Abs(size - _zoomTarget) < .0001f)
            {
                position = _cameraTarget;
                size = _zoomTarget;
                _cameraVelocity = Vector3.zero;
                _zoomVelocity = 0f;
                _framing = false;
            }
            cameraTransform.localPosition = position;
            _camera.orthographicSize = size;
            _camera.farClipPlane = Mathf.Max(2f, position.y - _frameFloor + 1f);
        }

        private void OnMapPress(Vector2 uv)
        {
            if (!CanAimOnMap() || _scenePointer != null) return;
            var size = map.uvRect.size;
            float minimumDistance = 2f * _camera.orthographicSize * MapAimFraction * Mathf.Min(Mathf.Abs(size.x), Mathf.Abs(size.y));
            if (minimumDistance <= 0f || !_control.BeginGoal(MapPoint(uv), minimumDistance)) return;
            _mapGesture = true;
            _cameraVelocity = Vector3.zero;
            _zoomVelocity = 0f;
            DisarmSceneGoal();
        }

        private void OnMapDrag(Vector2 uv)
        {
            if (_mapGesture) _control.AimGoal(MapPoint(uv));
        }

        private void OnMapRelease(Vector2 uv)
        {
            if (!_mapGesture) return;
            _mapGesture = false;
            bool confirm = CanAimOnMap();
            if (confirm) _control.AimGoal(MapPoint(uv));
            _control.EndGoal(confirm);
        }

        private void CancelMapGoal()
        {
            if (!_mapGesture) return;
            _mapGesture = false;
            _control.EndGoal(false);
        }

        private bool CanAimOnMap() => _canvas.isActiveAndEnabled && map.isActiveAndEnabled &&
            _camera != null && _camera.enabled && _control.Ready && _control.Scene.renderScene &&
            _control.Scene.TryGetMapBounds(out _, out _);

        private Vector3 MapPoint(Vector2 uv)
        {
            var rect = map.uvRect;
            Vector2 offset = rect.position + Vector2.Scale(rect.size, uv) - Vector2.one * .5f;
            Vector3 center = _camera.transform.localPosition;
            center.y = 0f;
            return center + new Vector3(offset.x, 0, offset.y) * (2f * _camera.orthographicSize);
        }

        // Optional binding for an authored 3D-goal button.
        public void ToggleSceneGoal()
        {
            if (_sceneModule != null) { DisarmSceneGoal(); return; }
            if (!isActiveAndEnabled || _mapGesture || !_control.Ready || EventSystem.current == null ||
                !EventSystem.current.TryGetComponent(out _sceneModule)) return;
            _sceneModule.pointerDown += OnScenePress;
            _sceneModule.pointerUp += OnSceneRelease;
        }

        private void OnScenePress(GameObject target, PointerEventData data)
        {
            if (target != null || _mapGesture || _scenePointer != null || data.button != PointerEventData.InputButton.Left ||
                !TryScenePoint(data, out Vector3 point) || !_control.BeginGoal(point, SceneAimDistance)) return;
            _scenePointer = data;
        }

        private void OnSceneRelease(GameObject target, PointerEventData data)
        {
            if (_scenePointer == null || _scenePointer != data || data.button != PointerEventData.InputButton.Left) return;
            if (target == null && TryScenePoint(data, out Vector3 point))
            {
                _control.AimGoal(point);
                DisarmSceneGoal(true);
            }
            else DisarmSceneGoal();
        }

        private bool TryScenePoint(PointerEventData data, out Vector3 point)
        {
            point = default;
            if (data.pointerCurrentRaycast.gameObject != null) return false;
            var scene = _control.transform;
            var plane = new Plane(scene.up, scene.position);
            if (data is TrackedDeviceEventData tracked)
            {
                if (tracked.interactor is not Behaviour interactor || interactor is XRPokeInteractor ||
                    !interactor.isActiveAndEnabled || tracked.rayPoints == null) return false;

                var points = tracked.rayPoints;
                float remaining = SceneRayDistance;
                for (int i = 1; i < points.Count && remaining > 0; ++i)
                {
                    Vector3 delta = points[i] - points[i - 1];
                    float length = delta.magnitude;
                    if (length <= Mathf.Epsilon) continue;
                    var ray = new Ray(points[i - 1], delta);
                    if (plane.Raycast(ray, out float distance) && distance <= Mathf.Min(length, remaining))
                    {
                        point = scene.InverseTransformPoint(ray.GetPoint(distance));
                        return true;
                    }
                    remaining -= length;
                }
                return false;
            }

            Camera camera = _sceneModule.uiCamera;
            if (camera == null) return false;
            Ray screenRay = camera.ScreenPointToRay(data.position);
            if (!plane.Raycast(screenRay, out float screenDistance) || screenDistance > SceneRayDistance) return false;
            point = scene.InverseTransformPoint(screenRay.GetPoint(screenDistance));
            return true;
        }

        private void DisarmSceneGoal(bool confirm = false)
        {
            if (_scenePointer != null) _control.EndGoal(confirm);
            _scenePointer = null;
            if (_sceneModule == null) return;
            _sceneModule.pointerDown -= OnScenePress;
            _sceneModule.pointerUp -= OnSceneRelease;
            _sceneModule = null;
        }

        private void OnDisable()
        {
            DisarmSceneGoal();
            if (_mapInput != null)
            {
                _mapInput.CancelGesture();
                _mapInput.Pressed.RemoveListener(OnMapPress);
                _mapInput.Dragged.RemoveListener(OnMapDrag);
                _mapInput.Released.RemoveListener(OnMapRelease);
                _mapInput.Canceled.RemoveListener(CancelMapGoal);
            }
            if (_camera != null)
            {
                _camera.enabled = false;
                _camera.targetTexture = null;
                Destroy(_camera.gameObject);
                _camera = null;
            }
            if (_texture != null)
            {
                if (map != null && map.texture == _texture) map.texture = null;
                _texture.Release();
                Destroy(_texture);
                _texture = null;
            }
        }
    }
}
