using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace UTXR.UI
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Button))]
    public sealed class UIDragStick : MonoBehaviour, IPointerDownHandler, IInitializePotentialDragHandler,
        IDragHandler, IPointerUpHandler, ICancelHandler
    {
        [SerializeField] private Graphic hitArea;
        [SerializeField, Min(1)] private float dragRange = 30f;

        private Button _button;
        private RectTransform _puck, _space;
        private PointerEventData _pointer;
        private Vector2 _home, _press;
        internal Vector2 Value { get; private set; }
        internal bool Held => _pointer != null;

        private void Awake()
        {
            _button = GetComponent<Button>();
            _space = transform as RectTransform;
            _puck = _button.targetGraphic != null ? _button.targetGraphic.rectTransform : null;
            if (_space != null && _puck != null && _puck.parent == _space && hitArea != null &&
                hitArea.transform.IsChildOf(_space) && !hitArea.transform.IsChildOf(_puck) && hitArea.raycastTarget &&
                !_button.targetGraphic.raycastTarget && float.IsFinite(dragRange) && dragRange > 0) return;
            UTXR.Core.Logger.LogApp($"[UIDragStick] {name}: use a fixed raycastable hit area, a visual-only Button target graphic on a direct child, and a positive range.", LogType.Error);
            enabled = false;
        }

        public void OnInitializePotentialDrag(PointerEventData data) => data.useDragThreshold = false;

        public void OnPointerDown(PointerEventData data)
        {
            if (Held || data.button != PointerEventData.InputButton.Left || !_button.IsInteractable() ||
                !TryProject(data, out _press)) return;
            _home = _puck.anchoredPosition;
            _pointer = data;
        }

        public void OnDrag(PointerEventData data)
        {
            if (_pointer == data) data.eligibleForClick = false;
        }

        private void ApplyPosition(Vector2 local)
        {
            Vector2 delta = local - _press;
            delta.x = Mathf.Clamp(delta.x, -dragRange, dragRange);
            delta.y = Mathf.Clamp(delta.y, -dragRange, dragRange);
            var value = delta / dragRange;
            if (Value == value) return;
            Value = value;
            _puck.anchoredPosition = _home + delta;
        }

        private bool TryProject(PointerEventData data, out Vector2 point, bool requireHeld = false)
        {
            point = default;
            if (data is not TrackedDeviceEventData tracked)
                return RectTransformUtility.ScreenPointToLocalPointInRectangle(_space, data.position, data.pressEventCamera, out point);
            if (tracked.interactor is not Behaviour interactor || !interactor.isActiveAndEnabled ||
                !tracked.interactor.TryGetUIModel(out var model) || (requireHeld && !model.select)) return false;
            if (interactor is XRPokeInteractor)
            {
                point = _space.InverseTransformPoint(model.position);
                return true;
            }

            var points = tracked.rayPoints;
            var surface = hitArea.rectTransform;
            var plane = new Plane(surface.forward, surface.position);
            for (int i = 1; points != null && i < points.Count; ++i)
            {
                Vector3 start = points[i - 1], end = points[i];
                var ray = new Ray(start, end - start);
                if (!plane.Raycast(ray, out float distance) || distance * distance > (end - start).sqrMagnitude) continue;
                point = _space.InverseTransformPoint(ray.GetPoint(distance));
                return true;
            }
            return false;
        }

        private void LateUpdate()
        {
            if (_pointer == null) return;
            var module = _pointer.currentInputModule;
            if (!_button.isActiveAndEnabled || !_button.IsInteractable() || !hitArea.isActiveAndEnabled ||
                !hitArea.raycastTarget || module == null || !module.isActiveAndEnabled ||
                !TryProject(_pointer, out var point, requireHeld: true)) { Release(); return; }
            ApplyPosition(point);
        }

        public void OnPointerUp(PointerEventData data) { if (_pointer == data) Release(); }
        public void OnCancel(BaseEventData data) => Release();
        private void OnDisable() => Release();
        private void OnApplicationFocus(bool focused) { if (!focused) Release(); }
        private void OnApplicationPause(bool paused) { if (paused) Release(); }

        private void Release()
        {
            if (_pointer == null) return;
            _pointer = null;
            Value = Vector2.zero;
            _puck.anchoredPosition = _home;
        }
    }
}
