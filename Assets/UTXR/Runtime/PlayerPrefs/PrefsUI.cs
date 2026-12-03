using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace UTXR.Prefs
{
    /// <summary>Bind on enable and dispose the returned handle on disable.</summary>
    public static class PrefsUI
    {
        private static readonly Slider.SliderEvent SilentSliderEvent = new();

        public static IDisposable Bind<T>(TMP_Text text, PrefKey<T> key, Func<T, string> format = null)
            => text == null ? null : BindText(key, value => text.text = value, format);

        public static IDisposable Bind<T>(Text text, PrefKey<T> key, Func<T, string> format = null)
            => text == null ? null : BindText(key, value => text.text = value, format);

        /// <summary>Displays a numeric preference using TMP's allocation-free numeric formatter.</summary>
        public static IDisposable Bind(TMP_Text text, PrefKey<int> key, int initial, string format)
            => text == null ? null : Observe(key, initial, value => text.SetText(format, value));

        public static IDisposable Bind(TMP_Text text, PrefKey<float> key, float initial, string format)
            => text == null ? null : Observe(key, initial, value => text.SetText(format, value));

        private static IDisposable BindText<T>(PrefKey<T> key, Action<string> display, Func<T, string> format)
            => Observe(key, PlayerPrefsManager.Get(key), value => display(format != null ? format(value) : value?.ToString() ?? ""));

        private static IDisposable Observe<T>(PrefKey<T> key, T initial, Action<T> update)
        {
            update(initial);
            key.Changed += update;
            return new Binding(() => key.Changed -= update);
        }

        public static IDisposable Bind(Toggle toggle, PrefKey<bool> key, bool initial, Action<bool> apply)
        {
            if (toggle == null) return null;
            toggle.SetIsOnWithoutNotify(initial);
            return Listen(toggle.onValueChanged, value => Commit(key, value, apply));
        }

        public static IDisposable Bind(Slider slider, PrefKey<int> key, int initial, Action<int> apply)
            => Bind(slider, initial, value => Commit(key, value, apply), key.Range);

        public static IDisposable Bind(Slider slider, PrefKey<float> key, float initial, Action<float> apply)
            => Bind(slider, initial, value => Commit(key, value, apply), key.Range);

        public static IDisposable Bind(Slider slider, int initial, Action<int> apply, (float Min, float Max)? range = null)
            => Bind(slider, initial, Mathf.RoundToInt, apply, range);

        public static IDisposable Bind(Slider slider, float initial, Action<float> apply, (float Min, float Max)? range = null)
            => Bind(slider, initial, value => value, apply, range);

        /// <summary>Bind a continuous slider without persisting its value. Apply only when the converted value changes.</summary>
        public static IDisposable Bind<T>(Slider slider, float initial, Func<float, T> convert, Action<T> apply,
            (float Min, float Max)? range = null)
        {
            if (slider == null) return null;
            var changed = slider.onValueChanged;
            slider.onValueChanged = SilentSliderEvent;
            try
            {
                slider.wholeNumbers = false;
                if (range is { } limits)
                {
                    slider.maxValue = limits.Max;
                    slider.minValue = limits.Min;
                }
                slider.SetValueWithoutNotify(initial);
            }
            finally
            {
                slider.onValueChanged = changed;
            }

            T previous = convert(slider.value);
            return Listen(changed, position =>
            {
                T value = convert(position);
                if (EqualityComparer<T>.Default.Equals(previous, value)) return;
                previous = value;
                apply(value);
            });
        }

        public static IDisposable Bind(TMP_InputField input, PrefKey<string> key, string initial, Action<string> apply,
            Predicate<string> validate = null)
        {
            if (input == null) return null;
            return Bind(input, initial, selected =>
            {
                if (validate != null && !validate(selected))
                {
                    input.SetTextWithoutNotify(initial);
                    return;
                }

                input.SetTextWithoutNotify(selected);
                if (selected == initial) return;
                initial = selected;
                Commit(key, selected, apply);
            });
        }

        /// <summary>For forms that validate and commit the value as part of a larger operation.</summary>
        public static IDisposable Bind(TMP_InputField input, string initial, Action<string> commit)
        {
            if (input == null) return null;
            input.SetTextWithoutNotify(initial);
            return Listen(input.onEndEdit, value => commit(value.Trim()));
        }

        public static IDisposable Bind<T>(TMP_Dropdown dropdown, PrefKey<T> key, T initial, Action<T> apply)
            where T : struct, Enum
        {
            if (dropdown == null) return null;
            dropdown.ClearOptions();
            dropdown.AddOptions(EnumOptions<T>.Labels);
            dropdown.SetValueWithoutNotify(Array.IndexOf(EnumOptions<T>.Values, initial));
            dropdown.RefreshShownValue();
            return Listen(dropdown.onValueChanged, index => Commit(key, EnumOptions<T>.Values[index], apply));
        }

        private static void Commit<T>(PrefKey<T> key, T value, Action<T> apply)
        {
            PlayerPrefsManager.Set(key, value);
            apply(value);
        }

        private static IDisposable Listen<T>(UnityEvent<T> source, UnityAction<T> listener)
        {
            source.AddListener(listener);
            return new Binding(() => source.RemoveListener(listener));
        }

        private sealed class Binding : IDisposable
        {
            private Action _unbind;
            public Binding(Action unbind) => _unbind = unbind;

            public void Dispose()
            {
                _unbind?.Invoke();
                _unbind = null;
            }
        }

        private static class EnumOptions<T> where T : struct, Enum
        {
            internal static readonly T[] Values = (T[])Enum.GetValues(typeof(T));
            internal static readonly List<string> Labels = new(Enum.GetNames(typeof(T)));
        }
    }

    public sealed class PrefBindings
    {
        private readonly List<IDisposable> _bindings = new();

        public void Add(IDisposable binding)
        {
            if (binding != null) _bindings.Add(binding);
        }

        public void Clear()
        {
            foreach (IDisposable binding in _bindings) binding.Dispose();
            _bindings.Clear();
        }
    }
}
