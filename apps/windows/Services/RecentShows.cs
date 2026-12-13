#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace FineQ.Windows.Services;

/// <summary>
/// One entry in the Welcome view's recent-show list.
/// </summary>
internal sealed record RecentShowEntry(string Path, string DisplayName)
{
    public string FileName => System.IO.Path.GetFileName(Path);
}

/// <summary>
/// Persists the recently opened shows in <c>%AppData%\fineQ\recent-shows.json</c>.
///
/// Paths are stored as full paths and compared case-insensitively, so opening the same bundle
/// through a different casing or a trailing separator does not duplicate an entry. Missing
/// bundles are pruned on load (a removed show must not stay in the Welcome list), and writes are
/// atomic so a crash mid-save cannot corrupt the settings file.
/// </summary>
internal sealed class RecentShows : INotifyPropertyChanged
{
    public const int MaxEntries = 8;
    private const int FormatVersion = 1;

    private readonly string _storagePath;
    private readonly ObservableCollection<RecentShowEntry> _entries = new();

    public RecentShows(string? storagePath = null)
    {
        _storagePath = string.IsNullOrWhiteSpace(storagePath)
            ? FineQPaths.RecentShowsFile
            : storagePath;
        Load();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<RecentShowEntry> Entries => _entries;

    public string StoragePath => _storagePath;

    public IReadOnlyList<string> Paths => _entries.Select(entry => entry.Path).ToArray();

    /// <summary>
    /// Adds (or promotes) a show. The newest entry is first; the list is capped at
    /// <see cref="MaxEntries"/>. Anything that is neither a file nor a directory is ignored.
    /// </summary>
    public void Add(string path)
    {
        var normalized = Normalize(path);
        if (normalized is null)
        {
            return;
        }

        for (var index = _entries.Count - 1; index >= 0; index--)
        {
            if (PathsEqual(_entries[index].Path, normalized))
            {
                _entries.RemoveAt(index);
            }
        }

        _entries.Insert(0, CreateEntry(normalized));
        while (_entries.Count > MaxEntries)
        {
            _entries.RemoveAt(_entries.Count - 1);
        }

        Save();
        OnPropertyChanged(nameof(Paths));
    }

    public bool Remove(string path)
    {
        var normalized = Normalize(path);
        if (normalized is null)
        {
            return false;
        }

        var removed = false;
        for (var index = _entries.Count - 1; index >= 0; index--)
        {
            if (PathsEqual(_entries[index].Path, normalized))
            {
                _entries.RemoveAt(index);
                removed = true;
            }
        }

        if (removed)
        {
            Save();
            OnPropertyChanged(nameof(Paths));
        }

        return removed;
    }

    public void Clear()
    {
        if (_entries.Count == 0)
        {
            return;
        }

        _entries.Clear();
        Save();
        OnPropertyChanged(nameof(Paths));
    }

    /// <summary>Re-reads the file, for example after an external edit.</summary>
    public void Reload()
    {
        Load();
        OnPropertyChanged(nameof(Paths));
    }

    private void Load()
    {
        _entries.Clear();
        if (!File.Exists(_storagePath))
        {
            return;
        }

        try
        {
            var json = File.ReadAllText(_storagePath);
            var stored = JsonSerializer.Deserialize<StoredRecentShows>(json);
            if (stored is null || stored.Shows is null)
            {
                return;
            }

            foreach (var path in stored.Shows)
            {
                var normalized = Normalize(path);
                if (normalized is null)
                {
                    continue;
                }

                // Conflict detection: a hand-edited or older file may repeat a path in a
                // different case. Keep the first (newest) occurrence only.
                if (_entries.Any(entry => PathsEqual(entry.Path, normalized)))
                {
                    continue;
                }

                _entries.Add(CreateEntry(normalized));
                if (_entries.Count == MaxEntries)
                {
                    break;
                }
            }
        }
        catch (Exception)
        {
            // Settings are best-effort: a corrupt or unreadable file starts an empty list
            // instead of blocking startup.
            _entries.Clear();
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_storagePath) ?? FineQPaths.Root);
            var payload = new StoredRecentShows
            {
                Version = FormatVersion,
                Shows = _entries.Select(entry => entry.Path).ToList(),
            };
            var json = JsonSerializer.Serialize(payload, SerializerOptions);
            var temporary = _storagePath + ".tmp";
            File.WriteAllText(temporary, json);
            File.Move(temporary, _storagePath, overwrite: true);
        }
        catch (Exception)
        {
            // Recent shows are a convenience; never fail a show open/save because the list
            // could not be written (read-only profile, roaming profile sync, ...).
        }
    }

    private static RecentShowEntry CreateEntry(string normalizedPath)
    {
        var trimmed = normalizedPath.TrimEnd(
            System.IO.Path.DirectorySeparatorChar,
            System.IO.Path.AltDirectorySeparatorChar);

        // A bundle can also be remembered through its manifest path; show the bundle name.
        if (string.Equals(
                System.IO.Path.GetFileName(trimmed),
                "show.json",
                StringComparison.OrdinalIgnoreCase))
        {
            trimmed = System.IO.Path.GetDirectoryName(trimmed) ?? trimmed;
        }

        var name = System.IO.Path.GetFileNameWithoutExtension(trimmed);
        return new RecentShowEntry(
            normalizedPath,
            string.IsNullOrWhiteSpace(name) ? trimmed : name);
    }

    /// <summary>
    /// Full path for an existing file or bundle directory. Returns null for a missing entry so
    /// a stale path can never be persisted.
    /// </summary>
    private static string? Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            var full = System.IO.Path.GetFullPath(path);
            return File.Exists(full) || Directory.Exists(full) ? full : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool PathsEqual(string left, string right) =>
        string.Equals(
            left.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar),
            right.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
    };

    internal sealed class StoredRecentShows
    {
        public StoredRecentShows()
        {
        }

        public int Version { get; set; } = FormatVersion;
        public List<string> Shows { get; set; } = new();
    }
}

/// <summary>
/// Windows equivalent of the macOS app's <c>UserDefaults</c> locations. Both settings files live
/// under roaming <c>%AppData%\fineQ</c>; if the profile has no roaming folder, local app data is
/// used instead.
/// </summary>
internal static class FineQPaths
{
    public static string Root { get; } = ResolveRoot();

    public static string RecentShowsFile => Path.Combine(Root, "recent-shows.json");

    public static string KeyboardBindingsFile => Path.Combine(Root, "keyboard-bindings.json");

    public static string SettingsFile => Path.Combine(Root, "settings.json");

    private static string ResolveRoot()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(appData))
        {
            appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        }

        if (string.IsNullOrWhiteSpace(appData))
        {
            appData = AppContext.BaseDirectory;
        }

        return Path.Combine(appData, "fineQ");
    }
}

/// <summary>
/// Small persisted application preferences that are not part of a show document.
///
/// Today this holds the MIDI input enable preference. The Windows port has no MIDI input
/// service yet; the flag is still persisted and exposed so Settings can bind it now, and a
/// platform input implementation can subscribe to <see cref="Changed"/> and start listening.
/// </summary>
internal sealed class WorkspaceSettings : INotifyPropertyChanged
{
    private const int FormatVersion = 1;

    private readonly string _storagePath;
    private bool _midiInputEnabled;

    public WorkspaceSettings(string? storagePath = null)
    {
        _storagePath = string.IsNullOrWhiteSpace(storagePath)
            ? FineQPaths.SettingsFile
            : storagePath;
        Load();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised when a persisted preference changes, including from Settings.</summary>
    public event EventHandler<bool>? Changed;

    public string StoragePath => _storagePath;

    public bool MidiInputEnabled
    {
        get => _midiInputEnabled;
        set
        {
            if (_midiInputEnabled == value)
            {
                return;
            }

            _midiInputEnabled = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MidiInputEnabled)));
            Save();
            Changed?.Invoke(this, value);
        }
    }

    public void Reload()
    {
        Load();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MidiInputEnabled)));
    }

    private void Load()
    {
        _midiInputEnabled = false;
        if (!File.Exists(_storagePath))
        {
            return;
        }

        try
        {
            var stored = JsonSerializer.Deserialize<StoredSettings>(File.ReadAllText(_storagePath));
            if (stored is not null)
            {
                _midiInputEnabled = stored.MidiInputEnabled;
            }
        }
        catch (Exception)
        {
            _midiInputEnabled = false;
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_storagePath) ?? FineQPaths.Root);
            var json = JsonSerializer.Serialize(
                new StoredSettings { Version = FormatVersion, MidiInputEnabled = _midiInputEnabled },
                SerializerOptions);
            var temporary = _storagePath + ".tmp";
            File.WriteAllText(temporary, json);
            File.Move(temporary, _storagePath, overwrite: true);
        }
        catch (Exception)
        {
            // Preferences are best-effort; never fail a settings toggle because the profile
            // cannot be written.
        }
    }

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
    };

    internal sealed class StoredSettings
    {
        public StoredSettings()
        {
        }

        public int Version { get; set; } = FormatVersion;

        public bool MidiInputEnabled { get; set; }
    }
}
