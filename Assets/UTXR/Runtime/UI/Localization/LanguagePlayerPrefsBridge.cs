using System;
using TMPro;
using UnityEngine;
using UTXR.Prefs;

namespace UTXR.UI.Localization
{
    public class LanguagePlayerPrefsBridge : MonoBehaviour
    {
        [SerializeField] private TMP_Dropdown languageDropdown;
        private IDisposable _binding;

        private void Awake()
        {
            if (languageDropdown == null) languageDropdown = GetComponent<TMP_Dropdown>();
        }

        private void OnEnable()
        {
            var key = UILanguageManager.LanguagePref;
            _binding = PrefsUI.Bind(languageDropdown, key, PlayerPrefsManager.Get(key),
                language => UILanguageManager.Instance?.SetLanguage(language));
        }

        private void OnDisable()
        {
            _binding?.Dispose();
            _binding = null;
        }
    }
}
