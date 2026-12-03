using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace UTXR.Prefs
{
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class PrefsCatalogAttribute : Attribute { }

    public abstract class PrefKey
    {
        public string Name { get; }
        public string Owner { get; }
        public string SourceFile { get; }
        public int SourceLine { get; }
        public abstract Type ValueType { get; }
        public abstract object Default { get; }
        public abstract object Current { get; }
        public bool IsStored => PlayerPrefs.HasKey(Name);
        public bool IsPending { get; internal set; }

        internal PrefKey(string name, string owner, string sourceFile, int sourceLine)
        {
            Name = name;
            Owner = owner;
            SourceFile = sourceFile;
            SourceLine = sourceLine;
        }

        internal abstract void WritePending();
    }

    public sealed class PrefKey<T> : PrefKey
    {
        public T DefaultValue { get; }
        public override Type ValueType => typeof(T);
        public override object Default => DefaultValue;
        public override object Current => Normalize(Read(DefaultValue));

        internal (float Min, float Max)? Range { get; }
        internal event Action<T> Changed;
        private readonly Func<T, T> _normalize;
        private T _pendingValue;

        internal PrefKey(string name, string owner, T defaultValue, string file, int line,
            Func<T, T> normalize = null, (float Min, float Max)? range = null) : base(name, owner, file, line)
        {
            DefaultValue = defaultValue;
            _normalize = normalize;
            Range = range;
            PrefStorage<T>.EnsureSupported();
        }

        internal T Read(T defaultValue) => IsPending ? _pendingValue : PrefStorage<T>.Read(Name, defaultValue);
        internal T Normalize(T value) => _normalize != null ? _normalize(value) : value;
        internal void Notify(T value) => Changed?.Invoke(value);

        internal bool Stage(T value)
        {
            if (IsPending && EqualityComparer<T>.Default.Equals(_pendingValue, value)) return false;
            _pendingValue = value;
            IsPending = true;
            return true;
        }

        internal override void WritePending()
        {
            PrefStorage<T>.Write(Name, _pendingValue);
            IsPending = false;
        }
    }

    // Select the codec once per type. Numeric UI changes use typed values throughout.
    internal static class PrefStorage<T>
    {
        internal static readonly Func<string, T, T> Read;
        internal static readonly Action<string, T> Write;

        static PrefStorage()
        {
            if (typeof(T) == typeof(int))
                (Read, Write) = Codec<int>(PlayerPrefs.GetInt, PlayerPrefs.SetInt);
            else if (typeof(T) == typeof(float))
                (Read, Write) = Codec<float>(PlayerPrefs.GetFloat, PlayerPrefs.SetFloat);
            else if (typeof(T) == typeof(string))
                (Read, Write) = Codec<string>(PlayerPrefs.GetString, PlayerPrefs.SetString);
            else if (typeof(T) == typeof(bool))
                (Read, Write) = Codec<bool>((key, value) => PlayerPrefs.GetInt(key, value ? 1 : 0) == 1,
                    (key, value) => PlayerPrefs.SetInt(key, value ? 1 : 0));
            else if (typeof(T).IsEnum && Enum.GetUnderlyingType(typeof(T)) == typeof(int))
            {
                var values = new Dictionary<int, T>();
                var numbers = new Dictionary<T, int>();
                foreach (T value in Enum.GetValues(typeof(T)))
                {
                    int number = Convert.ToInt32(value);
                    values[number] = value;
                    numbers[value] = number;
                }

                Read = (key, fallback) => values.TryGetValue(PlayerPrefs.GetInt(key, numbers[fallback]), out var value)
                    ? value : fallback;
                Write = (key, value) => PlayerPrefs.SetInt(key, numbers[value]);
            }
        }

        internal static void EnsureSupported()
        {
            if (Read == null) throw new NotSupportedException($"Unsupported PlayerPrefs type: {typeof(T)}");
        }

        private static (Func<string, T, T>, Action<string, T>) Codec<TValue>(
            Func<string, TValue, TValue> read, Action<string, TValue> write)
            => ((Func<string, T, T>)(object)read, (Action<string, T>)(object)write);
    }

    [DisallowMultipleComponent]
    public sealed class PlayerPrefsManager : MonoBehaviour
    {
        private const float SaveDelay = 0.5f;
        private static readonly Dictionary<string, PrefKey> Registry = new();
        private static readonly HashSet<PrefKey> Pending = new();
        private static PlayerPrefsManager _instance;
        private float _saveAt;
        private bool _dirty;

        public static IReadOnlyCollection<PrefKey> RegisteredKeys => Registry.Values;

        public static PrefKey<T> Define<T>(string name, string owner, T defaultValue,
            [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
            => Register(new PrefKey<T>(name, owner, defaultValue, file, line));

        /// <summary>Defines an integer preference with an inclusive range.</summary>
        public static PrefKey<int> Define(string name, string owner, int defaultValue, int min, int max,
            [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
            => Register(new PrefKey<int>(name, owner, defaultValue, file, line,
                value => Mathf.Clamp(value, min, max), (min, max)));

        /// <summary>Defines a float preference with an inclusive range.</summary>
        public static PrefKey<float> Define(string name, string owner, float defaultValue, float min, float max,
            [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
            => Register(new PrefKey<float>(name, owner, defaultValue, file, line,
                value => Mathf.Clamp(float.IsNaN(value) ? defaultValue : value, min, max), (min, max)));

        private static PrefKey<T> Register<T>(PrefKey<T> key)
        {
            Registry.Add(key.Name, key);
            return key;
        }

        public static T Get<T>(PrefKey<T> key) => Get(key, key.DefaultValue);
        public static T Get<T>(PrefKey<T> key, T defaultValue) => key.Normalize(key.Read(defaultValue));

        public static bool Has(PrefKey key) => key.IsPending || key.IsStored;

        public static void Set<T>(PrefKey<T> key, T value)
        {
            value = key.Normalize(value);
            bool alreadyPending = key.IsPending;
            if (!key.Stage(value)) return;
            if (!alreadyPending) Pending.Add(key);
            ScheduleSave();
            key.Notify(value);
        }

        private static void ScheduleSave()
        {
            if (!Application.isPlaying)
            {
                Flush();
                return;
            }

            if (_instance == null)
                new GameObject("[PlayerPrefsManager]").AddComponent<PlayerPrefsManager>();

            _instance._saveAt = Time.realtimeSinceStartup + SaveDelay;
            if (_instance._dirty) return;
            _instance._dirty = true;
            _instance.enabled = true;
        }

        private static void Flush()
        {
            foreach (PrefKey key in Pending) key.WritePending();
            Pending.Clear();
            PlayerPrefs.Save();
        }

        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(this);
                return;
            }

            _instance = this;
            DontDestroyOnLoad(gameObject);
            enabled = false;
        }

        private void Update()
        {
            if (Time.realtimeSinceStartup >= _saveAt) SaveNow();
        }

        private void SaveNow()
        {
            if (!_dirty) return;
            Flush();
            _dirty = false;
            enabled = false;
        }

        private void OnApplicationPause(bool paused) { if (paused) SaveNow(); }
        private void OnApplicationQuit() => SaveNow();
        private void OnDisable() => SaveNow();
        private void OnDestroy() { if (_instance == this) _instance = null; }
    }
}
