using UnityEditor;
using UnityEngine.UI;
using UTXR.UI;

[CustomEditor(typeof(ToggleHelper))]
internal sealed class ToggleHelperEditor : Editor
{
    public override void OnInspectorGUI()
    {
        var helper = (ToggleHelper)target;
        var toggle = helper.GetComponent<Toggle>();
        if (toggle != null)
        {
            using var check = new EditorGUI.ChangeCheckScope();
            bool isOn = EditorGUILayout.Toggle("Is On", toggle.isOn);
            if (check.changed)
                helper.SetIsOn(isOn);
        }
        DrawDefaultInspector();
    }
}
