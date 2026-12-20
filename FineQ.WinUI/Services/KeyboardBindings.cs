#nullable enable

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using Windows.System;

namespace FineQ.Windows.Services;

/// <summary>
/// Persisted, observable store for fineQ's remappable operator shortcuts.
///
/// Defaults follow QLab's transport keys, translated to Windows chords. Bindings are stored as
/// JSON in <c>%AppData%\fineQ\keyboard-bindings.json</c>; a missing command means "Off".
/// <see cref="Set"/> rejects reserved Windows shortcuts and chords already used by another fineQ
/// command, exposing the reason in <see cref="ConflictMessage"/>, and
/// <see cref="ResetToDefaults"/> restores the QLab-like layout.
///
/// The saved format is shared with the WPF app: keys are WPF-compatible names and modifiers are
/// Ctrl, Alt, Shift and Win.
/// </summary>
internal sealed class KeyboardBindings : INotifyPropertyChanged
{
    private const int FormatVersion = 1;

    private readonly string _storagePath;
    private readonly Dictionary<KeyboardCommand, KeyChord> _bindings = new();

    public KeyboardBindings(string? storagePath = null)
    {
        _storagePath = string.IsNullOrWhiteSpace(storagePath)
            ? FineQPaths.KeyboardBindingsFile
            : storagePath;
        Load();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string? ConflictMessage { get; private set; }

    public string StoragePath => _storagePath;

    public IReadOnlyDictionary<KeyboardCommand, KeyChord> Bindings => _bindings;

    public KeyChord? BindingFor(KeyboardCommand command) =>
        _bindings.TryGetValue(command, out var binding) ? binding : null;

    public string? DisplayFor(KeyboardCommand command) => BindingFor(command)?.Display;

    /// <summary>Menu title with an inline shortcut only for unmodified keys.</summary>
    public string MenuTitle(string title, KeyboardCommand command)
    {
        var binding = BindingFor(command);
        return binding is null || binding.HasModifiers ? title : $"{title} ({binding.Display})";
    }

    public KeyboardCommand? CommandFor(KeyType key, KeyModifiers modifiers)
    {
        foreach (var (command, binding) in _bindings)
        {
            if (binding.Matches(key, modifiers))
            {
                return command;
            }
        }

        return null;
    }

    /// <summary>
    /// Matches a WinUI key event. The view obtains the modifier state from
    /// <see cref="KeyChord.GetCurrentModifiers"/> or from its own tracking.
    /// </summary>
    public KeyboardCommand? CommandFor(VirtualKey key, VirtualKeyModifiers modifiers)
    {
        var chord = KeyChord.FromVirtualKey(key, modifiers);
        return chord is null ? null : CommandFor(chord.Key, chord.Modifiers);
    }

    /// <summary>
    /// Rejects reserved Windows commands and chords used by another fineQ command. Passing
    /// null clears the binding (Off). Returns false and sets <see cref="ConflictMessage"/> on
    /// rejection.
    /// </summary>
    public bool Set(KeyChord? binding, KeyboardCommand command)
    {
        ConflictMessage = null;
        if (binding is null)
        {
            if (_bindings.Remove(command))
            {
                Save();
                NotifyBindingsChanged();
            }

            return true;
        }

        if (ReservedReason(binding) is { } reason)
        {
            ConflictMessage = $"{binding.Display} is reserved: {reason}.";
            NotifyConflictChanged();
            return false;
        }

        foreach (var (otherCommand, other) in _bindings)
        {
            if (otherCommand != command
                && other.Key == binding.Key
                && other.Modifiers == binding.Modifiers)
            {
                ConflictMessage = $"{binding.Display} is already used by {otherCommand.Title()}.";
                NotifyConflictChanged();
                return false;
            }
        }

        _bindings[command] = binding;
        Save();
        NotifyBindingsChanged();
        return true;
    }

    public bool Clear(KeyboardCommand command) => Set(null, command);

    public void ResetToDefaults()
    {
        _bindings.Clear();
        foreach (var (command, binding) in CreateDefaultBindings())
        {
            _bindings[command] = binding;
        }

        ConflictMessage = null;
        Save();
        NotifyBindingsChanged();
    }

    public void ClearMessage()
    {
        if (ConflictMessage is null)
        {
            return;
        }

        ConflictMessage = null;
        NotifyConflictChanged();
    }

    public void Reload()
    {
        Load();
        NotifyBindingsChanged();
    }

    public IReadOnlyList<KeyboardCommandGroup> Grouped =>
        KeyboardCommandInfo.GroupOrder
            .Select(group => new KeyboardCommandGroup(
                group,
                Enum.GetValues<KeyboardCommand>()
                    .Where(command => command.Group() == group)
                    .ToArray()))
            .ToArray();

    public static bool IsReserved(KeyChord binding) => ReservedReason(binding) is not null;

    // MARK: - Reserved Windows commands

    private static readonly (KeyType Key, KeyModifiers Modifiers, string Name)[] ReservedChords =
    {
        (KeyType.N, KeyModifiers.Control, "New"),
        (KeyType.O, KeyModifiers.Control, "Open"),
        (KeyType.S, KeyModifiers.Control, "Save"),
        (KeyType.S, KeyModifiers.Control | KeyModifiers.Shift, "Save As"),
        (KeyType.Z, KeyModifiers.Control, "Undo"),
        (KeyType.Z, KeyModifiers.Control | KeyModifiers.Shift, "Redo"),
        (KeyType.Y, KeyModifiers.Control, "Redo"),
        (KeyType.C, KeyModifiers.Control, "Copy"),
        (KeyType.V, KeyModifiers.Control, "Paste"),
        (KeyType.X, KeyModifiers.Control, "Cut"),
        (KeyType.A, KeyModifiers.Control, "Select All"),
        (KeyType.F, KeyModifiers.Control, "Find"),
        (KeyType.H, KeyModifiers.Control, "Replace"),
        (KeyType.P, KeyModifiers.Control, "Print"),
        (KeyType.W, KeyModifiers.Control, "Close"),
        (KeyType.M, KeyModifiers.Control, "Minimize"),
        (KeyType.Tab, KeyModifiers.Control, "Next tab"),
        (KeyType.Tab, KeyModifiers.Control | KeyModifiers.Shift, "Previous tab"),
        (KeyType.F4, KeyModifiers.Control, "Close window"),
        (KeyType.F4, KeyModifiers.Alt, "Close window"),
        (KeyType.F6, KeyModifiers.Control, "Next pane"),
        (KeyType.Escape, KeyModifiers.Alt, "Switch window"),
        (KeyType.Tab, KeyModifiers.Alt, "Switch window"),
        (KeyType.Space, KeyModifiers.Alt, "Window menu"),
        (KeyType.Escape, KeyModifiers.Control, "Start"),
        (KeyType.Escape, KeyModifiers.Control | KeyModifiers.Shift, "Task Manager"),
        (KeyType.Back, KeyModifiers.Control, "Delete word"),
        (KeyType.Delete, KeyModifiers.Control, "Delete word"),
        (KeyType.Left, KeyModifiers.Control, "Word navigation"),
        (KeyType.Right, KeyModifiers.Control, "Word navigation"),
        (KeyType.Up, KeyModifiers.Control, "Document navigation"),
        (KeyType.Down, KeyModifiers.Control, "Document navigation"),
        (KeyType.Left, KeyModifiers.Alt, "Back"),
        (KeyType.Right, KeyModifiers.Alt, "Forward"),
        (KeyType.Home, KeyModifiers.Control, "Document start"),
        (KeyType.End, KeyModifiers.Control, "Document end"),
        (KeyType.F1, KeyModifiers.None, "Help"),
        (KeyType.F10, KeyModifiers.None, "Menu bar"),
        (KeyType.F10, KeyModifiers.Shift, "Context menu"),
    };

    private static string? ReservedReason(KeyChord binding)
    {
        // Every Windows-key chord belongs to the shell.
        if ((binding.Modifiers & KeyModifiers.Windows) != 0)
        {
            return "it belongs to Windows";
        }

        foreach (var (key, modifiers, name) in ReservedChords)
        {
            if (binding.Key == key && binding.Modifiers == modifiers)
            {
                return $"it belongs to {name}";
            }
        }

        return null;
    }

    // MARK: - Defaults and persistence

    private static Dictionary<KeyboardCommand, KeyChord> CreateDefaultBindings() => new()
    {
        [KeyboardCommand.Go] = new(KeyType.Space, KeyModifiers.None),
        [KeyboardCommand.Panic] = new(KeyType.Escape, KeyModifiers.None),
        [KeyboardCommand.StopAll] = new(KeyType.OemPeriod, KeyModifiers.Control),
        [KeyboardCommand.PauseAll] = new(KeyType.OemOpenBrackets, KeyModifiers.None),
        [KeyboardCommand.ResumeAll] = new(KeyType.OemCloseBrackets, KeyModifiers.None),
        [KeyboardCommand.ResetAll] = new(KeyType.R, KeyModifiers.Control | KeyModifiers.Shift),

        [KeyboardCommand.Preview] = new(KeyType.V, KeyModifiers.None),
        [KeyboardCommand.Audition] = new(KeyType.V, KeyModifiers.Alt),
        // Alt+Space is reserved by Windows for the window menu, so Audition GO uses Ctrl+Shift+Space.
        [KeyboardCommand.AuditionGo] = new(KeyType.Space, KeyModifiers.Control | KeyModifiers.Shift),
        [KeyboardCommand.Load] = new(KeyType.L, KeyModifiers.None),
        [KeyboardCommand.PauseSelected] = new(KeyType.P, KeyModifiers.None),
        [KeyboardCommand.FlagSelected] = new(KeyType.F, KeyModifiers.None),
        [KeyboardCommand.ContinueSelected] = new(KeyType.C, KeyModifiers.None),
        [KeyboardCommand.PanicSelected] = new(KeyType.S, KeyModifiers.None),
        [KeyboardCommand.StartCue] = new(KeyType.Return, KeyModifiers.Control),
        [KeyboardCommand.PauseCue] = new(
            KeyType.P,
            KeyModifiers.Control | KeyModifiers.Alt),
        [KeyboardCommand.StopCue] = new(
            KeyType.OemPeriod,
            KeyModifiers.Control | KeyModifiers.Alt),
        [KeyboardCommand.EditNumber] = new(KeyType.N, KeyModifiers.None),
        [KeyboardCommand.EditName] = new(KeyType.Q, KeyModifiers.None),
        [KeyboardCommand.EditNotes] = new(KeyType.O, KeyModifiers.None),
        [KeyboardCommand.EditTarget] = new(KeyType.T, KeyModifiers.None),
        [KeyboardCommand.EditPreWait] = new(KeyType.E, KeyModifiers.None),
        [KeyboardCommand.EditDuration] = new(KeyType.D, KeyModifiers.None),
        [KeyboardCommand.EditPostWait] = new(KeyType.W, KeyModifiers.None),
        [KeyboardCommand.DuplicateCue] = new(KeyType.D, KeyModifiers.Control),
        [KeyboardCommand.MoveCueUp] = new(
            KeyType.Up,
            KeyModifiers.Control | KeyModifiers.Alt),
        [KeyboardCommand.MoveCueDown] = new(
            KeyType.Down,
            KeyModifiers.Control | KeyModifiers.Alt),

        [KeyboardCommand.SetStandby] = new(KeyType.L, KeyModifiers.Control),
        [KeyboardCommand.RevealStandby] = new(
            KeyType.L,
            KeyModifiers.Control | KeyModifiers.Shift),
        [KeyboardCommand.SelectCue] = new(KeyType.J, KeyModifiers.Control),
        [KeyboardCommand.MovePlayhead] = new(
            KeyType.J,
            KeyModifiers.Control | KeyModifiers.Shift),
        [KeyboardCommand.NextSequence] = new(KeyType.OemPlus, KeyModifiers.None),
        [KeyboardCommand.PreviousSequence] = new(KeyType.OemMinus, KeyModifiers.None),
        [KeyboardCommand.ExpandAllGroups] = new(KeyType.OemPeriod, KeyModifiers.Shift),
        [KeyboardCommand.CollapseAllGroups] = new(KeyType.OemComma, KeyModifiers.Shift),

        [KeyboardCommand.ShowWarnings] = new(KeyType.B, KeyModifiers.Control),
        [KeyboardCommand.EnterShowMode] = new(
            KeyType.OemCloseBrackets,
            KeyModifiers.Control | KeyModifiers.Shift),
        [KeyboardCommand.ExitShowMode] = new(
            KeyType.OemOpenBrackets,
            KeyModifiers.Control | KeyModifiers.Shift),
        [KeyboardCommand.ShowInspector] = new(KeyType.I, KeyModifiers.Control),

        [KeyboardCommand.AddTransportCue1] = new(
            KeyType.D1,
            KeyModifiers.Control | KeyModifiers.Alt),
        [KeyboardCommand.AddTransportCue2] = new(
            KeyType.D2,
            KeyModifiers.Control | KeyModifiers.Alt),
        [KeyboardCommand.AddTransportCue3] = new(
            KeyType.D3,
            KeyModifiers.Control | KeyModifiers.Alt),
        [KeyboardCommand.AddTransportCue4] = new(
            KeyType.D4,
            KeyModifiers.Control | KeyModifiers.Alt),
        [KeyboardCommand.AddTransportCue5] = new(
            KeyType.D5,
            KeyModifiers.Control | KeyModifiers.Alt),
    };

    private void Load()
    {
        _bindings.Clear();
        foreach (var (command, binding) in CreateDefaultBindings())
        {
            _bindings[command] = binding;
        }

        if (!File.Exists(_storagePath))
        {
            return;
        }

        try
        {
            var stored = JsonSerializer.Deserialize<StoredKeyboardBindings>(
                File.ReadAllText(_storagePath));
            if (stored is null || stored.Bindings is null)
            {
                return;
            }

            // A present file is authoritative: an empty map really means every command is Off.
            _bindings.Clear();
            foreach (var (name, json) in stored.Bindings)
            {
                if (!Enum.TryParse<KeyboardCommand>(name, ignoreCase: true, out var command)
                    || !Enum.IsDefined(command))
                {
                    continue;
                }

                if (KeyChord.FromJson(json) is { } binding)
                {
                    _bindings[command] = binding;
                }
            }
        }
        catch (Exception)
        {
            // A corrupt settings file must not prevent the app from starting; keep defaults.
            _bindings.Clear();
            foreach (var (command, binding) in CreateDefaultBindings())
            {
                _bindings[command] = binding;
            }
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_storagePath) ?? FineQPaths.Root);
            var payload = new StoredKeyboardBindings
            {
                Version = FormatVersion,
                Bindings = _bindings.ToDictionary(
                    pair => pair.Key.ToString(),
                    pair => pair.Value.ToJson()),
            };
            var json = JsonSerializer.Serialize(payload, SerializerOptions);
            var temporary = _storagePath + ".tmp";
            File.WriteAllText(temporary, json);
            File.Move(temporary, _storagePath, overwrite: true);
        }
        catch (Exception)
        {
            // Shortcuts persist best-effort; a locked or read-only profile must not break input.
        }
    }

    private void NotifyBindingsChanged()
    {
        OnPropertyChanged(nameof(Bindings));
        OnPropertyChanged(nameof(Grouped));
        OnPropertyChanged(nameof(ConflictMessage));
    }

    private void NotifyConflictChanged() => OnPropertyChanged(nameof(ConflictMessage));

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
    };

    internal sealed class StoredKeyboardBindings
    {
        public StoredKeyboardBindings()
        {
        }

        public int Version { get; set; } = FormatVersion;

        public Dictionary<string, KeyChordJson> Bindings { get; set; } = new();
    }
}
