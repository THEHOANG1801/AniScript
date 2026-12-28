using System;
using UnityEditor;
using UnityEngine;

[CustomEditor(typeof(LipsyncGM))]
public class LipsyncGMInspector : Editor
{
    Action pendingAction;
    string statusMessage;

    public override void OnInspectorGUI()
    {
        if (targets.Length != 1)
        {
            DrawDefaultInspector();
            EditorGUILayout.HelpBox("Select one LipsyncGM component to load a preset.", MessageType.Info);
            return;
        }

        LipsyncGM component = (LipsyncGM)target;
        LipsyncGMPreset.DrawGUI(component, action => pendingAction = action, SetStatus);

        EditorGUILayout.Space(8f);
        DrawComponentProperties();

        EditorGUILayout.Space(8f);
        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Generate .lstime from Current Text", GUILayout.Height(26f)))
                SetStatus(LStime_Gen.GenerateFromCurrent(component));
            bool altHeld = Event.current.alt;
            if (GUILayout.Button(LipsyncTuneFileIO.LoadButtonContent(component, "Load .lstune"), GUILayout.Height(26f)))
            {
                if (altHeld && !string.IsNullOrEmpty(component.loadedTunePath))
                {
                    string message;
                    LipsyncTuneFileIO.CancelLoadedTune(component, out message);
                    SetStatus(message);
                    serializedObject.Update();
                }
                else
                {
                    string path = EditorUtility.OpenFilePanel("Load LipSync Tune", Application.dataPath, "lstune");
                    if (!string.IsNullOrEmpty(path))
                    {
                        string message;
                        LipsyncTuneFileIO.LoadInto(component, path, out message);
                        SetStatus(message);
                        serializedObject.Update();
                    }
                }
            }
        }

        if (!string.IsNullOrEmpty(statusMessage))
            EditorGUILayout.HelpBox(statusMessage, MessageType.None);

        Action actionToRun = pendingAction;
        pendingAction = null;
        if (actionToRun != null)
        {
            actionToRun();
            serializedObject.Update();
            Repaint();
        }
    }

    void DrawComponentProperties()
    {
        serializedObject.Update();
        SerializedProperty iterator = serializedObject.GetIterator();
        bool enterChildren = true;
        while (iterator.NextVisible(enterChildren))
        {
            enterChildren = false;
            if (iterator.propertyPath == "m_Script")
            {
                using (new EditorGUI.DisabledScope(true))
                    EditorGUILayout.PropertyField(iterator, true);
                continue;
            }

            switch (iterator.propertyPath)
            {
                case "silenceDb": DrawResettableFloat(iterator, "Silence Db", -38f, true, -60f, -15f, true); break;
                case "minSilence": DrawResettableFloat(iterator, "Min Silence", 0.14f, true, 0.05f, 0.6f, true); break;
                case "loudnessInfluence": DrawResettableFloat(iterator, "Loudness Influence", 0.5f, true, 0f, 1f, true); break;
                case "audioOffset": DrawResettableFloat(iterator, "Audio Offset", 0.03f, true, -0.1f, 0.2f, true); break;
                case "fastRate":
                    EditorGUILayout.LabelField("Smoothing / Fast Speech", EditorStyles.boldLabel);
                    DrawResettableFloat(iterator, "Fast Rate", 5.5f, false, 0f, 0f, false);
                    break;
                case "veryFastRate": DrawResettableFloat(iterator, "Very Fast Rate", 8.5f, false, 0f, 0f, false); break;
                case "minKeepRatio": DrawResettableFloat(iterator, "Min Keep Ratio", 0.5f, false, 0.3f, 1f, true); break;
                case "minKeyInterval": DrawResettableFloat(iterator, "Min Key Interval", 0.08f, false, 0.04f, 0.3f, true); break;
                case "fastAmplitude": DrawResettableFloat(iterator, "Fast Amplitude", 0.8f, false, 0.4f, 1f, true); break;
                default: EditorGUILayout.PropertyField(iterator, true); break;
            }
        }
        serializedObject.ApplyModifiedProperties();
    }

    void DrawResettableFloat(SerializedProperty property, string label, float defaultValue,
                             bool reanalyzeAudio, float minValue, float maxValue, bool useSlider)
    {
        Rect row = EditorGUILayout.GetControlRect();
        float valueWidth = Mathf.Min(58f, row.width * 0.2f);
        Rect valueRect = new Rect(row.xMax - valueWidth, row.y, valueWidth, row.height);
        Event current = Event.current;
        if (current.type == EventType.MouseDown && current.button == 0 && current.alt && valueRect.Contains(current.mousePosition))
        {
            current.Use();
            string propertyName = property.propertyPath;
            pendingAction = () => ResetNumericSetting(propertyName, label, defaultValue, reanalyzeAudio);
        }

        GUIContent content = new GUIContent(label, "Alt-click the value field to reset this setting to its default.");
        EditorGUI.BeginProperty(row, content, property);
        EditorGUI.BeginChangeCheck();
        float value = useSlider
            ? EditorGUI.Slider(row, content, property.floatValue, minValue, maxValue)
            : EditorGUI.FloatField(row, content, property.floatValue);
        if (EditorGUI.EndChangeCheck()) property.floatValue = value;
        EditorGUI.EndProperty();
    }

    void ResetNumericSetting(string propertyName, string label, float defaultValue, bool reanalyzeAudio)
    {
        LipsyncGM component = (LipsyncGM)target;
        if (component == null) return;
        Undo.RecordObject(component, "Reset " + label);
        SerializedObject resetObject = new SerializedObject(component);
        SerializedProperty property = resetObject.FindProperty(propertyName);
        if (property == null) return;
        property.floatValue = defaultValue;
        resetObject.ApplyModifiedProperties();
        if (reanalyzeAudio) component.ClearAudioCache();
        component.BuildTimeline();
        EditorUtility.SetDirty(component);
        SetStatus(label + " reset to its default value.");
    }

    void SetStatus(string message)
    {
        statusMessage = message;
        Repaint();
    }
}
