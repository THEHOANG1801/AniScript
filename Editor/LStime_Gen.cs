using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public class LStime_Gen : EditorWindow
{
    enum InputMode { TextAndAudio, VoiceOnly }

    static readonly string[] InputModeLabels = { "Text + Audio", "Voice Only (Rhubarb)" };
    static readonly string[] RecognizerLabels = { "Any language (phonetic)", "English" };
    const string InputModePrefKey = "LStime_Gen.InputMode";
    const string RecognizerPrefKey = "LStime_Gen.Recognizer";

    InputMode inputMode;
    RhubarbLipSync.Recognizer recognizer;
    string rhubarbPath;
    DefaultAsset audioFolder;
    bool includeSubfolders = true;
    LipsyncGM target;
    AudioClip sourceAudio;
    TextAsset sourceTextFile;
    string manualText = "";
    bool assignTimelineToTarget = true;
    bool assignAudioForPlayback = true;
    Vector2 textScroll;
    Vector2 windowScroll;
    string statusMessage = "";

    LipsyncGM previewTarget; // Set while a preview is playing.
    AudioClip previewAudio;
    float previewTime;
    float previewLength;
    double previewLastUpdate;
    Transform[] previewBones;
    Vector3[] previewPositions;
    Quaternion[] previewRotations;
    Vector3[] previewScales;
    TextAsset previousTimeFile;
    AudioClip previousAudioClip;
    AudioClip previousSourceClip;

    // The rig fields this window can change, so closing it can put them back. Serialized to survive script reloads.
    [Serializable]
    class RigField
    {
        public string name;
        public bool wasOverride;
        public UnityEngine.Object original, current;
        public string originalText, currentText;
    }
    static readonly string[] RigFieldNames = { "timeFile", "audioClip", "audioSource", "text" };
    [SerializeField] LipsyncGM trackedRig;
    [SerializeField] List<RigField> trackedFields = new List<RigField>();

    [MenuItem("Tools/Animator/Lipsync GM/LStime Generator", false, 30)]
    static void OpenWindow()
    {
        LipsyncGM selected = Selection.activeGameObject != null
            ? Selection.activeGameObject.GetComponent<LipsyncGM>() : null;
        OpenFor(selected);
    }

    void OnEnable()
    {
        inputMode = (InputMode)EditorPrefs.GetInt(InputModePrefKey, 0);
        recognizer = (RhubarbLipSync.Recognizer)EditorPrefs.GetInt(RecognizerPrefKey, 0);
        rhubarbPath = RhubarbLipSync.FindExecutable();
        EditorApplication.update += UpdatePreview;
        EditorApplication.playModeStateChanged += OnPlayModeChanged;
        EditorSceneManager.sceneSaving += OnSceneSaving;
    }

    void OnDisable()
    {
        StopPreview();
        EditorApplication.update -= UpdatePreview;
        EditorApplication.playModeStateChanged -= OnPlayModeChanged;
        EditorSceneManager.sceneSaving -= OnSceneSaving;
    }

    // OnDisable also runs on script reloads; this only runs when the window is closed.
    void OnDestroy() { RestoreRig(); }

    void OnPlayModeChanged(PlayModeStateChange state)
    {
        if (state == PlayModeStateChange.ExitingEditMode || state == PlayModeStateChange.ExitingPlayMode) StopPreview();
    }

    /// <summary>Runs an action that may change the rig, and remembers the values from before it.</summary>
    void ChangeRig(Action action)
    {
        // Unity already reverts Play Mode changes.
        if (target == null || Application.isPlaying)
        {
            action();
            return;
        }
        if (trackedRig != target)
        {
            RestoreRig();
            trackedRig = target;
            foreach (string field in RigFieldNames) trackedFields.Add(new RigField { name = field });
            ReadRigFields(true, true);
        }
        else ReadRigFields(true, false);
        try { action(); }
        finally { if (trackedRig != null) ReadRigFields(false, false); }
    }

    // Before an action, a value this window did not set was edited by the user and becomes the original.
    void ReadRigFields(bool beforeAction, bool first)
    {
        var serialized = new SerializedObject(trackedRig);
        foreach (RigField field in trackedFields)
        {
            SerializedProperty property = serialized.FindProperty(field.name);
            bool isText = property.propertyType == SerializedPropertyType.String;
            UnityEngine.Object value = isText ? null : property.objectReferenceValue;
            string text = isText ? property.stringValue : "";
            if (beforeAction && (first || value != field.current || text != field.currentText))
            {
                field.original = value;
                field.originalText = text;
                field.wasOverride = property.prefabOverride;
            }
            field.current = value;
            field.currentText = text;
        }
    }

    void RestoreRig()
    {
        if (trackedRig != null)
        {
            var serialized = new SerializedObject(trackedRig);
            foreach (RigField field in trackedFields)
            {
                SerializedProperty property = serialized.FindProperty(field.name);
                bool isText = property.propertyType == SerializedPropertyType.String;
                bool changedByUser = isText ? property.stringValue != field.currentText : property.objectReferenceValue != field.current;
                bool changedHere = field.current != field.original || field.currentText != field.originalText;
                if (changedByUser || !changedHere) continue;
                if (isText) property.stringValue = field.originalText;
                else property.objectReferenceValue = field.original;
                serialized.ApplyModifiedProperties();
                if (!field.wasOverride && property.prefabOverride)
                {
                    PrefabUtility.RevertPropertyOverride(property, InteractionMode.AutomatedAction);
                    serialized.Update();
                }
            }
        }
        trackedRig = null;
        trackedFields.Clear();
    }

    // Never save the scene with the mouth in the middle of a preview.
    void OnSceneSaving(UnityEngine.SceneManagement.Scene scene, string path) { StopPreview(); }

    public static void OpenFor(LipsyncGM component)
    {
        var window = GetWindow<LStime_Gen>("LStime Generator");
        window.minSize = new Vector2(440f, 420f);
        window.StopPreview();
        window.target = component;
        window.sourceTextFile = null;
        window.manualText = component != null ? component.text ?? "" : "";
        window.sourceAudio = component != null ? component.GetAudioClip() : null;

        if (component != null && EditorUtility.IsPersistent(component))
        {
            string prefabPath = AssetDatabase.GetAssetPath(component.gameObject);
            if (!string.IsNullOrEmpty(prefabPath) && prefabPath.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
            {
                window.target = null;
                PrefabStageUtility.OpenPrefab(prefabPath);
                EditorApplication.delayCall += () =>
                {
                    if (window == null) return;
                    PrefabStage stage = PrefabStageUtility.GetCurrentPrefabStage();
                    if (stage != null && stage.assetPath == prefabPath && stage.prefabContentsRoot != null)
                        window.target = stage.prefabContentsRoot.GetComponentInChildren<LipsyncGM>(true);
                    window.Repaint();
                };
            }
            else
            {
                window.target = null;
                window.statusMessage = "This rig is a model asset. Create an editable prefab to assign the generated timeline.";
            }
        }
        window.Show();
        window.Focus();
    }

    public static string GenerateFromCurrent(LipsyncGM component)
    {
        if (component == null) return "Select a LipsyncGM component first.";
        if (string.IsNullOrWhiteSpace(component.text)) return "LipsyncGM Text is empty.";

        AudioClip inputAudio = component.GetAudioClip();
        if (inputAudio != null && inputAudio.loadType == AudioClipLoadType.Streaming)
            return "The current Audio Clip uses Streaming load type. Change it to Decompress On Load or Compressed In Memory, then generate again.";

        LipsyncTimeFileData data;
        string buildInfo;
        try
        {
            data = BuildTimeFileData(component, component.text, inputAudio, out buildInfo);
            if (inputAudio == null)
                buildInfo += "\nNo AudioClip is assigned.";
        }
        catch (Exception e)
        {
            component.BuildTimeline();
            Debug.LogException(e);
            return "Could not analyze the current LipsyncGM Text: " + e.Message;
        }

        if (data == null || data.poses == null || data.poses.Count == 0)
        {
            component.BuildTimeline();
            return "No pose keys were generated. Check the current Text and baked pose slots.";
        }

        string assetPath = GetOutputPath(component, inputAudio);

        try
        {
            TextAsset imported = SaveTimeline(data, assetPath);
            if (imported == null)
            {
                component.BuildTimeline();
                return "The file was written, but Unity did not import it as a TextAsset. Check the .lstime importer.";
            }

            Undo.RecordObject(component, "Generate and Assign LipSync Timeline");
            component.timeFile = imported;
            MarkTargetDirty(component);
            if (!EditorUtility.IsPersistent(component) && component.gameObject.scene.IsValid())
                EditorSceneManager.MarkSceneDirty(component.gameObject.scene);
            component.BuildTimeline();
            return "Generated and loaded " + assetPath + "\n" + buildInfo;
        }
        catch (Exception e)
        {
            component.BuildTimeline();
            Debug.LogException(e);
            return "Could not save the .lstime file: " + e.Message;
        }
    }

    void OnGUI()
    {
        using (var scrollView = new EditorGUILayout.ScrollViewScope(windowScroll))
        {
            windowScroll = scrollView.scrollPosition;
            DrawContents();
        }
    }

    void DrawContents()
    {
        EditorGUILayout.HelpBox(
            "Generate a standalone .lstime from text and audio, or from the voice alone. A LipsyncGM rig is optional; assign one only if you also want to load the generated timeline onto it.",
            MessageType.Info);

        target = (LipsyncGM)EditorGUILayout.ObjectField("LipsyncGM Rig (optional)", target, typeof(LipsyncGM), true);
        if (!ReferenceEquals(trackedRig, null) && trackedRig != target)
        {
            StopPreview();
            RestoreRig();
        }
        sourceAudio = (AudioClip)EditorGUILayout.ObjectField("Source Audio", sourceAudio, typeof(AudioClip), false);

        EditorGUI.BeginChangeCheck();
        inputMode = (InputMode)EditorGUILayout.Popup("Input", (int)inputMode, InputModeLabels);
        if (EditorGUI.EndChangeCheck()) EditorPrefs.SetInt(InputModePrefKey, (int)inputMode);

        if (inputMode == InputMode.VoiceOnly) DrawRhubarbOptions();
        else DrawTextOptions();

        using (new EditorGUI.DisabledScope(target == null))
        {
            assignTimelineToTarget = EditorGUILayout.ToggleLeft("Assign generated .lstime to LipsyncGM", assignTimelineToTarget);
            using (new EditorGUI.DisabledScope(!assignTimelineToTarget || target == null))
                assignAudioForPlayback = EditorGUILayout.ToggleLeft("Also set source audio for playback", assignAudioForPlayback);
        }
        if (target != null)
            EditorGUILayout.HelpBox("Closing this window puts the rig's Time File, audio, and text back as they were. The .lstime files are kept.", MessageType.None);
        else
            EditorGUILayout.HelpBox("No rig selected: the timeline will be saved as a standalone asset. To play it later, assign it to a LipsyncGM with baked pose data.", MessageType.None);

        string inputText = sourceTextFile != null ? sourceTextFile.text : manualText;
        bool inputReady = inputMode == InputMode.VoiceOnly
            ? !string.IsNullOrEmpty(rhubarbPath) : !string.IsNullOrWhiteSpace(inputText);
        bool audioCanBeAnalyzed = sourceAudio != null && sourceAudio.loadType != AudioClipLoadType.Streaming;
        if (sourceAudio != null && !audioCanBeAnalyzed)
        {
            EditorGUILayout.HelpBox(
                "This clip uses Streaming load type, which LipsyncGM cannot analyze with GetData. Change it to Decompress On Load or Compressed In Memory before generating.",
                MessageType.Warning);
        }

        EditorGUILayout.Space(6f);
        using (new EditorGUI.DisabledScope(!audioCanBeAnalyzed || !inputReady))
        {
            if (GUILayout.Button("Generate .lstime", GUILayout.Height(30f)))
                RunAfterGUI(() => Generate(inputText));
        }

        DrawPreviewControls();

        if (inputMode == InputMode.VoiceOnly) DrawFolderOptions();

        if (!string.IsNullOrEmpty(statusMessage))
        {
            EditorGUILayout.Space(6f);
            EditorGUILayout.HelpBox(statusMessage, statusMessage.StartsWith("Generated", StringComparison.Ordinal)
                ? MessageType.Info : MessageType.Warning);
        }
    }

    void DrawPreviewControls()
    {
        if (previewTarget != null)
        {
            if (previewTarget != target || (sourceAudio != null && sourceAudio != previewAudio)) StopPreview();
            else if (GUILayout.Button("■ Stop   " + Mathf.Max(0f, previewTime).ToString("0.0") + " / " + previewLength.ToString("0.0") + " s", GUILayout.Height(30f)))
                StopPreview();
            return;
        }
        if (target == null) return;

        AudioClip clip;
        TextAsset timeline;
        string problem = FindPreviewInputs(out clip, out timeline);
        using (new EditorGUI.DisabledScope(problem != null))
        {
            if (GUILayout.Button(new GUIContent("▶ Play on Rig", "Plays the audio and its .lstime on the rig in the Scene view."), GUILayout.Height(30f)))
                ChangeRig(() => StartPreview(clip, timeline));
        }
        if (problem != null) EditorGUILayout.HelpBox(problem, MessageType.None);
    }

    /// <summary>Finds what Play would use. Returns the reason when it cannot play, or null.</summary>
    string FindPreviewInputs(out AudioClip clip, out TextAsset timeline)
    {
        clip = sourceAudio != null ? sourceAudio : target.GetAudioClip();
        timeline = sourceAudio != null
            ? AssetDatabase.LoadAssetAtPath<TextAsset>(GetOutputPath(target, sourceAudio))
            : target.timeFile;

        if (EditorUtility.IsPersistent(target)) return "To play, use a rig that is in the scene, not a prefab asset.";
        if (!target.HasBakedData) return "To play, bake this rig's poses in the Lipsync GM window first.";
        if (Application.isPlaying && !target.isActiveAndEnabled) return "To play, enable the rig and its LipsyncGM component.";
        if (timeline == null)
            return sourceAudio != null
                ? "To play, generate the .lstime for this audio first."
                : "To play, choose a Source Audio that has a .lstime.";
        return null;
    }

    void StartPreview(AudioClip clip, TextAsset timeline)
    {
        StopPreview();
        previousTimeFile = target.timeFile;
        previousAudioClip = target.audioClip;
        previousSourceClip = target.audioSource != null ? target.audioSource.clip : null;
        string previousText = target.text;
        previewBones = (Transform[])target.bones.Clone();
        previewPositions = new Vector3[previewBones.Length];
        previewRotations = new Quaternion[previewBones.Length];
        previewScales = new Vector3[previewBones.Length];
        for (int i = 0; i < previewBones.Length; i++)
        {
            if (previewBones[i] == null) continue;
            previewPositions[i] = previewBones[i].localPosition;
            previewRotations[i] = previewBones[i].localRotation;
            previewScales[i] = previewBones[i].localScale;
        }

        previewTarget = target;
        previewAudio = clip;
        target.timeFile = timeline;
        if (Application.isPlaying)
        {
            // The component must drive the bones itself here, or the Animator would overwrite them.
            target.audioClip = clip;
            if (target.audioSource != null) target.audioSource.clip = clip;
            target.Speak();
        }
        else
        {
            target.BuildTimeline();
            target.timeFile = previousTimeFile;
        }
        target.text = previousText; // Building from a file replaces the component's text.

        if (target.Duration <= 0f)
        {
            string details = target.DebugInfo;
            StopPreview();
            statusMessage = "Could not play the .lstime: " + details;
            return;
        }

        previewLength = target.Duration;
        previewTime = clip != null ? target.audioOffset : 0f;
        previewLastUpdate = EditorApplication.timeSinceStartup;
        if (clip != null && (!Application.isPlaying || target.audioSource == null)) EditorAudioPreview.Play(clip);
    }

    void UpdatePreview()
    {
        if (ReferenceEquals(previewTarget, null)) return;
        if (previewTarget == null) // The rig was deleted.
        {
            StopPreview();
            return;
        }

        double now = EditorApplication.timeSinceStartup;
        previewTime += (float)(now - previewLastUpdate);
        previewLastUpdate = now;
        if (Application.isPlaying ? !previewTarget.IsPlaying : previewTime >= previewLength)
        {
            StopPreview();
            return;
        }
        if (!Application.isPlaying)
        {
            previewTarget.Evaluate(previewTime);
            SceneView.RepaintAll();
        }
        Repaint();
    }

    void StopPreview()
    {
        if (ReferenceEquals(previewTarget, null)) return;
        LipsyncGM rig = previewTarget;
        previewTarget = null;
        EditorAudioPreview.Stop();
        if (rig != null)
        {
            if (Application.isPlaying)
            {
                rig.Stop();
                rig.timeFile = previousTimeFile;
                rig.audioClip = previousAudioClip;
                if (rig.audioSource != null) rig.audioSource.clip = previousSourceClip;
            }
            for (int i = 0; i < previewBones.Length; i++)
            {
                if (previewBones[i] == null) continue;
                previewBones[i].localPosition = previewPositions[i];
                previewBones[i].localRotation = previewRotations[i];
                previewBones[i].localScale = previewScales[i];
            }
        }
        previewAudio = null;
        SceneView.RepaintAll();
        Repaint();
    }

    void DrawTextOptions()
    {
        sourceTextFile = (TextAsset)EditorGUILayout.ObjectField("Text File (optional)", sourceTextFile, typeof(TextAsset), false);

        if (sourceTextFile == null)
        {
            EditorGUILayout.LabelField("Text", EditorStyles.boldLabel);
            textScroll = EditorGUILayout.BeginScrollView(textScroll, GUILayout.MinHeight(130f));
            manualText = EditorGUILayout.TextArea(manualText, GUILayout.ExpandHeight(true));
            EditorGUILayout.EndScrollView();
        }
        else
        {
            EditorGUILayout.HelpBox(
                "Using text from " + sourceTextFile.name + " (" + sourceTextFile.text.Length + " characters). Clear the Text File field to enter text manually.",
                MessageType.None);
        }
    }

    void DrawRhubarbOptions()
    {
        EditorGUI.BeginChangeCheck();
        recognizer = (RhubarbLipSync.Recognizer)EditorGUILayout.Popup("Voice Language", (int)recognizer, RecognizerLabels);
        if (EditorGUI.EndChangeCheck()) EditorPrefs.SetInt(RecognizerPrefKey, (int)recognizer);

        using (new EditorGUILayout.HorizontalScope())
        {
            EditorGUILayout.LabelField(new GUIContent("Rhubarb"),
                new GUIContent(string.IsNullOrEmpty(rhubarbPath) ? "Not found" : rhubarbPath, rhubarbPath));
            if (GUILayout.Button("Browse...", GUILayout.Width(75f)))
            {
                string folder = string.IsNullOrEmpty(rhubarbPath) ? "" : Path.GetDirectoryName(rhubarbPath);
                string extension = Application.platform == RuntimePlatform.WindowsEditor ? "exe" : "";
                string picked = EditorUtility.OpenFilePanel("Select the Rhubarb executable", folder, extension);
                if (!string.IsNullOrEmpty(picked))
                {
                    RhubarbLipSync.SetExecutable(picked);
                    rhubarbPath = picked;
                }
                GUIUtility.ExitGUI();
            }
        }
        if (string.IsNullOrEmpty(rhubarbPath))
            EditorGUILayout.HelpBox(
                "Rhubarb was not found in this project. Browse to rhubarb.exe and keep its 'res' folder beside it.",
                MessageType.Warning);
        else
            EditorGUILayout.HelpBox("Mouth shapes are detected directly from the voice. No text is needed.", MessageType.None);
    }

    void DrawFolderOptions()
    {
        EditorGUILayout.Space(8f);
        EditorGUILayout.LabelField("Whole Folder", EditorStyles.boldLabel);
        using (new EditorGUILayout.HorizontalScope())
        {
            audioFolder = (DefaultAsset)EditorGUILayout.ObjectField("Audio Folder", audioFolder, typeof(DefaultAsset), false);
            if (GUILayout.Button("Browse...", GUILayout.Width(75f)))
            {
                string current = audioFolder != null ? AssetDatabase.GetAssetPath(audioFolder) : "Assets";
                string picked = EditorUtility.OpenFolderPanel("Select the audio folder", Path.GetFullPath(current), "");
                if (!string.IsNullOrEmpty(picked)) SelectAudioFolder(picked);
                GUIUtility.ExitGUI();
            }
        }
        includeSubfolders = EditorGUILayout.Toggle("Include Subfolders", includeSubfolders);

        string folder = audioFolder != null ? AssetDatabase.GetAssetPath(audioFolder) : "";
        bool validFolder = AssetDatabase.IsValidFolder(folder) &&
                           (folder == "Assets" || folder.StartsWith("Assets/", StringComparison.Ordinal));
        if (audioFolder != null && !validFolder)
            EditorGUILayout.HelpBox("Choose a folder inside Assets.", MessageType.Warning);

        using (new EditorGUI.DisabledScope(!validFolder || string.IsNullOrEmpty(rhubarbPath)))
        {
            if (GUILayout.Button("Generate .lstime for Folder", GUILayout.Height(30f)))
                RunAfterGUI(() => GenerateFolder(folder));
        }
        EditorGUILayout.HelpBox(
            "Each .lstime is saved next to its audio and replaces any earlier one. The rig above only supplies settings; nothing is assigned to it.",
            MessageType.None);
    }

    void SelectAudioFolder(string fullPath)
    {
        string assets = Path.GetFullPath(Application.dataPath).Replace('\\', '/').TrimEnd('/');
        string picked = Path.GetFullPath(fullPath).Replace('\\', '/').TrimEnd('/');
        bool inAssets = (picked + "/").StartsWith(assets + "/", StringComparison.OrdinalIgnoreCase);
        DefaultAsset folder = inAssets
            ? AssetDatabase.LoadAssetAtPath<DefaultAsset>("Assets" + picked.Substring(assets.Length)) : null;
        if (folder == null)
        {
            statusMessage = "Choose a folder inside this project's Assets folder: " + assets;
            return;
        }
        audioFolder = folder;
        statusMessage = "";
    }

    // Progress bars and asset imports break the layout when they run inside OnGUI.
    void RunAfterGUI(Action action)
    {
        EditorApplication.delayCall += () =>
        {
            if (this == null) return;
            StopPreview();
            ChangeRig(action);
            Repaint();
        };
    }

    void GenerateFolder(string folder)
    {
        var audioPaths = new List<string>();
        foreach (string guid in AssetDatabase.FindAssets("t:AudioClip", new[] { folder }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (includeSubfolders || Path.GetDirectoryName(path).Replace('\\', '/') == folder)
                audioPaths.Add(path);
        }
        audioPaths.Sort(StringComparer.OrdinalIgnoreCase);
        if (audioPaths.Count == 0)
        {
            statusMessage = "No audio clips were found in " + folder + ".";
            return;
        }

        int saved = 0;
        bool cancelled = false;
        var problems = new List<string>();
        var usedOutputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < audioPaths.Count; i++)
        {
            string fileName = Path.GetFileName(audioPaths[i]);
            AudioClip clip = AssetDatabase.LoadAssetAtPath<AudioClip>(audioPaths[i]);
            if (clip == null)
            {
                problems.Add(fileName + ": could not be loaded.");
                continue;
            }
            if (clip.loadType == AudioClipLoadType.Streaming)
            {
                problems.Add(fileName + ": uses Streaming load type. Change it to Decompress On Load or Compressed In Memory.");
                continue;
            }
            string outputPath = GetOutputPath(target, clip);
            if (!usedOutputs.Add(outputPath))
            {
                problems.Add(fileName + ": skipped, another clip in this folder has the same name.");
                continue;
            }

            bool wasLoaded = clip.loadState == AudioDataLoadState.Loaded;
            try
            {
                List<LipsyncGM.VoiceCue> cues = RhubarbLipSync.Analyze(clip, rhubarbPath, recognizer,
                    (i + 1) + "/" + audioPaths.Count + "  " + fileName);
                if (cues == null)
                {
                    cancelled = true;
                    break;
                }
                string info;
                LipsyncTimeFileData data = BuildTimeFileData(target, generator => generator.GenerateTimeFileData(cues, clip), out info);
                if (data.poses.Count == 0) problems.Add(fileName + ": no speech was detected.");
                else if (SaveTimeline(data, outputPath) == null) problems.Add(fileName + ": Unity did not import the .lstime.");
                else saved++;
            }
            catch (Exception e)
            {
                problems.Add(fileName + ": " + e.Message);
                Debug.LogException(e);
            }
            finally
            {
                if (!wasLoaded) clip.UnloadAudioData();
            }
        }
        if (target != null) target.BuildTimeline();

        statusMessage = (cancelled ? "Cancelled. " : "") + "Generated " + saved + " of " + audioPaths.Count + " .lstime files in " + folder;
        if (problems.Count > 0) statusMessage = "Some clips had problems. " + statusMessage + "\n" + string.Join("\n", problems.ToArray());
    }

    static TextAsset SaveTimeline(LipsyncTimeFileData data, string assetPath)
    {
        string projectRoot = Directory.GetParent(Application.dataPath).FullName;
        string fullPath = Path.GetFullPath(Path.Combine(projectRoot, assetPath));
        File.WriteAllText(fullPath, JsonUtility.ToJson(data, true), new UTF8Encoding(false));
        AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
        return AssetDatabase.LoadAssetAtPath<TextAsset>(assetPath);
    }

    static string GetCharacterFolder(LipsyncGM component)
    {
        if (component == null) return "Assets";

        GameObject character = component.sampleRoot != null ? component.sampleRoot : component.gameObject;
        string assetPath = AssetDatabase.GetAssetPath(character);
        if (string.IsNullOrEmpty(assetPath))
        {
            GameObject source = PrefabUtility.GetCorrespondingObjectFromSource(character);
            if (source != null) assetPath = AssetDatabase.GetAssetPath(source);
        }
        if (string.IsNullOrEmpty(assetPath))
        {
            GameObject outerRoot = PrefabUtility.GetOutermostPrefabInstanceRoot(character);
            if (outerRoot != null)
            {
                GameObject source = PrefabUtility.GetCorrespondingObjectFromSource(outerRoot);
                if (source != null) assetPath = AssetDatabase.GetAssetPath(source);
            }
        }

        if (string.IsNullOrEmpty(assetPath) || !assetPath.StartsWith("Assets/", StringComparison.Ordinal))
            return "Assets";

        string folder = Path.GetDirectoryName(assetPath);
        if (string.IsNullOrEmpty(folder)) return "Assets";
        folder = folder.Replace('\\', '/');
        return AssetDatabase.IsValidFolder(folder) ? folder : "Assets";
    }

    static void GetAudioOutputDefaults(LipsyncGM component, AudioClip clip, out string folder, out string fileName)
    {
        string assetPath = clip != null ? AssetDatabase.GetAssetPath(clip) : "";
        if (!string.IsNullOrEmpty(assetPath))
        {
            assetPath = assetPath.Replace('\\', '/');
            if (assetPath.StartsWith("Assets/", StringComparison.Ordinal))
            {
                string audioFolder = Path.GetDirectoryName(assetPath);
                audioFolder = string.IsNullOrEmpty(audioFolder) ? "" : audioFolder.Replace('\\', '/');
                if (!string.IsNullOrEmpty(audioFolder) && AssetDatabase.IsValidFolder(audioFolder))
                {
                    folder = audioFolder;
                    fileName = Path.GetFileNameWithoutExtension(assetPath);
                    return;
                }
            }
        }

        folder = GetCharacterFolder(component);
        fileName = clip != null ? Path.GetFileNameWithoutExtension(clip.name) : "LipsyncTimeline";
        if (string.IsNullOrWhiteSpace(fileName)) fileName = "LipsyncTimeline";
        foreach (char invalid in Path.GetInvalidFileNameChars())
            fileName = fileName.Replace(invalid, '_');
    }

    // Regenerating replaces the previous timeline of the same audio.
    static string GetOutputPath(LipsyncGM component, AudioClip clip)
    {
        string folder, fileName;
        GetAudioOutputDefaults(component, clip, out folder, out fileName);
        string assetPath = folder + "/" + fileName + ".lstime";

        // Without audio the name is generic, so only replace the timeline this component already uses.
        if (clip == null)
        {
            string current = component.timeFile != null ? AssetDatabase.GetAssetPath(component.timeFile) : "";
            bool ownsCurrent = current.StartsWith(folder + "/" + fileName, StringComparison.Ordinal) &&
                               current.EndsWith(".lstime", StringComparison.OrdinalIgnoreCase);
            return ownsCurrent ? current : AssetDatabase.GenerateUniqueAssetPath(assetPath);
        }
        return assetPath;
    }

    void Generate(string inputText)
    {
        if (sourceAudio == null) return;
        statusMessage = "";

        LipsyncTimeFileData data;
        string buildInfo;
        try
        {
            if (inputMode == InputMode.VoiceOnly)
            {
                List<LipsyncGM.VoiceCue> cues = RhubarbLipSync.Analyze(sourceAudio, rhubarbPath, recognizer);
                if (cues == null)
                {
                    statusMessage = "Voice analysis cancelled.";
                    return;
                }
                data = BuildTimeFileData(target, generator => generator.GenerateTimeFileData(cues, sourceAudio), out buildInfo);
            }
            else data = BuildTimeFileData(target, inputText, sourceAudio, out buildInfo);
        }
        catch (Exception e)
        {
            if (target != null) target.BuildTimeline();
            statusMessage = "Could not analyze the inputs: " + e.Message;
            Debug.LogException(e);
            return;
        }

        if (data == null || data.poses == null || data.poses.Count == 0)
        {
            if (target != null) target.BuildTimeline();
            statusMessage = inputMode == InputMode.VoiceOnly
                ? "No speech was detected in the audio."
                : "No pose keys were generated. Check the text and the rig's pose slots.";
            return;
        }

        string assetPath = GetOutputPath(target, sourceAudio);

        try
        {
            TextAsset imported = SaveTimeline(data, assetPath);

            if (imported == null)
            {
                statusMessage = "The .lstime file was written, but Unity did not import it as a TextAsset. Check the .lstime importer.";
                if (target != null) target.BuildTimeline();
                return;
            }

            if (target != null && assignTimelineToTarget)
            {
                Undo.RecordObject(target, "Assign LipSync Timeline");
                target.timeFile = imported;
                if (assignAudioForPlayback)
                {
                    target.audioClip = sourceAudio;
                    if (target.audioSource == null)
                        target.audioSource = target.GetComponent<AudioSource>();
                }
                MarkTargetDirty(target);
                if (!EditorUtility.IsPersistent(target) && target.gameObject.scene.IsValid())
                    EditorSceneManager.MarkSceneDirty(target.gameObject.scene);
                target.BuildTimeline();
            }
            else
            {
                if (target != null) target.BuildTimeline();
            }

            statusMessage = "Generated " + assetPath + "\n" + buildInfo;
        }
        catch (Exception e)
        {
            if (target != null) target.BuildTimeline();
            statusMessage = "Could not generate .lstime: " + e.Message;
            Debug.LogException(e);
        }
    }

    static LipsyncTimeFileData BuildTimeFileData(LipsyncGM settingsSource, string inputText, AudioClip inputAudio, out string buildInfo)
    {
        return BuildTimeFileData(settingsSource, generator => generator.GenerateTimeFileData(inputText, inputAudio), out buildInfo);
    }

    static LipsyncTimeFileData BuildTimeFileData(LipsyncGM settingsSource, Func<LipsyncGM, LipsyncTimeFileData> build, out string buildInfo)
    {
        GameObject temporaryObject = null;
        LipsyncGM generator = settingsSource;
        if (generator == null)
        {
            temporaryObject = new GameObject("LStimeGeneratorAnalysis") { hideFlags = HideFlags.HideAndDontSave };
            generator = temporaryObject.AddComponent<LipsyncGM>();
        }

        try
        {
            LipsyncTimeFileData data = build(generator);
            buildInfo = generator.DebugInfo;
            return data;
        }
        finally
        {
            if (temporaryObject != null) UnityEngine.Object.DestroyImmediate(temporaryObject);
        }
    }

    static void MarkTargetDirty(LipsyncGM component)
    {
        if (component == null) return;
        EditorUtility.SetDirty(component);
        if (PrefabUtility.IsPartOfPrefabInstance(component))
            PrefabUtility.RecordPrefabInstancePropertyModifications(component);
    }
}
