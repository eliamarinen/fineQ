#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace FineQ.Windows.Services;

/// <summary>
/// The files in one drop, classified before anything touches the show. Classification is pure
/// so the view model can explain rejected items before changing the show.
/// </summary>
internal sealed class ClassifiedFiles
{
    public List<string> Shows { get; } = new();

    public List<string> Audio { get; } = new();

    public List<string> Unsupported { get; } = new();

    public bool IsEmpty => Shows.Count == 0 && Audio.Count == 0 && Unsupported.Count == 0;

    public int Count => Shows.Count + Audio.Count + Unsupported.Count;
}

/// <summary>
/// File classification and the native Windows pickers used by the shared view model.
///
/// A <c>.fineq</c> show is a bundle directory (the Rust model creates <c>show.json</c> plus an
/// audio folder inside it), so opening a show uses the .NET 8 WPF folder picker rather than a
/// file picker. Saving uses a file-name picker and lets the Rust core create the bundle
/// directory at the chosen path.
/// </summary>
internal static class FileImportService
{
    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".wav", ".wave", ".aif", ".aiff", ".aifc", ".mp3", ".m4a", ".m4b", ".aac",
        ".flac", ".caf", ".au", ".snd", ".opus", ".ogg", ".oga",
    };

    public static bool IsAudioFile(string path) =>
        !string.IsNullOrWhiteSpace(path) && AudioExtensions.Contains(Path.GetExtension(path));

    public static bool IsShowPackage(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(Path.GetExtension(trimmed), ".fineq", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Also accept a direct path to the bundle's manifest, which Core::open supports.
        return string.Equals(Path.GetFileName(trimmed), "show.json", StringComparison.OrdinalIgnoreCase);
    }

    public static ClassifiedFiles Classify(IEnumerable<string> paths)
    {
        var classified = new ClassifiedFiles();
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            if (IsShowPackage(path))
            {
                classified.Shows.Add(path);
            }
            else if (IsAudioFile(path))
            {
                classified.Audio.Add(path);
            }
            else
            {
                classified.Unsupported.Add(path);
            }
        }

        return classified;
    }

    /// <summary>Human-readable list of up to three file names, like the macOS drop banner.</summary>
    public static string FileList(IReadOnlyList<string> paths)
    {
        var names = paths
            .Take(3)
            .Select(path => $"“{Path.GetFileName(path)}”")
            .ToArray();
        var suffix = paths.Count > 3 ? $" and {paths.Count - 3} more" : string.Empty;
        return string.Join(", ", names) + suffix;
    }

    /// <summary>Folder picker for a <c>.fineq</c> bundle.</summary>
    public static string? ChooseShowToOpen(string? initialDirectory = null)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Open a fineQ show",
            Multiselect = false,
        };

        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
        {
            dialog.InitialDirectory = initialDirectory;
        }

        return dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FolderName)
            ? dialog.FolderName
            : null;
    }

    /// <summary>
    /// Save-name picker. The Rust core creates the bundle directory, so the picked path does
    /// not have to exist yet. A missing or foreign extension is replaced with <c>.fineq</c>.
    /// </summary>
    public static string? ChooseShowToSave(string suggestedTitle, string? initialDirectory = null)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Save fineQ show",
            Filter = "fineQ show (*.fineq)|*.fineq",
            DefaultExt = ".fineq",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = SanitizeFileName(suggestedTitle) + ".fineq",
        };

        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
        {
            dialog.InitialDirectory = initialDirectory;
        }

        return dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FileName)
            ? EnsureShowExtension(dialog.FileName)
            : null;
    }

    /// <summary>Multi-select audio picker used by the Add Audio Cue toolbar command.</summary>
    public static IReadOnlyList<string> ChooseAudioFiles(string? initialDirectory = null)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Add audio files",
            Multiselect = true,
            CheckFileExists = true,
            Filter =
                "Audio files|*.wav;*.wave;*.aif;*.aiff;*.aifc;*.mp3;*.m4a;*.m4b;*.aac;*.flac;*.caf;*.au;*.snd;*.opus;*.ogg;*.oga"
                + "|All files|*.*",
        };

        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
        {
            dialog.InitialDirectory = initialDirectory;
        }

        return dialog.ShowDialog() == true ? dialog.FileNames : Array.Empty<string>();
    }

    /// <summary>Single audio picker used when repairing a broken Audio cue.</summary>
    public static string? ChooseAudioFile(string? currentPath = null)
    {
        var initialDirectory = string.IsNullOrWhiteSpace(currentPath)
            ? null
            : Path.GetDirectoryName(currentPath);
        var dialog = new OpenFileDialog
        {
            Title = "Choose an audio file",
            Multiselect = false,
            CheckFileExists = true,
            Filter =
                "Audio files|*.wav;*.wave;*.aif;*.aiff;*.aifc;*.mp3;*.m4a;*.m4b;*.aac;*.flac;*.caf;*.au;*.snd;*.opus;*.ogg;*.oga"
                + "|All files|*.*",
        };

        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
        {
            dialog.InitialDirectory = initialDirectory;
            dialog.FileName = Path.GetFileName(currentPath ?? string.Empty);
        }

        return dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FileName)
            ? dialog.FileName
            : null;
    }

    public static string EnsureShowExtension(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(Path.GetExtension(trimmed), ".fineq", StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : trimmed + ".fineq";
    }

    private static string SanitizeFileName(string? name)
    {
        var candidate = string.IsNullOrWhiteSpace(name) ? "Untitled Show" : name.Trim();
        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            candidate = candidate.Replace(invalid, '-');
        }

        return string.IsNullOrWhiteSpace(candidate) ? "Untitled Show" : candidate;
    }
}
