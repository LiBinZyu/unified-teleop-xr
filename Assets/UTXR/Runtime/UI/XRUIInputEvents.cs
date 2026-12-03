using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace UTXR.UI
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(XRUIInputModule))]
    [AddComponentMenu("UI/XR UI Input Events")]
    public sealed class XRUIInputEvents : MonoBehaviour
    {
        [SerializeField] private bool _onlyInteractableSelectables = true;

        [Header("Pointer")]
        [SerializeField] private UnityEvent<GameObject, PointerEventData> _onPointerEnter = new();
        [SerializeField] private UnityEvent<GameObject, PointerEventData> _onPointerExit = new();
        [SerializeField] private UnityEvent<GameObject, PointerEventData> _onPointerDown = new();
        [SerializeField] private UnityEvent<GameObject, PointerEventData> _onPointerUp = new();
        [SerializeField] private UnityEvent<GameObject, PointerEventData> _onPointerClick = new();

        [Header("Navigation")]
        [SerializeField] private UnityEvent<GameObject, AxisEventData> _onMove = new();
        [SerializeField] private UnityEvent<GameObject, BaseEventData> _onSubmit = new();
        [SerializeField] private UnityEvent<GameObject, BaseEventData> _onCancel = new();

        [Header("Drag and Scroll")]
        [SerializeField] private UnityEvent<GameObject, PointerEventData> _onBeginDrag = new();
        [SerializeField] private UnityEvent<GameObject, PointerEventData> _onEndDrag = new();
        [SerializeField] private UnityEvent<GameObject, PointerEventData> _onScroll = new();

        private XRUIInputModule _inputModule;

        private void Awake()
        {
            _inputModule = GetComponent<XRUIInputModule>();
        }

        private void OnEnable()
        {
            _inputModule.pointerEnter += OnPointerEnter;
            _inputModule.pointerExit += OnPointerExit;
            _inputModule.pointerDown += OnPointerDown;
            _inputModule.pointerUp += OnPointerUp;
            _inputModule.pointerClick += OnPointerClick;
            _inputModule.move += OnMove;
            _inputModule.submit += OnSubmit;
            _inputModule.cancel += OnCancel;
            _inputModule.beginDrag += OnBeginDrag;
            _inputModule.endDrag += OnEndDrag;
            _inputModule.scroll += OnScroll;
        }

        private void OnDisable()
        {
            _inputModule.pointerEnter -= OnPointerEnter;
            _inputModule.pointerExit -= OnPointerExit;
            _inputModule.pointerDown -= OnPointerDown;
            _inputModule.pointerUp -= OnPointerUp;
            _inputModule.pointerClick -= OnPointerClick;
            _inputModule.move -= OnMove;
            _inputModule.submit -= OnSubmit;
            _inputModule.cancel -= OnCancel;
            _inputModule.beginDrag -= OnBeginDrag;
            _inputModule.endDrag -= OnEndDrag;
            _inputModule.scroll -= OnScroll;
        }

        private void OnPointerEnter(GameObject target, PointerEventData data) => Forward(_onPointerEnter, target, data);
        private void OnPointerExit(GameObject target, PointerEventData data) => Forward(_onPointerExit, target, data);

        private void OnPointerDown(GameObject target, PointerEventData data)
        {
            // XRI reports the raycast hit here, before it resolves the press handler.
            var controlTarget = _onlyInteractableSelectables
                ? ExecuteEvents.GetEventHandler<IPointerDownHandler>(target)
                : target;
            Forward(_onPointerDown, target, data, controlTarget);
        }

        private void OnPointerUp(GameObject target, PointerEventData data) => Forward(_onPointerUp, target, data);
        private void OnPointerClick(GameObject target, PointerEventData data) => Forward(_onPointerClick, target, data);
        private void OnMove(GameObject target, AxisEventData data) => Forward(_onMove, target, data);
        private void OnSubmit(GameObject target, BaseEventData data) => Forward(_onSubmit, target, data);
        private void OnCancel(GameObject target, BaseEventData data) => Forward(_onCancel, target, data);
        private void OnBeginDrag(GameObject target, PointerEventData data) => Forward(_onBeginDrag, target, data);
        private void OnEndDrag(GameObject target, PointerEventData data) => Forward(_onEndDrag, target, data);
        private void OnScroll(GameObject target, PointerEventData data) => Forward(_onScroll, target, data);

        private void Forward<T>(UnityEvent<GameObject, T> listener, GameObject target, T data)
        {
            Forward(listener, target, data, target);
        }

        private void Forward<T>(UnityEvent<GameObject, T> listener, GameObject target, T data, GameObject controlTarget)
        {
            if (_onlyInteractableSelectables &&
                (!controlTarget || !controlTarget.TryGetComponent(out Selectable control) ||
                 !control.IsActive() || !control.IsInteractable()))
                return;

            listener.Invoke(target, data);
        }
    }
}
