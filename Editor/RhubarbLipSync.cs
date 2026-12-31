using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

/// <summary>Runs the Rhubarb Lip Sync command line tool on an AudioClip and maps its mouth shapes to LipsyncGM pose slots.</summary>
public static class RhubarbLipSync
{
    public enum Recognizer { AnyLanguage, English }

    const string ExecutablePrefKey = "LipsyncGM.RhubarbPath";

#pragma warning disable 0649
    [Serializable] class OutputFile { public List<MouthCue> mouthCues; }
    [Serializable] class MouthCue { public float start; public float end; public string value; }
    [Serializable] class StatusMessage { public string type; public float value; public string reason; }
#pragma warning restore 0649

    /// <summary>Returns the chosen executable, or one found in the project, or null.</summary>
    public static string FindExecutable()
    {
        string saved = EditorPrefs.GetString(ExecutablePrefKey, "");
        if (!string.IsNullOrEmpty(saved) && File.Exists(saved)) return saved;

        foreach (string guid in AssetDatabase.FindAssets("rhubarb"))
        {
            string path = Path.GetFullPath(AssetDatabase.GUIDToAssetPath(guid));
            string file = Path.GetFileName(path);
            bool matches = Application.platform == RuntimePlatform.WindowsEditor
                ? string.Equals(file, "rhubarb.exe", StringComparison.OrdinalIgnoreCase)
                : file == "rhubarb";
            if (matches && File.Exists(path)) return path;
        }
        return null;
    }

    public static void SetExecutable(string path)
    {
        EditorPrefs.SetString(ExecutablePrefKey, path);
    }

    /// <summary>Analyzes the clip. Returns null if the user cancels; throws if the analysis fails.</summary>
    public static List<LipsyncGM.VoiceCue> Analyze(AudioClip clip, string executable, Recognizer recognizer, string progressLabel = null)
    {
        if (string.IsNullOrEmpty(executable) || !File.Exists(executable))
            throw new FileNotFoundException("The Rhubarb executable was not found.");

        string tempBase = Path.Combine(Path.GetTempPath(), "lstime_" + Guid.NewGuid().ToString("N"));
        string wavPath = tempBase + ".wav";
        string jsonPath = tempBase + ".json";
        try
        {
            // Prefer the original recording: Unity's import compression makes recognition less accurate.
            // Other formats are decoded by Unity, because Rhubarb cannot read them.
            string inputPath = FindSourceWav(clip);
            if (inputPath == null)
            {
                WriteWav(clip, wavPath);
                inputPath = wavPath;
            }
            if (!Run(executable, recognizer, inputPath, jsonPath, progressLabel ?? clip.name)) return null;

            var output = JsonUtility.FromJson<OutputFile>(File.ReadAllText(jsonPath));
            var cues = new List<LipsyncGM.VoiceCue>();
            if (output == null || output.mouthCues == null) return cues;
            foreach (MouthCue cue in output.mouthCues)
                cues.Add(new LipsyncGM.VoiceCue { start = cue.start, end = cue.end, pose = ToPose(cue.value) });
            return cues;
        }
        finally
        {
            EditorUtility.ClearProgressBar();
            TryDelete(wavPath);
            TryDelete(jsonPath);
        }
    }

    // Shape descriptions: https://github.com/DanielSWolf/rhubarb-lip-sync#mouth-shapes
    static string ToPose(string shape)
    {
        switch (shape)
        {
            case "A": return "BMP";
            case "B": return "I";    // Slightly open, clenched teeth: K, S, T and "ee".
            case "C": return "E";
            case "D": return "A";
            case "E": return "O";
            case "F": return "U";
            case "G": return "FV";
            case "H": return "DTNL"; // Raised tongue: long L.
            default: return "Rest";  // X
        }
    }

    static bool Run(string executable, Recognizer recognizer, string wavPath, string jsonPath, string progressLabel)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            Arguments = "--machineReadable -f json -r " +
                        (recognizer == Recognizer.English ? "pocketSphinx" : "phonetic") +
                        " -o \"" + jsonPath + "\" \"" + wavPath + "\"",
            WorkingDirectory = Path.GetDirectoryName(executable),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8
        };

        object gate = new object();
        float progress = 0f;
        string failure = null;
        string lastLine = "";

        using (var process = new Process { StartInfo = startInfo })
        {
            process.ErrorDataReceived += (sender, e) =>
            {
                if (string.IsNullOrEmpty(e.Data)) return;
                StatusMessage message = null;
                try { message = JsonUtility.FromJson<StatusMessage>(e.Data); }
                catch (ArgumentException) { }
                lock (gate)
                {
                    lastLine = e.Data;
                    if (message == null) return;
                    if (message.type == "progress") progress = message.value;
                    else if (message.type == "failure") failure = message.reason;
                }
            };
            process.Start();
            process.BeginErrorReadLine();

            while (!process.WaitForExit(100))
            {
                float shown;
                lock (gate) shown = progress;
                if (!EditorUtility.DisplayCancelableProgressBar("Rhubarb Lip Sync", "Analyzing voice: " + progressLabel, shown))
                    continue;
                try { process.Kill(); }
                catch (InvalidOperationException) { } // Finished in the meantime.
                process.WaitForExit();
                return false;
            }
            process.WaitForExit(); // Also flushes the remaining stderr lines.

            if (process.ExitCode != 0 || !File.Exists(jsonPath))
                throw new InvalidOperationException("Rhubarb failed (exit code " + process.ExitCode + "): " + (failure ?? lastLine));
        }
        return true;
    }

    static string FindSourceWav(AudioClip clip)
    {
        string assetPath = AssetDatabase.GetAssetPath(clip);
        if (!assetPath.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)) return null;
        string fullPath = Path.GetFullPath(assetPath);
        return File.Exists(fullPath) ? fullPath : null;
    }

    static void WriteWav(AudioClip clip, string path)
    {
        if (clip.loadState != AudioDataLoadState.Loaded) clip.LoadAudioData();
        int channels = clip.channels;
        int frames = clip.samples;
        var samples = new float[frames * channels];
        if (!clip.GetData(samples, 0))
            throw new InvalidOperationException("Could not read audio data from " + clip.name + ". Set its Load Type to Decompress On Load.");

        using (var writer = new BinaryWriter(File.Create(path)))
        {
            int dataSize = frames * 2;
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + dataSize);
            writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            writer.Write(16);
            writer.Write((short)1);            // PCM
            writer.Write((short)1);            // Mono
            writer.Write(clip.frequency);
            writer.Write(clip.frequency * 2);  // Bytes per second
            writer.Write((short)2);            // Bytes per frame
            writer.Write((short)16);           // Bits per sample
            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(dataSize);
            for (int i = 0; i < frames; i++)
            {
                float sum = 0f;
                for (int c = 0; c < channels; c++) sum += samples[i * channels + c];
                writer.Write((short)Mathf.RoundToInt(Mathf.Clamp(sum / channels, -1f, 1f) * short.MaxValue));
            }
        }
    }

    static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
