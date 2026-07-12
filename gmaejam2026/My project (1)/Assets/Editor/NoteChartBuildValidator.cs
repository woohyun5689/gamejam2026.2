using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

public sealed class NoteChartBuildValidator : IPreprocessBuildWithReport
{
    [Serializable]
    private sealed class ChartDocument
    {
        public int version;
        public string songName;
        public string audioSha256;
        public int sampleRate;
        public long totalSamples;
        public DifficultyChart[] charts;
    }

    [Serializable]
    private sealed class DifficultyChart
    {
        public string difficulty;
        public ChartNote[] notes;
    }

    [Serializable]
    private sealed class ChartNote
    {
        public long hitSample;
        public string kind;
        public int laneIndex;
    }

    private static readonly HashSet<string> RequiredDifficulties = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "EASY",
        "NORMAL",
        "HARD"
    };

    private static readonly HashSet<string> ValidKinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "GoodTap",
        "BadTap",
        "GoodWheelUp",
        "BadWheelDown"
    };

    public int callbackOrder => 0;

    public static void ValidateForAutomation()
    {
        List<string> errors = CollectErrors();
        if (errors.Count > 0)
        {
            throw new BuildFailedException(BuildErrorMessage(errors));
        }

        Debug.Log("[Note Chart Validation] All shipped charts match their imported audio clips.");
    }

    [MenuItem("Tools/Rhythm/Validate Note Charts")]
    private static void ValidateFromMenu()
    {
        List<string> errors = CollectErrors();
        if (errors.Count == 0)
        {
            Debug.Log("[Note Chart Validation] All shipped charts match their imported audio clips.");
            EditorUtility.DisplayDialog("Note Chart Validation", "All note charts are valid.", "OK");
            return;
        }

        string message = BuildErrorMessage(errors);
        Debug.LogError(message);
        EditorUtility.DisplayDialog("Note Chart Validation Failed", message, "OK");
    }

    public void OnPreprocessBuild(BuildReport report)
    {
        List<string> errors = CollectErrors();
        if (errors.Count > 0)
        {
            throw new BuildFailedException(BuildErrorMessage(errors));
        }
    }

    private static List<string> CollectErrors()
    {
        var errors = new List<string>();
        string chartFolder = Path.Combine(Application.dataPath, "Resources", "NoteCharts");
        string musicFolder = Path.Combine(Application.dataPath, "Resources", "Music");
        if (!Directory.Exists(chartFolder))
        {
            errors.Add("Resources/NoteCharts is missing.");
            return errors;
        }

        var seenSongs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string[] chartFiles = Directory.GetFiles(chartFolder, "*.json", SearchOption.TopDirectoryOnly);
        Array.Sort(chartFiles, StringComparer.OrdinalIgnoreCase);
        for (int fileIndex = 0; fileIndex < chartFiles.Length; fileIndex++)
        {
            string chartPath = chartFiles[fileIndex];
            ChartDocument chart;
            try
            {
                chart = JsonUtility.FromJson<ChartDocument>(File.ReadAllText(chartPath, Encoding.UTF8));
            }
            catch (Exception ex)
            {
                errors.Add(Path.GetFileName(chartPath) + ": JSON parse failed: " + ex.Message);
                continue;
            }

            if (chart == null || chart.version != 1 || string.IsNullOrWhiteSpace(chart.songName))
            {
                errors.Add(Path.GetFileName(chartPath) + ": invalid version or song name.");
                continue;
            }

            if (!seenSongs.Add(chart.songName))
            {
                errors.Add(chart.songName + ": duplicate note chart.");
            }

            string audioPath = Path.Combine(musicFolder, chart.songName + ".mp3");
            if (!File.Exists(audioPath))
            {
                errors.Add(chart.songName + ": matching MP3 is missing.");
                continue;
            }

            string actualHash = ComputeSha256(audioPath);
            if (string.IsNullOrWhiteSpace(chart.audioSha256)
                || !string.Equals(actualHash, chart.audioSha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                errors.Add(chart.songName + ": MP3 SHA-256 does not match the chart.");
            }

            string assetPath = "Assets" + audioPath.Substring(Application.dataPath.Length).Replace('\\', '/');
            AudioClip clip = AssetDatabase.LoadAssetAtPath<AudioClip>(assetPath);
            if (clip == null)
            {
                errors.Add(chart.songName + ": Unity could not load the AudioClip asset.");
                continue;
            }

            if (chart.sampleRate != clip.frequency)
            {
                errors.Add(chart.songName + ": sample rate mismatch (chart " + chart.sampleRate + ", clip " + clip.frequency + ").");
            }

            if (chart.totalSamples != clip.samples)
            {
                errors.Add(chart.songName + ": sample count mismatch (chart " + chart.totalSamples + ", clip " + clip.samples + ").");
            }

            ValidateDifficultyCharts(chart, errors);
        }

        if (chartFiles.Length == 0)
        {
            errors.Add("No JSON note charts were found.");
        }

        return errors;
    }

    private static void ValidateDifficultyCharts(ChartDocument chart, List<string> errors)
    {
        if (chart.charts == null)
        {
            errors.Add(chart.songName + ": difficulty charts are missing.");
            return;
        }

        var foundDifficulties = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int chartIndex = 0; chartIndex < chart.charts.Length; chartIndex++)
        {
            DifficultyChart difficulty = chart.charts[chartIndex];
            if (difficulty == null || string.IsNullOrWhiteSpace(difficulty.difficulty))
            {
                errors.Add(chart.songName + ": unnamed difficulty chart.");
                continue;
            }

            if (!foundDifficulties.Add(difficulty.difficulty))
            {
                errors.Add(chart.songName + ": duplicate " + difficulty.difficulty + " chart.");
            }

            if (difficulty.notes == null || difficulty.notes.Length == 0)
            {
                errors.Add(chart.songName + ": " + difficulty.difficulty + " has no notes.");
                continue;
            }

            long previousSample = -1;
            for (int noteIndex = 0; noteIndex < difficulty.notes.Length; noteIndex++)
            {
                ChartNote note = difficulty.notes[noteIndex];
                if (note == null
                    || note.hitSample <= previousSample
                    || note.hitSample < 0
                    || note.hitSample >= chart.totalSamples)
                {
                    errors.Add(chart.songName + ": invalid " + difficulty.difficulty + " note at index " + noteIndex + ".");
                    break;
                }

                if (!ValidKinds.Contains(note.kind) || note.laneIndex < 0 || note.laneIndex > 2)
                {
                    errors.Add(chart.songName + ": invalid note data in " + difficulty.difficulty + " at index " + noteIndex + ".");
                    break;
                }

                previousSample = note.hitSample;
            }
        }

        foreach (string required in RequiredDifficulties)
        {
            if (!foundDifficulties.Contains(required))
            {
                errors.Add(chart.songName + ": missing " + required + " chart.");
            }
        }
    }

    private static string ComputeSha256(string path)
    {
        using (FileStream stream = File.OpenRead(path))
        using (SHA256 sha = SHA256.Create())
        {
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", string.Empty).ToLowerInvariant();
        }
    }

    private static string BuildErrorMessage(List<string> errors)
    {
        var builder = new StringBuilder("Note chart validation failed:");
        for (int i = 0; i < errors.Count; i++)
        {
            builder.AppendLine();
            builder.Append("- ").Append(errors[i]);
        }

        return builder.ToString();
    }
}
