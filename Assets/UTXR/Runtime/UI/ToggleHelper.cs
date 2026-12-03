using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace UTXR.UI
{
    [RequireComponent(typeof(Toggle))]
    public sealed class ToggleHelper : MonoBehaviour
    {
        public UnityEvent onTurnedOn = new();
        public UnityEvent onTurnedOff = new();

        public Image targetImage;
        public Sprite onSprite;
        public Sprite offSprite;

        private Toggle _toggle;
        private UnityAction<bool> _listener;

        private void OnEnable()
        {
            if (_toggle == null)
            {
                _toggle = GetComponent<Toggle>();
                _listener = HandleValueChanged;
            }
            _toggle.onValueChanged.AddListener(_listener);
            UpdateImage(_toggle.isOn);
        }

        private void OnDisable() => _toggle.onValueChanged.RemoveListener(_listener);

        public static void SetIsOnWithoutNotify(Toggle toggle, bool isOn)
        {
            toggle.SetIsOnWithoutNotify(isOn);
            if (toggle.TryGetComponent<ToggleHelper>(out var helper))
                helper.UpdateImage(toggle.isOn);
        }

        private void HandleValueChanged(bool isOn)
        {
            UpdateImage(_toggle.isOn);
            (isOn ? onTurnedOn : onTurnedOff).Invoke();
        }

        private void UpdateImage(bool isOn)
        {
            if (targetImage != null)
                targetImage.sprite = isOn ? onSprite : offSprite;
        }
    }
}
