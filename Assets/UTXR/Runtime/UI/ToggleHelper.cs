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

        [ContextMenu("Set Is On True")]
        private void TurnOn() => SetIsOn(true);

        [ContextMenu("Set Is On False")]
        private void TurnOff() => SetIsOn(false);

        public void SetIsOn(bool isOn)
        {
            var toggle = _toggle != null ? _toggle : GetComponent<Toggle>();
#if UNITY_EDITOR
            bool recordEdit = !Application.isPlaying && toggle.isOn != isOn;
            if (recordEdit)
            {
                UnityEditor.Undo.RecordObject(toggle, "Set Toggle Is On");
                if (targetImage != null) UnityEditor.Undo.RecordObject(targetImage, "Set Toggle Is On");
            }
#endif
            toggle.isOn = isOn;
            UpdateImage(toggle.isOn);
#if UNITY_EDITOR
            if (recordEdit)
            {
                UnityEditor.PrefabUtility.RecordPrefabInstancePropertyModifications(toggle);
                if (targetImage != null) UnityEditor.PrefabUtility.RecordPrefabInstancePropertyModifications(targetImage);
            }
#endif
        }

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
