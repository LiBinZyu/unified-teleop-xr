using System;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEditor;
using UnityEngine;
using UTXR.Prefs;

public sealed class PrefsRegistryView : ScriptableObject { }

[CustomEditor(typeof(PrefsRegistryView))]
internal sealed class PrefsRegistryInspector : Editor
{
    private Row[] _rows;
    private string _search = "";

    private sealed class Row
    {
        internal string Name, Owner, Type, Default, Current, Status, Path;
        internal int Line;
    }

    private void OnEnable() => Refresh();

    private void Refresh()
    {
        foreach (Type type in TypeCache.GetTypesWithAttribute<PrefsCatalogAttribute>())
            RuntimeHelpers.RunClassConstructor(type.TypeHandle);

        _rows = PlayerPrefsManager.RegisteredKeys.OrderBy(key => key.Owner).ThenBy(key => key.Name)
            .Select(key => new Row
            {
                Name = key.Name,
                Owner = key.Owner,
                Type = key.ValueType.Name,
                Default = Format(key.Default),
                Current = Format(key.Current),
                Status = key.IsPending ? "Pending save" : key.IsStored ? "Stored" : "Default",
                Path = FileUtil.GetProjectRelativePath(key.SourceFile),
                Line = key.SourceLine
            }).ToArray();
    }

    public override void OnInspectorGUI()
    {
        using (new EditorGUILayout.HorizontalScope())
        {
            _search = EditorGUILayout.TextField("Search", _search);
            if (GUILayout.Button("Refresh", GUILayout.Width(70))) Refresh();
        }

        EditorGUILayout.LabelField($"{_rows.Length} registered keys");
        EditorGUILayout.HelpBox("Some components supply scene defaults when no value is stored.", MessageType.None);

        foreach (Row row in _rows)
        {
            if (row.Name.IndexOf(_search, StringComparison.OrdinalIgnoreCase) < 0 &&
                row.Owner.IndexOf(_search, StringComparison.OrdinalIgnoreCase) < 0) continue;

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField(row.Name, row.Owner, EditorStyles.boldLabel);
                EditorGUILayout.LabelField("Type", row.Type);
                EditorGUILayout.LabelField("Default", row.Default);
                EditorGUILayout.LabelField("Current", row.Current);
                EditorGUILayout.LabelField("Storage", row.Status);
                if (GUILayout.Button($"{row.Path}:{row.Line}", EditorStyles.linkLabel))
                    AssetDatabase.OpenAsset(AssetDatabase.LoadAssetAtPath<MonoScript>(row.Path), row.Line);
            }
        }
    }

    private static string Format(object value) => value is string text ? "\"" + text + "\"" : value?.ToString() ?? "";
}
