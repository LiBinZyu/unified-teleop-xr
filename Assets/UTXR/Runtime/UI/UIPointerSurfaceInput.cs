using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace UTXR.UI
{
    /// <summary>Reports a single pointer gesture in normalized coordinates on a UI surface.</summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(RectTransform))]
    public sealed class UIPointerSurfaceInput : MonoBehaviour, IPointerDownHandler, IPointerUpHandler,
        IInitializePotentialDragHandler, IDragHandler, IPointerExitHandler, IPointerClickHandler, ICancelHandler
    {
        private const float ClickTolerance = 6f;
        [Tooltip("Defaults to this object's RectTransform. Override it when handling a child surface.")]
        [SerializeField] private RectTransform surface;
        [SerializeField] private bool useUnityDragThreshold;
        [SerializeField] private UnityEvent<Vector2> pressed = new();
        [SerializeField] private UnityEvent<Vector2> dragged = new();
        [SerializeField] private UnityEvent<Vector2> released = new();
        [SerializeField] private UnityEvent<Vector2> clicked = new();
        [SerializeField] private UnityEvent canceled = new();

        private RectTransform _surface;
        private PointerEventData _pointer;
        private Vector2 _pressUv;
        private int _pointerId;
        private PointerEventData _clickCandidate;

        public UnityEvent<Vector2> Pressed => pressed;
        public UnityEvent<Vector2> Dragged => dragged;
        public UnityEvent<Vector2> Released => released;
        public UnityEvent<Vector2> Clicked => clicked;
        public UnityEvent Canceled => canceled;

        private void Awake() => _surface = surface != null ? surface : GetComponent<RectTransform>();

        public void SetSurface(RectTransform target)
        {
            if (_surface == target) return;
            CancelGesture();
            _surface = target;
        }

        public void OnInitializePotentialDrag(PointerEventData data) => data.useDragThreshold = useUnityDragThreshold;

        public void OnPointerDown(PointerEventData data)
        {
            if (_pointer != null || data.button != PointerEventData.InputButton.Left ||
                !TryGetPoint(data, out Vector2 uv)) return;
            _pointer = data;
            _pressUv = uv;
            _pointerId = data.pointerId;
            _clickCandidate = null;
            pressed.Invoke(uv);
        }

        public void OnDrag(PointerEventData data)
        {
            if (!OwnsPress(data)) return;
            if (TryGetPoint(data, out Vector2 uv)) dragged.Invoke(uv);
            else CancelGesture();
        }

        public void OnPointerUp(PointerEventData data)
        {
            if (!OwnsPress(data)) return;
            bool inside = TryGetPoint(data, out Vector2 uv);
            _pointer = null;
            _clickCandidate = inside && !data.dragging &&
                Vector2.Scale(uv - _pressUv, _surface.rect.size).sqrMagnitude <= ClickTolerance * ClickTolerance ? data : null;
            if (inside) released.Invoke(uv);
            else canceled.Invoke();
        }

        public void OnPointerClick(PointerEventData data)
        {
            if (_clickCandidate != data || data.pointerId != _pointerId) return;
            _clickCandidate = null;
            if (TryGetPoint(data, out Vector2 uv)) clicked.Invoke(uv);
        }

        public void OnPointerExit(PointerEventData data)
        {
            if (_pointer != null && data.pointerId == _pointerId && !TryGetPoint(data, out _)) CancelGesture();
        }

        public void OnCancel(BaseEventData data) => CancelGesture();

        public void CancelGesture()
        {
            _clickCandidate = null;
            if (_pointer == null) return;
            _pointer = null;
            canceled.Invoke();
        }

        private bool OwnsPress(PointerEventData data) =>
            _pointer != null && data.pointerId == _pointerId && data.button == PointerEventData.InputButton.Left;

        private bool TryGetPoint(PointerEventData data, out Vector2 uv)
        {
            uv = default;
            var hit = data.pointerCurrentRaycast;
            if (_surface == null || hit.gameObject == null || !hit.gameObject.transform.IsChildOf(_surface))
                return false;

            Vector2 local;
            if (hit.module is GraphicRaycaster graphicRaycaster)
            {
                if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    _surface, data.position, graphicRaycaster.eventCamera, out local)) return false;
            }
            else local = _surface.InverseTransformPoint(hit.worldPosition);

            Rect rect = _surface.rect;
            if (!rect.Contains(local)) return false;
            uv = Rect.PointToNormalized(rect, local);
            return true;
        }

        private void LateUpdate()
        {
            if (_pointer == null) return;
            var module = _pointer.currentInputModule;
            if (_pointer.pointerId != _pointerId || module == null || !module.isActiveAndEnabled ||
                !TryGetPoint(_pointer, out _)) CancelGesture();
        }

        private void OnDisable() => CancelGesture();
        private void OnApplicationFocus(bool focused) { if (!focused) CancelGesture(); }
        private void OnApplicationPause(bool paused) { if (paused) CancelGesture(); }
    }
}
