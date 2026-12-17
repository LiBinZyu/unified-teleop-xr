using UnityEngine;
using UnityEngine.XR.Content.Interaction;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace UTXR.Devices
{
    [DisallowMultipleComponent]
    public sealed class HandGamepad : MonoBehaviour
    {
        [SerializeField] private XRJoystick moveStick;
        [SerializeField] private XRJoystick yawStick;
        [SerializeField] private XRBaseInteractable buttonX;
        [SerializeField] private XRBaseInteractable buttonY;
        [SerializeField] private XRBaseInteractable buttonA;
        [SerializeField] private XRBaseInteractable buttonB;

        private XRBaseInteractable[] _controls;
        private bool _handMode = true;
        private bool _panelAllowsInput = true;
        private bool InteractionEnabled => _handMode && _panelAllowsInput;
        private bool IsAvailable => isActiveAndEnabled && InteractionEnabled;

        public bool HasHeldStick => IsAvailable && (IsHeld(moveStick) || IsHeld(yawStick));

        public readonly struct State
        {
            public Vector2 Move { get; }
            public Vector2 Yaw { get; }
            public bool X { get; }
            public bool Y { get; }
            public bool A { get; }
            public bool B { get; }

            public State(Vector2 move, Vector2 yaw, bool x, bool y, bool a, bool b)
            {
                Move = move;
                Yaw = yaw;
                X = x;
                Y = y;
                A = a;
                B = b;
            }
        }

        private void Awake() => _controls = new XRBaseInteractable[]
        {
            moveStick, yawStick, buttonX, buttonY, buttonA, buttonB
        };

        private void Start() => ApplyInteractionState();

        public State Read() => IsAvailable
            ? new State(ReadStick(moveStick), ReadStick(yawStick),
                IsHeld(buttonX), IsHeld(buttonY), IsHeld(buttonA), IsHeld(buttonB))
            : default;

        public void SetInteractionEnabled(bool interactable)
        {
            _panelAllowsInput = interactable;
            ApplyInteractionState();
        }

        public void SetHandMode(bool handMode)
        {
            _handMode = handMode;
            ApplyInteractionState();
        }

        private void ApplyInteractionState()
        {
            if (_controls == null) return;
            bool interactable = InteractionEnabled;
            if (!interactable) CancelSelections();
            foreach (var control in _controls)
            {
                if (control == null) continue;
                control.enabled = interactable;
                foreach (var collider in control.colliders)
                    if (collider != null) collider.enabled = interactable;
            }
        }

        private static Vector2 ReadStick(XRJoystick stick) => IsHeld(stick) ? stick.value : Vector2.zero;

        private static bool IsHeld(XRBaseInteractable control) =>
            control != null && control.isActiveAndEnabled && control.isSelected;

        private void OnDisable() => CancelSelections();

        private void OnApplicationFocus(bool focused)
        {
            if (!focused) CancelSelections();
        }

        private void OnApplicationPause(bool paused)
        {
            if (paused) CancelSelections();
        }

        private void CancelSelections()
        {
            if (_controls == null) return;
            foreach (var control in _controls)
                if (IsHeld(control) && control.interactionManager != null)
                    control.interactionManager.CancelInteractableSelection((IXRSelectInteractable)control);
        }
    }
}
