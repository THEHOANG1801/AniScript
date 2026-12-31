using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

[Serializable]
public class LipsyncTuneBoneData
{
    public string path = "";
    public int role;
}

[Serializable]
public class LipsyncTuneBoneDeltaData
{
    public string viseme = "";
    public string path = "";
    public Vector3 positionDelta;
    public Quaternion rotationDelta = Quaternion.identity;
}

[Serializable]
public class LipsyncTuneFileData
{
    public int version = 4;
    public string character = "";
    public List<LipsyncGM.PoseParams> poses = new List<LipsyncGM.PoseParams>();
    public List<LipsyncGM.PoseEntry> defaultPose = new List<LipsyncGM.PoseEntry>();
    public Vector3 faceForward;
    public float maxJawAngle;
    public float tongueAngle;
    public float amplitude;
    public bool hasSampleRootPath;
    public string sampleRootPath = "";
    public bool hasRigSetup;
    public string mouthRootPath = "";
    public List<LipsyncTuneBoneData> mouthBones = new List<LipsyncTuneBoneData>();
    public List<string> lipRing = new List<string>();
    public bool hasBoneDeltas;
    public List<LipsyncTuneBoneDeltaData> boneDeltas = new List<LipsyncTuneBoneDeltaData>();
}

public static class LipsyncTuneFileIO
{
    public static string RelativePath(Transform bone, Transform root)
    {
        if (bone == null || root == null) return "";
        if (bone == root) return ".";
        if (!bone.IsChildOf(root)) return "";

        var parts = new List<string>();
        for (Transform current = bone; current != null && current != root; current = current.parent)
            parts.Add(current.name);
        parts.Reverse();
        return string.Join("/", parts.ToArray());
    }

    static Transform ResolvePath(Transform root, string path)
    {
        if (root == null || string.IsNullOrEmpty(path)) return null;
        return path == "." ? root : root.Find(path);
    }

    static LipsyncGM.PoseParams Copy(LipsyncGM.PoseParams source)
    {
        return new LipsyncGM.PoseParams
        {
            name = source.name,
            jaw = source.jaw,
            wide = source.wide,
            round = source.round,
            press = source.press,
            fv = source.fv,
            smile = source.smile,
            tUp = source.tUp,
            tBack = source.tBack,
            tTip = source.tTip
        };
    }

    static LipsyncGM.SuggestSettings Copy(LipsyncGM.SuggestSettings source)
    {
        if (source == null) return new LipsyncGM.SuggestSettings();
        return new LipsyncGM.SuggestSettings
        {
            faceForward = source.faceForward,
            maxJawAngle = source.maxJawAngle,
            tongueAngle = source.tongueAngle,
            amplitude = source.amplitude,
            outputFolder = source.outputFolder
        };
    }

    static LipsyncGM.LipsyncTuneSnapshot CaptureSnapshot(LipsyncGM target)
    {
        var snapshot = new LipsyncGM.LipsyncTuneSnapshot
        {
            sampleRoot = target.sampleRoot,
            mouthRoot = target.mouthRoot,
            suggest = Copy(target.suggest)
        };
        if (target.mouthBones != null)
            foreach (LipsyncGM.MouthBone bone in target.mouthBones)
                if (bone != null)
                    snapshot.mouthBones.Add(new LipsyncGM.MouthBone { bone = bone.bone, role = bone.role });
        if (target.lipRing != null) snapshot.lipRing.AddRange(target.lipRing);
        if (target.defaultPose != null)
            foreach (LipsyncGM.PoseEntry pose in target.defaultPose)
                if (pose != null)
                    snapshot.defaultPose.Add(new LipsyncGM.PoseEntry
                    {
                        path = pose.path,
                        pos = pose.pos,
                        rot = pose.rot,
                        scl = pose.scl
                    });
        return snapshot;
    }

    public static string LoadButtonLabel(LipsyncGM target, string defaultLabel)
    {
        return target != null && !string.IsNullOrEmpty(target.loadedTunePath)
            ? "Loaded: " + Path.GetFileName(target.loadedTunePath)
            : defaultLabel;
    }

    public static GUIContent LoadButtonContent(LipsyncGM target, string defaultLabel)
    {
        return new GUIContent(
            LoadButtonLabel(target, defaultLabel),
            "Click to load or replace a .lstune. Alt-click to cancel it. Without a loaded tune, Suggest uses its script-default pose parameters.");
    }

    public static bool CancelLoadedTune(LipsyncGM target, out string message)
    {
        message = "";
        if (target == null || string.IsNullOrEmpty(target.loadedTunePath))
        {
            message = "No .lstune is currently loaded.";
            return false;
        }

        Undo.RecordObject(target, "Cancel LipSync Tune Load");
        LipsyncGM.LipsyncTuneSnapshot snapshot = target.tuneLoadSnapshot;
        // An empty snapshot was never captured; restoring it would erase the rig setup and default pose.
        if (snapshot != null && snapshot.sampleRoot == null && snapshot.mouthRoot == null &&
            snapshot.mouthBones.Count == 0 && snapshot.defaultPose.Count == 0)
            snapshot = null;
        if (snapshot != null)
        {
            target.sampleRoot = snapshot.sampleRoot;
            target.mouthRoot = snapshot.mouthRoot;
            target.suggest = Copy(snapshot.suggest);
            target.mouthBones = new List<LipsyncGM.MouthBone>();
            foreach (LipsyncGM.MouthBone bone in snapshot.mouthBones)
                if (bone != null)
                    target.mouthBones.Add(new LipsyncGM.MouthBone { bone = bone.bone, role = bone.role });
            target.lipRing = new List<Transform>(snapshot.lipRing);
            target.defaultPose = new List<LipsyncGM.PoseEntry>();
            foreach (LipsyncGM.PoseEntry pose in snapshot.defaultPose)
                if (pose != null)
                    target.defaultPose.Add(new LipsyncGM.PoseEntry
                    {
                        path = pose.path,
                        pos = pose.pos,
                        rot = pose.rot,
                        scl = pose.scl
                    });
        }
        target.poseParams = new List<LipsyncGM.PoseParams>();
        target.poseBoneDeltas = new List<LipsyncGM.PoseBoneDelta>();
        if (snapshot == null) target.suggest = new LipsyncGM.SuggestSettings();

        target.loadedTunePath = "";
        target.tuneLoadSnapshot = null;
        EditorUtility.SetDirty(target);
        PrefabUtility.RecordPrefabInstancePropertyModifications(target);
        LipSyncPoseSuggester.ResetToDefault(target);
        SceneView.RepaintAll();
        message = "Cancelled .lstune load; viseme parameters and bone deltas reset to defaults, previous rig settings restored, and the default pose applied.";
        return true;
    }

    public static List<LipsyncTuneBoneDeltaData> CaptureBoneDeltas(LipsyncGM target, string currentViseme)
    {
        var result = new List<LipsyncTuneBoneDeltaData>();
        if (target == null) return result;

        Transform root = target.GetSampleRoot().transform;
        List<Transform> bones = LipSyncPoseSuggester.GetCandidates(target);
        if (bones.Count == 0) return result;

        Transform[] all = root.GetComponentsInChildren<Transform>(true);
        var savedPositions = new Vector3[all.Length];
        var savedRotations = new Quaternion[all.Length];
        var savedScales = new Vector3[all.Length];
        for (int i = 0; i < all.Length; i++)
        {
            savedPositions[i] = all[i].localPosition;
            savedRotations[i] = all[i].localRotation;
            savedScales[i] = all[i].localScale;
        }

        var currentPositions = new Vector3[bones.Count];
        var currentRotations = new Quaternion[bones.Count];
        for (int i = 0; i < bones.Count; i++)
        {
            currentPositions[i] = bones[i].localPosition;
            currentRotations[i] = bones[i].localRotation;
        }

        List<LipsyncGM.PoseBoneDelta> oldDeltas = target.poseBoneDeltas;
        target.poseBoneDeltas = new List<LipsyncGM.PoseBoneDelta>();
        try
        {
            foreach (string viseme in LipSyncPoseSuggester.VisemeNames)
            {
                LipsyncGM.PoseParams parameters = LipSyncPoseSuggester.GetEffectiveParams(target, viseme);
                LipSyncPoseSuggester.PreviewParams(target, parameters, false);

                var basePositions = new Vector3[bones.Count];
                var baseRotations = new Quaternion[bones.Count];
                for (int i = 0; i < bones.Count; i++)
                {
                    basePositions[i] = bones[i].localPosition;
                    baseRotations[i] = bones[i].localRotation;
                }

                var desiredPositions = new Vector3[bones.Count];
                var desiredRotations = new Quaternion[bones.Count];
                if (viseme == currentViseme)
                {
                    Array.Copy(currentPositions, desiredPositions, bones.Count);
                    Array.Copy(currentRotations, desiredRotations, bones.Count);
                }
                else
                {
                    LipsyncGM.VisemeSlot slot = target.slots != null
                        ? target.slots.Find(s => s != null && s.name == viseme)
                        : null;
                    if (slot != null && slot.clip != null)
                    {
                        target.RestoreDefaultPose();
                        slot.clip.SampleAnimation(root.gameObject, slot.sampleTime);
                        for (int i = 0; i < bones.Count; i++)
                        {
                            desiredPositions[i] = bones[i].localPosition;
                            desiredRotations[i] = bones[i].localRotation;
                        }
                    }
                    else
                    {
                        Array.Copy(basePositions, desiredPositions, bones.Count);
                        Array.Copy(baseRotations, desiredRotations, bones.Count);
                    }
                }

                for (int i = 0; i < bones.Count; i++)
                {
                    string bonePath = RelativePath(bones[i], root);
                    if (string.IsNullOrEmpty(bonePath)) continue;
                    result.Add(new LipsyncTuneBoneDeltaData
                    {
                        viseme = viseme,
                        path = bonePath,
                        positionDelta = desiredPositions[i] - basePositions[i],
                        rotationDelta = desiredRotations[i] * Quaternion.Inverse(baseRotations[i])
                    });
                }
            }
        }
        finally
        {
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] == null) continue;
                all[i].localPosition = savedPositions[i];
                all[i].localRotation = savedRotations[i];
                all[i].localScale = savedScales[i];
            }
            target.poseBoneDeltas = oldDeltas;
        }
        return result;
    }

    public static bool LoadInto(LipsyncGM target, string path, out string message)
    {
        message = "";
        if (target == null)
        {
            message = "Select a LipsyncGM component first.";
            return false;
        }

        try
        {
            LipsyncTuneFileData data = JsonUtility.FromJson<LipsyncTuneFileData>(File.ReadAllText(path));
            if (data == null || data.version < 1 || data.version > 4 || data.poses == null || data.poses.Count == 0)
            {
                message = "Invalid or empty .lstune file.";
                return false;
            }

            var validNames = new HashSet<string>(LipSyncPoseSuggester.VisemeNames);
            var usedNames = new HashSet<string>();
            var loaded = new List<LipsyncGM.PoseParams>();
            foreach (LipsyncGM.PoseParams pose in data.poses)
            {
                if (pose == null || string.IsNullOrEmpty(pose.name) || !validNames.Contains(pose.name) || !usedNames.Add(pose.name))
                    continue;
                loaded.Add(Copy(pose));
            }
            if (loaded.Count == 0)
            {
                message = "The .lstune file has no supported viseme parameters.";
                return false;
            }

            Transform root = target.GetSampleRoot().transform;
            // Tune files carry authoring rig metadata, but loading a tune must not
            // replace the character's currently selected root or bone mapping.
            bool restoreSampleRoot = false;
            bool sampleRootPathMismatch = false;
            if (restoreSampleRoot)
            {
                Transform savedRoot = ResolvePath(target.transform, data.sampleRootPath);
                if (savedRoot == null)
                {
                    sampleRootPathMismatch = true;
                    restoreSampleRoot = false;
                }
                else root = savedRoot;
            }
            else if (data.version >= 3 && data.hasSampleRootPath) sampleRootPathMismatch = true;

            bool restoreSavedBasePose = data.version >= 2 && !sampleRootPathMismatch && data.defaultPose != null && data.defaultPose.Count > 0;
            if (restoreSavedBasePose)
            {
                foreach (LipsyncGM.PoseEntry pose in data.defaultPose)
                {
                    if (pose == null || ResolvePath(root, pose.path) == null)
                    {
                        restoreSavedBasePose = false;
                        break;
                    }
                }
            }

            bool restoreRigSetup = false;
            Transform savedMouthRoot = null;
            var savedMouthBones = new List<LipsyncGM.MouthBone>();
            var savedLipRing = new List<Transform>();
            if (restoreRigSetup)
            {
                if (!string.IsNullOrEmpty(data.mouthRootPath))
                {
                    savedMouthRoot = ResolvePath(root, data.mouthRootPath);
                    if (savedMouthRoot == null) restoreRigSetup = false;
                }
                foreach (LipsyncTuneBoneData bone in data.mouthBones)
                {
                    Transform mapped = bone != null ? ResolvePath(root, bone.path) : null;
                    if (mapped == null || !Enum.IsDefined(typeof(LipsyncGM.MouthRole), bone.role))
                    {
                        restoreRigSetup = false;
                        break;
                    }
                    savedMouthBones.Add(new LipsyncGM.MouthBone
                    {
                        bone = mapped,
                        role = (LipsyncGM.MouthRole)bone.role
                    });
                }
                if (restoreRigSetup)
                {
                    foreach (string bonePath in data.lipRing)
                    {
                        Transform mapped = ResolvePath(root, bonePath);
                        if (mapped == null)
                        {
                            restoreRigSetup = false;
                            break;
                        }
                        savedLipRing.Add(mapped);
                    }
                }
            }

            bool restoreBoneDeltas = data.version >= 4 && data.hasBoneDeltas && data.boneDeltas != null;
            var loadedBoneDeltas = new List<LipsyncGM.PoseBoneDelta>();
            if (restoreBoneDeltas)
            {
                foreach (LipsyncTuneBoneDeltaData delta in data.boneDeltas)
                {
                    Transform mapped = delta != null ? ResolvePath(root, delta.path) : null;
                    if (mapped == null || !validNames.Contains(delta.viseme))
                    {
                        restoreBoneDeltas = false;
                        break;
                    }
                    loadedBoneDeltas.Add(new LipsyncGM.PoseBoneDelta
                    {
                        viseme = delta.viseme,
                        bone = mapped,
                        positionDelta = delta.positionDelta,
                        rotationDelta = delta.rotationDelta
                    });
                }
            }

            Undo.RecordObject(target, "Load LipSync Tune");
            Undo.RecordObjects(root.GetComponentsInChildren<Transform>(true), "Load LipSync Tune");
            LipSyncPoseSuggester.ApplyDefaultPose(target);
            // Unity serializes a null snapshot as an empty one, so loadedTunePath tells whether a tune is active.
            if (target.tuneLoadSnapshot == null || string.IsNullOrEmpty(target.loadedTunePath))
                target.tuneLoadSnapshot = CaptureSnapshot(target);
            if (restoreSampleRoot) target.sampleRoot = root.gameObject;
            target.poseParams = loaded;
            if (data.version >= 2)
            {
                if (target.suggest == null) target.suggest = new LipsyncGM.SuggestSettings();
                if (data.faceForward.sqrMagnitude > 1e-6f) target.suggest.faceForward = data.faceForward;
                target.suggest.maxJawAngle = data.maxJawAngle;
                target.suggest.tongueAngle = data.tongueAngle;
                target.suggest.amplitude = data.amplitude;
            }
            if (restoreSavedBasePose)
            {
                var savedBasePose = new List<LipsyncGM.PoseEntry>();
                foreach (LipsyncGM.PoseEntry pose in data.defaultPose)
                    savedBasePose.Add(new LipsyncGM.PoseEntry
                    {
                        path = pose.path,
                        pos = pose.pos,
                        rot = pose.rot,
                        scl = pose.scl
                    });
                target.defaultPose = savedBasePose;
            }
            if (restoreRigSetup)
            {
                target.mouthRoot = savedMouthRoot;
                target.mouthBones = savedMouthBones;
                target.lipRing = savedLipRing;
            }
            target.poseBoneDeltas = restoreBoneDeltas ? loadedBoneDeltas : new List<LipsyncGM.PoseBoneDelta>();
            target.loadedTunePath = Path.GetFullPath(path);
            // The tune may have replaced the default pose.
            if (restoreSavedBasePose) LipSyncPoseSuggester.ApplyDefaultPose(target);

            EditorUtility.SetDirty(target);
            PrefabUtility.RecordPrefabInstancePropertyModifications(target);
            var details = new List<string>();
            if (data.version < 2) details.Add("legacy file: using current base pose and generation settings");
            else if (restoreSavedBasePose) details.Add("base pose restored");
            else details.Add("base pose paths do not match this rig; current base pose kept");
            if (data.version < 3) details.Add("current bone mapping and ring used");
            else
            {
                details.Add(restoreRigSetup ? "bone roles and ring restored" : "bone mapping did not match; current rig setup kept");
                if (sampleRootPathMismatch) details.Add("sample root path did not match");
            }
            if (data.version >= 4)
                details.Add(!data.hasBoneDeltas
                    ? "file contains no per-bone pose deltas"
                    : restoreBoneDeltas ? "per-bone pose deltas restored" : "pose delta paths did not match; no deltas applied");
            else details.Add("legacy file has no per-bone pose deltas");
            message = "Loaded " + loaded.Count + " viseme parameter sets from " + Path.GetFileName(path) + ". " + string.Join("; ", details.ToArray()) + ".";
            return true;
        }
        catch (Exception e)
        {
            message = "Could not load .lstune: " + e.Message;
            Debug.LogException(e);
            return false;
        }
    }
}
