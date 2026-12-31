using System;
using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Gives access to the samples of any clip. AudioClip.GetData does not work on Streaming clips, so those are
/// analyzed through a temporary copy of the source file; the original asset and its import settings are untouched.
/// </summary>
sealed class ReadableAudioClip : IDisposable
{
    public AudioClip Clip { get; private set; }

    string temporaryFolder;

    public ReadableAudioClip(AudioClip clip)
    {
        Clip = clip;
        if (clip == null || clip.loadType != AudioClipLoadType.Streaming) return;
        try
        {
            Clip = ImportCopy(clip);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    AudioClip ImportCopy(AudioClip clip)
    {
        string sourcePath = AssetDatabase.GetAssetPath(clip);
        if (string.IsNullOrEmpty(sourcePath) || !File.Exists(Path.GetFullPath(sourcePath)))
            throw new InvalidOperationException("Could not find the source file of the Streaming clip " + clip.name + ".");

        string folder = "Assets/AniScriptTemp_" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(Path.GetFullPath(folder));
        temporaryFolder = folder;

        // Keep the file name: it is stored in the timeline as the clip name.
        string copyPath = folder + "/" + Path.GetFileName(sourcePath);
        File.Copy(Path.GetFullPath(sourcePath), Path.GetFullPath(copyPath));
        File.SetAttributes(Path.GetFullPath(copyPath), FileAttributes.Normal); // Read-only files cannot be deleted.
        AssetDatabase.ImportAsset(folder);
        AssetDatabase.ImportAsset(copyPath, ImportAssetOptions.ForceSynchronousImport);

        // A project's default import preset may make the copy Streaming too.
        var copy = AssetDatabase.LoadAssetAtPath<AudioClip>(copyPath);
        var importer = AssetImporter.GetAtPath(copyPath) as AudioImporter;
        if (copy != null && importer != null && copy.loadType == AudioClipLoadType.Streaming)
        {
            AudioImporterSampleSettings settings = importer.defaultSampleSettings;
            settings.loadType = AudioClipLoadType.DecompressOnLoad;
            importer.defaultSampleSettings = settings;
            importer.ClearSampleSettingOverride(BuildPipeline.GetBuildTargetGroup(EditorUserBuildSettings.activeBuildTarget).ToString());
            importer.SaveAndReimport();
            copy = AssetDatabase.LoadAssetAtPath<AudioClip>(copyPath);
        }
        if (copy == null || copy.loadType == AudioClipLoadType.Streaming)
            throw new InvalidOperationException("Could not read the Streaming clip " + clip.name + ". Set its Load Type to Decompress On Load.");
        return copy;
    }

    public void Dispose()
    {
        if (temporaryFolder == null) return;
        string folder = temporaryFolder;
        temporaryFolder = null;
        Clip = null;
        if (AssetDatabase.DeleteAsset(folder)) return;

        // The folder was never imported.
        FileUtil.DeleteFileOrDirectory(folder);
        FileUtil.DeleteFileOrDirectory(folder + ".meta");
    }
}
