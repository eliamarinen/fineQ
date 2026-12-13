#nullable enable

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Windows.Input;
using uniffi.fineq_ffi;
using KeyType = System.Windows.Input.Key;

namespace FineQ.Windows.Services;

/// <summary>
/// A physical key plus the modifier chord needed to fire one fineQ operator command.
///
/// The WPF <see cref="Key"/> is matched directly, so a binding keeps working when the keyboard
/// layout changes the character on the key. Shift is carried as a modifier rather than folded
/// into the key, which keeps ⇧⌘]-style chords stable.
/// </summary>
internal sealed record KeyChord
{
    public static readonly ModifierKeys ShortcutModifiers =
        ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift | ModifierKeys.Windows;

    public KeyChord(KeyType key, ModifierKeys modifiers)
    {
        Key = key;
        Modifiers = modifiers & ShortcutModifiers;
    }

    public KeyType Key { get; }

    public ModifierKeys Modifiers { get; }

    public bool HasModifiers => Modifiers != ModifierKeys.None;

    /// <summary>Human-readable shortcut, for example "Ctrl+Alt+P", "Esc" or "Space".</summary>
    public string Display
    {
        get
        {
            var text = new StringBuilder();
            if ((Modifiers & ModifierKeys.Control) != 0) text.Append("Ctrl+");
            if ((Modifiers & ModifierKeys.Alt) != 0) text.Append("Alt+");
            if ((Modifiers & ModifierKeys.Shift) != 0) text.Append("Shift+");
            if ((Modifiers & ModifierKeys.Windows) != 0) text.Append("Win+");
            text.Append(KeyLabel(Key));
            return text.ToString();
        }
    }

    public bool Matches(KeyType key, ModifierKeys modifiers) =>
        Key == key && (modifiers & ShortcutModifiers) == Modifiers;

    /// <summary>
    /// A WPF gesture for the binding. Menus must only take gestures with modifiers: an
    /// unmodified binding would fire while the operator is typing in a cue name.
    /// </summary>
    public KeyGesture? ToMenuGesture()
    {
        if (!HasModifiers || Key == KeyType.None || (Modifiers & ModifierKeys.Windows) != 0)
        {
            return null;
        }

        return new KeyGesture(Key, Modifiers);
    }

    /// <summary>Returns null for modifier-only keys, which cannot be a command trigger.</summary>
    public static KeyChord? FromKey(KeyType key, ModifierKeys modifiers)
    {
        if (key == KeyType.None || IsModifierKey(key))
        {
            return null;
        }

        return new KeyChord(key, modifiers);
    }

    public static KeyChord? FromKeyEventArgs(KeyEventArgs args)
    {
        var key = args.Key == KeyType.System ? args.SystemKey : args.Key;
        return FromKey(key, Keyboard.Modifiers);
    }

    public static bool IsModifierKey(KeyType key) =>
        key is KeyType.LeftCtrl or KeyType.RightCtrl
            or KeyType.LeftAlt or KeyType.RightAlt
            or KeyType.LeftShift or KeyType.RightShift
            or KeyType.LWin or KeyType.RWin
            or KeyType.System;

    public static string KeyLabel(KeyType key)
    {
        if ((int)key >= (int)KeyType.D0 && (int)key <= (int)KeyType.D9)
        {
            return ((int)key - (int)KeyType.D0).ToString();
        }

        if ((int)key >= (int)KeyType.NumPad0 && (int)key <= (int)KeyType.NumPad9)
        {
            return "Num" + ((int)key - (int)KeyType.NumPad0);
        }

        if ((int)key >= (int)KeyType.A && (int)key <= (int)KeyType.Z)
        {
            return key.ToString();
        }

        return key switch
        {
            KeyType.Space => "Space",
            KeyType.Escape => "Esc",
            KeyType.Return => "Enter",
            KeyType.Tab => "Tab",
            KeyType.Back => "Backspace",
            KeyType.Delete => "Delete",
            KeyType.Insert => "Insert",
            KeyType.Home => "Home",
            KeyType.End => "End",
            KeyType.Prior => "PageUp",
            KeyType.Next => "PageDown",
            KeyType.Up => "Up",
            KeyType.Down => "Down",
            KeyType.Left => "Left",
            KeyType.Right => "Right",
            KeyType.OemCloseBrackets => "]",
            KeyType.OemOpenBrackets => "[",
            KeyType.OemPeriod => ".",
            KeyType.OemComma => ",",
            KeyType.OemMinus => "-",
            KeyType.OemPlus => "+",
            KeyType.OemQuestion => "/",
            KeyType.OemSemicolon => ";",
            KeyType.OemQuotes => "'",
            KeyType.OemBackslash => "\\",
            KeyType.OemTilde => "`",
            _ => key.ToString(),
        };
    }

    public KeyChordJson ToJson() => new()
    {
        Key = Key.ToString(),
        Modifiers = ModifierNames(Modifiers).ToArray(),
    };

    public static KeyChord? FromJson(KeyChordJson? json)
    {
        if (json is null || string.IsNullOrWhiteSpace(json.Key))
        {
            return null;
        }

        if (!Enum.TryParse<KeyType>(json.Key, ignoreCase: true, out var key) || !Enum.IsDefined(key))
        {
            return null;
        }

        var modifiers = ModifierKeys.None;
        foreach (var name in json.Modifiers ?? Array.Empty<string>())
        {
            modifiers |= name.Trim().ToLowerInvariant() switch
            {
                "ctrl" or "control" => ModifierKeys.Control,
                "alt" or "option" => ModifierKeys.Alt,
                "shift" => ModifierKeys.Shift,
                "win" or "windows" => ModifierKeys.Windows,
                _ => ModifierKeys.None,
            };
        }

        return FromKey(key, modifiers);
    }

    private static IEnumerable<string> ModifierNames(ModifierKeys modifiers)
    {
        if ((modifiers & ModifierKeys.Control) != 0) yield return "Ctrl";
        if ((modifiers & ModifierKeys.Alt) != 0) yield return "Alt";
        if ((modifiers & ModifierKeys.Shift) != 0) yield return "Shift";
        if ((modifiers & ModifierKeys.Windows) != 0) yield return "Win";
    }
}

/// <summary>Serialized shape of a chord; names are used instead of numeric WPF enum values.</summary>
internal sealed class KeyChordJson
{
    public string Key { get; set; } = string.Empty;

    public string[] Modifiers { get; set; } = Array.Empty<string>();
}

/// <summary>
/// One fineQ-defined shortcut that the operator may remap. Standard Windows File/Edit/Window
/// commands are deliberately absent: they keep their system shortcuts.
/// </summary>
internal enum KeyboardCommand
{
    Go,
    Panic,
    StopAll,
    PauseAll,
    ResumeAll,
    ResetAll,

    Preview,
    Audition,
    Load,
    PauseSelected,
    FlagSelected,
    ContinueSelected,
    PanicSelected,
    StartCue,
    PauseCue,
    StopCue,
    EditName,
    DuplicateCue,
    MoveCueUp,
    MoveCueDown,

    SetStandby,
    RevealStandby,
    SelectCue,
    MovePlayhead,
    NextSequence,
    PreviousSequence,

    ShowWarnings,
    EnterShowMode,
    ExitShowMode,
    ShowInspector,

    AddTransportCue1,
    AddTransportCue2,
    AddTransportCue3,
    AddTransportCue4,
    AddTransportCue5,
}

internal static class KeyboardCommandInfo
{
    public const string TransportGroup = "Transport";
    public const string CueControlGroup = "Cue control";
    public const string StandbyGroup = "Standby and navigation";
    public const string ModesGroup = "Windows and modes";
    public const string AddTransportGroup = "Add transport cues";

    public static readonly string[] GroupOrder =
    {
        TransportGroup,
        CueControlGroup,
        StandbyGroup,
        ModesGroup,
        AddTransportGroup,
    };

    public static string Title(this KeyboardCommand command) => command switch
    {
        KeyboardCommand.Go => "GO",
        KeyboardCommand.Panic => "Panic",
        KeyboardCommand.StopAll => "Stop All",
        KeyboardCommand.PauseAll => "Pause All",
        KeyboardCommand.ResumeAll => "Resume All",
        KeyboardCommand.ResetAll => "Reset All",
        KeyboardCommand.Preview => "Preview Selected Cue",
        KeyboardCommand.Audition => "Audition Selected Cue",
        KeyboardCommand.Load => "Load Last Selected Cue",
        KeyboardCommand.PauseSelected => "Pause/Resume Running Cue",
        KeyboardCommand.FlagSelected => "Flag Selected Cue",
        KeyboardCommand.ContinueSelected => "Cycle Continue Mode",
        KeyboardCommand.PanicSelected => "Panic Selected Cue",
        KeyboardCommand.StartCue => "Start Selected Cue",
        KeyboardCommand.PauseCue => "Pause/Resume Selected Cue",
        KeyboardCommand.StopCue => "Stop Selected Cue",
        KeyboardCommand.EditName => "Edit Cue Name",
        KeyboardCommand.DuplicateCue => "Duplicate Cue",
        KeyboardCommand.MoveCueUp => "Move Cue Up",
        KeyboardCommand.MoveCueDown => "Move Cue Down",
        KeyboardCommand.SetStandby => "Set as Standby",
        KeyboardCommand.RevealStandby => "Reveal Standby",
        KeyboardCommand.SelectCue => "Select Cue…",
        KeyboardCommand.MovePlayhead => "Move Playhead to Cue…",
        KeyboardCommand.NextSequence => "Next Sequence",
        KeyboardCommand.PreviousSequence => "Previous Sequence",
        KeyboardCommand.ShowWarnings => "Show Warnings…",
        KeyboardCommand.EnterShowMode => "Enter Show Mode",
        KeyboardCommand.ExitShowMode => "Exit Show Mode",
        KeyboardCommand.ShowInspector => "Show Inspector",
        KeyboardCommand.AddTransportCue1 => "Add Start Cue",
        KeyboardCommand.AddTransportCue2 => "Add Stop Cue",
        KeyboardCommand.AddTransportCue3 => "Add Pause Cue",
        KeyboardCommand.AddTransportCue4 => "Add Load Cue",
        KeyboardCommand.AddTransportCue5 => "Add Reset Cue",
        _ => command.ToString(),
    };

    public static string Group(this KeyboardCommand command) => command switch
    {
        KeyboardCommand.Go or KeyboardCommand.Panic or KeyboardCommand.StopAll
            or KeyboardCommand.PauseAll or KeyboardCommand.ResumeAll or KeyboardCommand.ResetAll
            => TransportGroup,
        KeyboardCommand.Preview or KeyboardCommand.Audition or KeyboardCommand.Load
            or KeyboardCommand.PauseSelected or KeyboardCommand.FlagSelected
            or KeyboardCommand.ContinueSelected or KeyboardCommand.PanicSelected
            or KeyboardCommand.StartCue or KeyboardCommand.PauseCue or KeyboardCommand.StopCue
            or KeyboardCommand.EditName or KeyboardCommand.DuplicateCue
            or KeyboardCommand.MoveCueUp or KeyboardCommand.MoveCueDown
            => CueControlGroup,
        KeyboardCommand.SetStandby or KeyboardCommand.RevealStandby
            or KeyboardCommand.SelectCue or KeyboardCommand.MovePlayhead
            or KeyboardCommand.NextSequence or KeyboardCommand.PreviousSequence
            => StandbyGroup,
        KeyboardCommand.ShowWarnings or KeyboardCommand.EnterShowMode
            or KeyboardCommand.ExitShowMode or KeyboardCommand.ShowInspector
            => ModesGroup,
        _ => AddTransportGroup,
    };

    /// <summary>Preset action for the five "Add Transport Cue 1–5" commands.</summary>
    public static ControlActionDto? TransportAction(this KeyboardCommand command) => command switch
    {
        KeyboardCommand.AddTransportCue1 => ControlActionDto.Start,
        KeyboardCommand.AddTransportCue2 => ControlActionDto.Stop,
        KeyboardCommand.AddTransportCue3 => ControlActionDto.Pause,
        KeyboardCommand.AddTransportCue4 => ControlActionDto.Load,
        KeyboardCommand.AddTransportCue5 => ControlActionDto.Reset,
        _ => null,
    };

    public static KeyboardCommand? ForTransportAction(ControlActionDto action) => action switch
    {
        ControlActionDto.Start => KeyboardCommand.AddTransportCue1,
        ControlActionDto.Stop => KeyboardCommand.AddTransportCue2,
        ControlActionDto.Pause => KeyboardCommand.AddTransportCue3,
        ControlActionDto.Load => KeyboardCommand.AddTransportCue4,
        ControlActionDto.Reset => KeyboardCommand.AddTransportCue5,
        _ => null,
    };
}

internal sealed record KeyboardCommandGroup(
    string Name,
    IReadOnlyList<KeyboardCommand> Commands);

/// <summary>
/// Persisted, observable store for fineQ's remappable operator shortcuts.
///
/// Defaults follow QLab's transport keys, translated to Windows chords. Bindings are stored as
/// JSON in <c>%AppData%\fineQ\keyboard-bindings.json</c>; a missing command means "Off".
/// <see cref="Set"/> rejects reserved Windows shortcuts and chords already used by another fineQ
/// command, exposing the reason in <see cref="ConflictMessage"/>, and
/// <see cref="ResetToDefaults"/> restores the QLab-like layout.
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

    public KeyboardCommand? CommandFor(Key key, ModifierKeys modifiers)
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

    public KeyboardCommand? CommandFor(KeyEventArgs args)
    {
        var key = args.Key == Key.System ? args.SystemKey : args.Key;
        return CommandFor(key, Keyboard.Modifiers);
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

    private static readonly (Key Key, ModifierKeys Modifiers, string Name)[] ReservedChords =
    {
        (Key.N, ModifierKeys.Control, "New"),
        (Key.O, ModifierKeys.Control, "Open"),
        (Key.S, ModifierKeys.Control, "Save"),
        (Key.S, ModifierKeys.Control | ModifierKeys.Shift, "Save As"),
        (Key.Z, ModifierKeys.Control, "Undo"),
        (Key.Z, ModifierKeys.Control | ModifierKeys.Shift, "Redo"),
        (Key.Y, ModifierKeys.Control, "Redo"),
        (Key.C, ModifierKeys.Control, "Copy"),
        (Key.V, ModifierKeys.Control, "Paste"),
        (Key.X, ModifierKeys.Control, "Cut"),
        (Key.A, ModifierKeys.Control, "Select All"),
        (Key.F, ModifierKeys.Control, "Find"),
        (Key.H, ModifierKeys.Control, "Replace"),
        (Key.P, ModifierKeys.Control, "Print"),
        (Key.W, ModifierKeys.Control, "Close"),
        (Key.M, ModifierKeys.Control, "Minimize"),
        (Key.Tab, ModifierKeys.Control, "Next tab"),
        (Key.Tab, ModifierKeys.Control | ModifierKeys.Shift, "Previous tab"),
        (Key.F4, ModifierKeys.Control, "Close window"),
        (Key.F4, ModifierKeys.Alt, "Close window"),
        (Key.F6, ModifierKeys.Control, "Next pane"),
        (Key.Escape, ModifierKeys.Alt, "Switch window"),
        (Key.Tab, ModifierKeys.Alt, "Switch window"),
        (Key.Space, ModifierKeys.Alt, "Window menu"),
        (Key.Escape, ModifierKeys.Control, "Start"),
        (Key.Escape, ModifierKeys.Control | ModifierKeys.Shift, "Task Manager"),
        (Key.Back, ModifierKeys.Control, "Delete word"),
        (Key.Delete, ModifierKeys.Control, "Delete word"),
        (Key.Left, ModifierKeys.Control, "Word navigation"),
        (Key.Right, ModifierKeys.Control, "Word navigation"),
        (Key.Up, ModifierKeys.Control, "Document navigation"),
        (Key.Down, ModifierKeys.Control, "Document navigation"),
        (Key.Left, ModifierKeys.Alt, "Back"),
        (Key.Right, ModifierKeys.Alt, "Forward"),
        (Key.Home, ModifierKeys.Control, "Document start"),
        (Key.End, ModifierKeys.Control, "Document end"),
        (Key.F1, ModifierKeys.None, "Help"),
        (Key.F10, ModifierKeys.None, "Menu bar"),
        (Key.F10, ModifierKeys.Shift, "Context menu"),
    };

    private static string? ReservedReason(KeyChord binding)
    {
        // Every Windows-key chord belongs to the shell.
        if ((binding.Modifiers & ModifierKeys.Windows) != 0)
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
        [KeyboardCommand.Go] = new(Key.Space, ModifierKeys.None),
        [KeyboardCommand.Panic] = new(Key.Escape, ModifierKeys.None),
        [KeyboardCommand.StopAll] = new(Key.OemPeriod, ModifierKeys.Control),
        [KeyboardCommand.PauseAll] = new(Key.OemOpenBrackets, ModifierKeys.None),
        [KeyboardCommand.ResumeAll] = new(Key.OemCloseBrackets, ModifierKeys.None),
        [KeyboardCommand.ResetAll] = new(Key.R, ModifierKeys.Control | ModifierKeys.Shift),

        [KeyboardCommand.Preview] = new(Key.V, ModifierKeys.None),
        [KeyboardCommand.Audition] = new(Key.V, ModifierKeys.Alt),
        [KeyboardCommand.Load] = new(Key.L, ModifierKeys.None),
        [KeyboardCommand.PauseSelected] = new(Key.P, ModifierKeys.None),
        [KeyboardCommand.FlagSelected] = new(Key.F, ModifierKeys.None),
        [KeyboardCommand.ContinueSelected] = new(Key.C, ModifierKeys.None),
        [KeyboardCommand.PanicSelected] = new(Key.S, ModifierKeys.None),
        [KeyboardCommand.StartCue] = new(Key.Enter, ModifierKeys.Control),
        [KeyboardCommand.PauseCue] = new(Key.P, ModifierKeys.Control | ModifierKeys.Alt),
        [KeyboardCommand.StopCue] = new(Key.OemPeriod, ModifierKeys.Control | ModifierKeys.Alt),
        [KeyboardCommand.EditName] = new(Key.E, ModifierKeys.Control | ModifierKeys.Alt),
        [KeyboardCommand.DuplicateCue] = new(Key.D, ModifierKeys.Control),
        [KeyboardCommand.MoveCueUp] = new(Key.Up, ModifierKeys.Control | ModifierKeys.Alt),
        [KeyboardCommand.MoveCueDown] = new(Key.Down, ModifierKeys.Control | ModifierKeys.Alt),

        [KeyboardCommand.SetStandby] = new(Key.L, ModifierKeys.Control),
        [KeyboardCommand.RevealStandby] = new(Key.L, ModifierKeys.Control | ModifierKeys.Shift),
        [KeyboardCommand.SelectCue] = new(Key.J, ModifierKeys.Control),
        [KeyboardCommand.MovePlayhead] = new(Key.J, ModifierKeys.Control | ModifierKeys.Shift),
        [KeyboardCommand.NextSequence] = new(Key.OemPlus, ModifierKeys.None),
        [KeyboardCommand.PreviousSequence] = new(Key.OemMinus, ModifierKeys.None),

        [KeyboardCommand.ShowWarnings] = new(Key.B, ModifierKeys.Control),
        [KeyboardCommand.EnterShowMode] = new(
            Key.OemCloseBrackets,
            ModifierKeys.Control | ModifierKeys.Shift),
        [KeyboardCommand.ExitShowMode] = new(
            Key.OemOpenBrackets,
            ModifierKeys.Control | ModifierKeys.Shift),
        [KeyboardCommand.ShowInspector] = new(Key.I, ModifierKeys.Control),

        [KeyboardCommand.AddTransportCue1] = new(Key.D1, ModifierKeys.Control | ModifierKeys.Alt),
        [KeyboardCommand.AddTransportCue2] = new(Key.D2, ModifierKeys.Control | ModifierKeys.Alt),
        [KeyboardCommand.AddTransportCue3] = new(Key.D3, ModifierKeys.Control | ModifierKeys.Alt),
        [KeyboardCommand.AddTransportCue4] = new(Key.D4, ModifierKeys.Control | ModifierKeys.Alt),
        [KeyboardCommand.AddTransportCue5] = new(Key.D5, ModifierKeys.Control | ModifierKeys.Alt),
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
