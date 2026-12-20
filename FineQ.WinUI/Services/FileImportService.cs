#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FineQ.Windows.Services;

/// <summary>
/// The files in one drop, classified before anything touches the show. Classification is pure
/// so the view model can explain rejected items before changing the show.
/// </summary>
internal sealed class ClassifiedFiles
{
    public List<string> Shows { get; } = new();

    public List<string> Musicue { get; } = new();

    public List<string> Audio { get; } = new();

    public List<string> Unsupported { get; } = new();

    public bool IsEmpty => Shows.Count == 0 && Musicue.Count == 0 && Audio.Count == 0 && Unsupported.Count == 0;

    public int Count => Shows.Count + Musicue.Count + Audio.Count + Unsupported.Count;
}

/// <summary>
/// File classification and the picker commands used by the shared view model.
///
/// A <c>.fineq</c> show is a bundle directory (the Rust model creates <c>show.json</c> plus an
/// audio folder inside it), so opening a show uses a folder picker rather than a file picker.
/// Saving uses a file-name picker and lets the Rust core create the bundle directory at the
/// chosen path.
///
/// Classification stays static and pure; the picker entry points are instance methods that
/// delegate to the injected <see cref="IFilePickerService"/>. That keeps the WinUI port free
/// of <c>Microsoft.Win32</c> dialogs while preserving the WPF call shapes.
/// </summary>
internal sealed class FileImportService
{
    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".wav", ".wave", ".aif", ".aiff", ".aifc", ".mp3", ".m4a", ".m4b", ".aac",
        ".flac", ".caf", ".au", ".snd", ".opus", ".ogg", ".oga",
    };

    private readonly IFilePickerService _pickers;

    public FileImportService(IFilePickerService pickers)
    {
        _pickers = pickers ?? throw new ArgumentNullException(nameof(pickers));
    }

    public static bool IsAudioFile(string path) =>
        !string.IsNullOrWhiteSpace(path) && AudioExtensions.Contains(Path.GetExtension(path));

    public static bool IsMusicueFile(string path) =>
        !string.IsNullOrWhiteSpace(path)
        && string.Equals(
            Path.GetExtension(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
            ".musicue",
            StringComparison.OrdinalIgnoreCase);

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
            else if (IsMusicueFile(path))
            {
                classified.Musicue.Add(path);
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
    public async Task<string?> ChooseShowToOpenAsync(string? initialDirectory = null)
    {
        var path = await _pickers.PickShowToOpenAsync(ExistingDirectory(initialDirectory));
        return string.IsNullOrWhiteSpace(path) ? null : path;
    }

    /// <summary>
    /// Save-name picker. The Rust core creates the bundle directory, so the picked path does
    /// not have to exist yet. A missing or foreign extension is replaced with <c>.fineq</c>.
    /// </summary>
    public async Task<string?> ChooseShowToSaveAsync(
        string suggestedTitle,
        string? initialDirectory = null)
    {
        var suggestedName = SanitizeFileName(suggestedTitle) + ".fineq";
        var path = await _pickers.PickShowToSaveAsync(
            suggestedName,
            ExistingDirectory(initialDirectory));
        return string.IsNullOrWhiteSpace(path) ? null : EnsureShowExtension(path);
    }

    /// <summary>Multi-select audio picker used by the Add Audio Cue toolbar command.</summary>
    public async Task<IReadOnlyList<string>> PickAudioFilesAsync()
    {
        var paths = await _pickers.PickAudioFilesAsync();
        return paths ?? Array.Empty<string>();
    }

    /// <summary>Generic folder picker, used where a command needs any folder.</summary>
    public Task<string?> PickFolderAsync() => _pickers.PickFolderAsync();

    /// <summary>
    /// Single audio picker used when repairing a broken Audio cue. The WinUI picker seam has
    /// no starting-path parameter, so the current file's folder is not preselected.
    /// </summary>
    public async Task<string?> ChooseAudioFileAsync(string? currentPath = null)
    {
        _ = currentPath;
        var path = await _pickers.PickAudioFileAsync();
        return string.IsNullOrWhiteSpace(path) ? null : path;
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

    public static string SanitizeFileName(string? name)
    {
        var candidate = string.IsNullOrWhiteSpace(name) ? "Untitled Show" : name.Trim();
        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            candidate = candidate.Replace(invalid, '-');
        }

        return string.IsNullOrWhiteSpace(candidate) ? "Untitled Show" : candidate;
    }

    private static string? ExistingDirectory(string? path) =>
        !string.IsNullOrWhiteSpace(path) && Directory.Exists(path) ? path : null;
}
