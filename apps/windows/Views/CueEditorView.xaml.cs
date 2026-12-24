using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using FineQ.Windows.ViewModels;
using Microsoft.Win32;
using uniffi.fineq_ffi;

namespace FineQ.Windows.Views;

/// <summary>
/// Hosts the cue editor tabs. The view receives the cue to edit from
/// <see cref="InspectorView"/> and keeps the inherited workspace DataContext for commands.
/// All writes go through <see cref="CueEditorViewModel"/> which calls the Core update
/// commands and then asks <see cref="WorkspaceViewModel"/> to refresh.
/// </summary>
public partial class CueEditorView : UserControl
{
    private WorkspaceViewModel? _workspace;
    private CueEditorViewModel? _editor;

    public CueEditorView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            AttachWorkspace(DataContext as WorkspaceViewModel);
            if (_editor is null)
            {
                RebuildEditor();
            }
        };
        DataContextChanged += (_, _) => AttachWorkspace(DataContext as WorkspaceViewModel);
        Unloaded += (_, _) =>
        {
            DetachEditor();
            if (_workspace is not null)
            {
                _workspace.EditCueRequested -= Workspace_EditCueRequested;
            }

            _workspace = null;
        };
    }
    internal static readonly DependencyProperty CueProperty = DependencyProperty.Register(
        nameof(Cue),
        typeof(CueDto),
        typeof(CueEditorView),
        new PropertyMetadata(null, OnCueChanged));

    internal CueDto? Cue
    {
        get => (CueDto?)GetValue(CueProperty);
        set => SetValue(CueProperty, value);
    }

    public static readonly DependencyProperty IsReadOnlyProperty = DependencyProperty.Register(
        nameof(IsReadOnly),
        typeof(bool),
        typeof(CueEditorView),
        new PropertyMetadata(false, OnIsReadOnlyChanged));

    public bool IsReadOnly
    {
        get => (bool)GetValue(IsReadOnlyProperty);
        set => SetValue(IsReadOnlyProperty, value);
    }

    private static void OnCueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((CueEditorView)d).RebuildEditor();

    private static void OnIsReadOnlyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (CueEditorView)d;
        if (view._editor is not null)
        {
            view._editor.IsReadOnly = view.IsReadOnly;
        }
    }

    private void AttachWorkspace(WorkspaceViewModel? workspace)
    {
        if (ReferenceEquals(_workspace, workspace))
        {
            return;
        }

        DetachEditor();
        if (_workspace is not null)
        {
            _workspace.EditCueRequested -= Workspace_EditCueRequested;
        }

        _workspace = workspace;
        if (_workspace is not null)
        {
            _workspace.EditCueRequested += Workspace_EditCueRequested;
        }

        RebuildEditor();
    }

    private void Workspace_EditCueRequested(object? sender, string cueId)
    {
        if (_editor is null || _editor.CueId != cueId)
        {
            return;
        }

        Tabs.SelectedItem = BasicsTab;
        NameBox.Focus();
        NameBox.SelectAll();
    }

    public event EventHandler? EditorTabsUpdated;

    public object? EditorDataContext => ContentRoot.DataContext;

    public bool HasCue => _editor is not null;

    internal void SetWorkspace(WorkspaceViewModel? workspace)
    {
        if (ReferenceEquals(_workspace, workspace))
        {
            RebuildEditor();
            return;
        }

        _workspace = workspace;
        RebuildEditor();
    }

    public CueEditorTabState GetTabState()
    {
        if (_editor is null)
        {
            return CueEditorTabState.Empty;
        }

        var kind = _editor.Kind;
        var isAudio = kind == KindDto.Audio;
        var isFade = kind == KindDto.Fade;
        var isGroup = kind == KindDto.Group;
        var isMessage = kind is KindDto.Control or KindDto.Network or KindDto.Midi;
        var mode = _editor.GroupMode;

        return new CueEditorTabState(
            HasCue: true,
            Basics: true,
            Triggers: true,
            AudioIo: isAudio,
            AudioTime: isAudio,
            AudioLevels: isAudio,
            FadeCurve: isFade,
            FadeLevels: isFade,
            GroupMode: isGroup,
            GroupPlaylist: isGroup && mode == GroupModeDto.Playlist,
            GroupTimeline: isGroup && mode != GroupModeDto.Playlist,
            GroupTimelineHeader: mode == GroupModeDto.Timeline ? "Timeline" : "Children",
            Settings: isMessage);
    }

    public UIElement? DetachTabContent(string tabName)
    {
        var tab = tabName switch
        {
            nameof(BasicsTab) => BasicsTab,
            nameof(TriggersTab) => TriggersTab,
            nameof(AudioIoTab) => AudioIoTab,
            nameof(AudioTimeTab) => AudioTimeTab,
            nameof(AudioLevelsTab) => AudioLevelsTab,
            nameof(FadeCurveTab) => FadeCurveTab,
            nameof(FadeLevelsTab) => FadeLevelsTab,
            nameof(GroupModeTab) => GroupModeTab,
            nameof(GroupPlaylistTab) => GroupPlaylistTab,
            nameof(GroupTimelineTab) => GroupTimelineTab,
            nameof(SettingsTab) => SettingsTab,
            _ => null,
        };

        if (tab?.Content is not UIElement content)
        {
            return null;
        }

        tab.Content = null;
        return content;
    }

    private void RebuildEditor()
    {
        if (_workspace is null)
        {
            DetachEditor();
            ContentRoot.DataContext = null;
            ContentRoot.Visibility = Visibility.Collapsed;
            EditorTabsUpdated?.Invoke(this, EventArgs.Empty);
            return;
        }

        var cue = Cue;
        if (cue is null)
        {
            DetachEditor();
            ContentRoot.DataContext = null;
            ContentRoot.Visibility = Visibility.Collapsed;
            EditorTabsUpdated?.Invoke(this, EventArgs.Empty);
            return;
        }

        ContentRoot.Visibility = Visibility.Visible;

        if (_editor is not null && _editor.CueId == cue.Id)
        {
            _editor.ReloadFrom(cue);
            _editor.IsReadOnly = IsReadOnly;
            EditorTabsUpdated?.Invoke(this, EventArgs.Empty);
            return;
        }

        DetachEditor();
        _editor = new CueEditorViewModel(_workspace, cue, IsReadOnly);
        _editor.TabsChanged += Editor_TabsChanged;
        ContentRoot.DataContext = _editor;
        ApplyTabs();
    }

    private void DetachEditor()
    {
        if (_editor is null)
        {
            return;
        }

        _editor.TabsChanged -= Editor_TabsChanged;
        _editor.Detach();
        _editor = null;
        ContentRoot.DataContext = null;
    }

    private void Editor_TabsChanged(object? sender, EventArgs e) => ApplyTabs();

    private void ApplyTabs()
    {
        if (_editor is null)
        {
            EditorTabsUpdated?.Invoke(this, EventArgs.Empty);
            return;
        }

        var kind = _editor.Kind;
        var isAudio = kind == KindDto.Audio;
        var isFade = kind == KindDto.Fade;
        var isGroup = kind == KindDto.Group;
        var isMessage = kind is KindDto.Control or KindDto.Network or KindDto.Midi;
        var mode = _editor.GroupMode;

        BasicsTab.Visibility = Visibility.Visible;
        TriggersTab.Visibility = Visibility.Visible;
        AudioIoTab.Visibility = isAudio ? Visibility.Visible : Visibility.Collapsed;
        AudioTimeTab.Visibility = isAudio ? Visibility.Visible : Visibility.Collapsed;
        AudioLevelsTab.Visibility = isAudio ? Visibility.Visible : Visibility.Collapsed;
        FadeCurveTab.Visibility = isFade ? Visibility.Visible : Visibility.Collapsed;
        FadeLevelsTab.Visibility = isFade ? Visibility.Visible : Visibility.Collapsed;
        GroupModeTab.Visibility = isGroup ? Visibility.Visible : Visibility.Collapsed;
        GroupPlaylistTab.Visibility = isGroup && mode == GroupModeDto.Playlist
            ? Visibility.Visible
            : Visibility.Collapsed;
        GroupTimelineTab.Visibility = isGroup && mode != GroupModeDto.Playlist
            ? Visibility.Visible
            : Visibility.Collapsed;
        GroupTimelineTab.Header = mode == GroupModeDto.Timeline ? "Timeline" : "Children";
        SettingsTab.Visibility = isMessage ? Visibility.Visible : Visibility.Collapsed;

        if (Tabs.SelectedItem is TabItem selected && selected.Visibility != Visibility.Visible)
        {
            Tabs.SelectedItem = BasicsTab;
        }

        EditorTabsUpdated?.Invoke(this, EventArgs.Empty);
    }

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Tabs.SelectedItem is TabItem selected && selected.Visibility != Visibility.Visible)
        {
            Tabs.SelectedItem = BasicsTab;
        }
    }

    private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_editor is null)
        {
            return;
        }

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl
            or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.Tab)
        {
            return;
        }

        if (key is Key.Escape)
        {
            HotkeyBox.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            e.Handled = true;
            return;
        }

        if (key is Key.Delete or Key.Back)
        {
            _editor.ClearHotkey();
            e.Handled = true;
            return;
        }

        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0)
        {
            return;
        }

        var value = KeyToHotkey(key);
        if (value is null)
        {
            return;
        }

        _editor.SetHotkey(value);
        e.Handled = true;
    }

    private void HotkeyBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        => _editor?.BeginHotkeyCapture();

    private void HotkeyBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        => _editor?.EndHotkeyCapture();

    private void ClearHotkey_Click(object sender, RoutedEventArgs e) => _editor?.ClearHotkey();

    private static string? KeyToHotkey(Key key)
    {
        var code = (int)key;
        if (code >= (int)Key.A && code <= (int)Key.Z)
        {
            return ((char)('a' + (code - (int)Key.A))).ToString();
        }

        if (code >= (int)Key.D0 && code <= (int)Key.D9)
        {
            return ((char)('0' + (code - (int)Key.D0))).ToString();
        }

        if (code >= (int)Key.NumPad0 && code <= (int)Key.NumPad9)
        {
            return ((char)('0' + (code - (int)Key.NumPad0))).ToString();
        }

        return key switch
        {
            Key.Space => " ",
            Key.OemMinus => "-",
            Key.OemPlus => "=",
            Key.OemComma => ",",
            Key.OemPeriod => ".",
            Key.OemQuestion => "/",
            Key.OemSemicolon => ";",
            Key.OemQuotes => "'",
            Key.OemOpenBrackets => "[",
            Key.OemCloseBrackets => "]",
            Key.OemPipe => "\\",
            Key.OemTilde => "`",
            _ => null,
        };
    }
}

public sealed record CueEditorTabState(
    bool HasCue,
    bool Basics,
    bool Triggers,
    bool AudioIo,
    bool AudioTime,
    bool AudioLevels,
    bool FadeCurve,
    bool FadeLevels,
    bool GroupMode,
    bool GroupPlaylist,
    bool GroupTimeline,
    string GroupTimelineHeader,
    bool Settings)
{
    public static CueEditorTabState Empty { get; } = new(
        HasCue: false,
        Basics: false,
        Triggers: false,
        AudioIo: false,
        AudioTime: false,
        AudioLevels: false,
        FadeCurve: false,
        FadeLevels: false,
        GroupMode: false,
        GroupPlaylist: false,
        GroupTimeline: false,
        GroupTimelineHeader: "Timeline",
        Settings: false);
}

#region Converters

public sealed class CueEditorEnumDisplayConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        ColorDto c => c switch
        {
            ColorDto.None => "None",
            ColorDto.Red => "Red",
            ColorDto.Orange => "Orange",
            ColorDto.Yellow => "Yellow",
            ColorDto.Green => "Green",
            ColorDto.Cyan => "Cyan",
            ColorDto.Blue => "Blue",
            ColorDto.Purple => "Purple",
            ColorDto.Pink => "Pink",
            _ => c.ToString(),
        },
        ContinueDto c => c switch
        {
            ContinueDto.DoNotContinue => "Do not continue",
            ContinueDto.AutoContinue => "Auto-continue",
            ContinueDto.AutoFollow => "Auto-follow",
            _ => c.ToString(),
        },
        CurveDto c => c switch
        {
            CurveDto.Linear => "Linear",
            CurveDto.EqualPower => "Equal power",
            CurveDto.Logarithmic => "Logarithmic",
            CurveDto.SCurve => "S-curve",
            _ => c.ToString(),
        },
        ControlActionDto c => c switch
        {
            ControlActionDto.Start => "Start",
            ControlActionDto.Stop => "Stop",
            ControlActionDto.Pause => "Pause",
            ControlActionDto.Load => "Load",
            ControlActionDto.Reset => "Reset",
            ControlActionDto.GoTo => "Go To",
            ControlActionDto.Arm => "Arm",
            ControlActionDto.Disarm => "Disarm",
            ControlActionDto.Devamp => "Devamp",
            ControlActionDto.Target => "Target",
            _ => c.ToString(),
        },
        MidiCommand c => c switch
        {
            MidiCommand.NoteOn => "Note On",
            MidiCommand.NoteOff => "Note Off",
            MidiCommand.ControlChange => "Control Change",
            MidiCommand.ProgramChange => "Program Change",
            MidiCommand.ShowControl => "MIDI Show Control",
            _ => c.ToString(),
        },
        SecondTriggerDto c => c switch
        {
            SecondTriggerDto.DoNothing => "Does nothing",
            SecondTriggerDto.Panic => "Panics",
            SecondTriggerDto.Stop => "Stops",
            SecondTriggerDto.HardStop => "Hard stops",
            SecondTriggerDto.HardStopAndRestart => "Hard stops & restarts",
            SecondTriggerDto.Devamp => "Devamps",
            SecondTriggerDto.PlayNext => "Plays next (Playlist)",
            SecondTriggerDto.PlayPrevious => "Plays previous (Playlist)",
            _ => c.ToString(),
        },
        KindDto c => c switch
        {
            KindDto.Audio => "Audio",
            KindDto.Fade => "Fade",
            KindDto.Group => "Group",
            KindDto.Wait => "Wait",
            KindDto.Control => "Control",
            KindDto.Network => "Network",
            KindDto.Midi => "MIDI",
            KindDto.Memo => "Memo",
            _ => c.ToString(),
        },
        _ => value?.ToString() ?? "",
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class CueEditorColorBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var color = value is ColorDto c
            ? c switch
            {
                ColorDto.Red => System.Windows.Media.Color.FromRgb(0xE5, 0x39, 0x35),
                ColorDto.Orange => System.Windows.Media.Color.FromRgb(0xFB, 0x8C, 0x00),
                ColorDto.Yellow => System.Windows.Media.Color.FromRgb(0xFD, 0xD8, 0x35),
                ColorDto.Green => System.Windows.Media.Color.FromRgb(0x43, 0xA0, 0x47),
                ColorDto.Cyan => System.Windows.Media.Color.FromRgb(0x00, 0xAC, 0xC1),
                ColorDto.Blue => System.Windows.Media.Color.FromRgb(0x1E, 0x88, 0xE5),
                ColorDto.Purple => System.Windows.Media.Color.FromRgb(0x8E, 0x24, 0xAA),
                ColorDto.Pink => System.Windows.Media.Color.FromRgb(0xEC, 0x40, 0x7A),
                _ => System.Windows.Media.Color.FromRgb(0xA0, 0xA0, 0xA0),
            }
            : System.Windows.Media.Colors.Gray;

        return new System.Windows.Media.SolidColorBrush(color);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class CueEditorInverseBooleanToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class CueEditorStringToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => string.IsNullOrWhiteSpace(value as string) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class CueEditorGroupModeToBooleanConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is GroupModeDto mode && parameter is string text
            && Enum.TryParse<GroupModeDto>(text, ignoreCase: true, out var expected))
        {
            return mode == expected;
        }

        return false;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is true && parameter is string text
            && Enum.TryParse<GroupModeDto>(text, ignoreCase: true, out var mode))
        {
            return mode;
        }

        return Binding.DoNothing;
    }
}

#endregion

#region Commands and small option types

internal sealed class CueEditorCommand : ICommand
{
    private readonly Action<object?> _execute;
    private readonly Func<object?, bool>? _canExecute;

    public CueEditorCommand(Action execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute is null ? null : _ => canExecute())
    {
    }

    public CueEditorCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;

    public void Execute(object? parameter) => _execute(parameter);

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

internal sealed class CueEditorChoice
{
    public CueEditorChoice(string? value, string label)
    {
        Value = value;
        Label = label;
    }

    public string? Value { get; }

    public string Label { get; }
}

internal sealed class CueEditorKindChoice
{
    public CueEditorKindChoice(KindDto kind, string label)
    {
        Kind = kind;
        Label = label;
    }

    public KindDto Kind { get; }

    public string Label { get; }
}

internal sealed class CueEditorMidiTriggerChoice
{
    public CueEditorMidiTriggerChoice(bool isControlChange, string label)
    {
        IsControlChange = isControlChange;
        Label = label;
    }

    public bool IsControlChange { get; }

    public string Label { get; }
}

#endregion

#region Cue editor view model

/// <summary>
/// Immutable-DTO edit adapter. Reads always come from the latest snapshot; every write clones
/// the current cue with <c>with</c>, hands it to <see cref="Core.UpdateCue"/> and then calls
/// <see cref="WorkspaceViewModel.Refresh"/>. No copy of the show is kept here.
/// </summary>
internal sealed class CueEditorViewModel : INotifyPropertyChanged
{

    private readonly WorkspaceViewModel _workspace;
    private readonly bool _forceReadOnly;
    private readonly string _cueId;
    private bool _detached;
    private bool _reloading;
    private bool _localReadOnly;
    private bool _hotkeyCapturing;
    private CueDto _fallback;
    private string? _lastError;
    private string? _hotkeyError;
    private string? _targetSignature;
    private string? _patchSignature;
    private string? _deviceSignature;
    private string? _childrenSignature;
    private string? _playlistSignature;
    private string? _argumentSignature;
    private string? _midiDestinationSignature;
    private string? _tabSignature;
    private int _matrixRows = -1;
    private int _matrixColumns = -1;
    private int _meterCount = -1;

    public CueEditorViewModel(WorkspaceViewModel workspace, CueDto cue, bool readOnly)
    {
        _workspace = workspace;
        _cueId = cue.Id;
        _fallback = cue;
        _forceReadOnly = readOnly;

        ColorChoices = new[]
        {
            ColorDto.None, ColorDto.Red, ColorDto.Orange, ColorDto.Yellow, ColorDto.Green,
            ColorDto.Cyan, ColorDto.Blue, ColorDto.Purple, ColorDto.Pink,
        };
        CurveChoices = new[] { CurveDto.Linear, CurveDto.EqualPower, CurveDto.Logarithmic, CurveDto.SCurve };
        ContinueChoices = new[] { ContinueDto.DoNotContinue, ContinueDto.AutoContinue, ContinueDto.AutoFollow };
        ControlActionChoices = new[]
        {
            ControlActionDto.Start, ControlActionDto.Stop, ControlActionDto.Pause, ControlActionDto.Load,
            ControlActionDto.Reset, ControlActionDto.GoTo, ControlActionDto.Arm, ControlActionDto.Disarm,
            ControlActionDto.Devamp, ControlActionDto.Target,
        };
        MidiCommandChoices = new[]
        {
            MidiCommand.NoteOn, MidiCommand.NoteOff, MidiCommand.ControlChange,
            MidiCommand.ProgramChange, MidiCommand.ShowControl,
        };
        TriggerMessageChoices = new[]
        {
            new CueEditorMidiTriggerChoice(false, "Note On"),
            new CueEditorMidiTriggerChoice(true, "Control Change"),
        };
        KindChoices = new[]
        {
            new CueEditorKindChoice(KindDto.Audio, "Audio"),
            new CueEditorKindChoice(KindDto.Fade, "Fade"),
            new CueEditorKindChoice(KindDto.Group, "Group"),
            new CueEditorKindChoice(KindDto.Wait, "Wait"),
            new CueEditorKindChoice(KindDto.Control, "Control"),
            new CueEditorKindChoice(KindDto.Network, "Network"),
            new CueEditorKindChoice(KindDto.Midi, "MIDI"),
            new CueEditorKindChoice(KindDto.Memo, "Memo"),
        };
        AddChildKind = KindChoices[0];

        PreviewCommand = new CueEditorCommand(ExecutePreview);
        ChooseAudioCommand = new CueEditorCommand(ChooseAudio);
        ClearAudioCommand = new CueEditorCommand(ClearAudio);
        RevealAudioCommand = new CueEditorCommand(RevealAudio);
        RefreshDevicesCommand = new CueEditorCommand(RefreshDevices);
        CenterPanCommand = new CueEditorCommand(() => Pan = 0);
        ResetTimingCommand = new CueEditorCommand(ResetTiming);
        MatrixSilentCommand = new CueEditorCommand(() => SetMatrix(MatrixSilent));
        MatrixDiagonalCommand = new CueEditorCommand(() => SetMatrix(MatrixDiagonal));
        ResetPlaylistCommand = new CueEditorCommand(ResetPlaylist);
        AddChildCommand = new CueEditorCommand(() => AddChild(AddChildKind.Kind));
        AddIntegerArgumentCommand = new CueEditorCommand(() => AddArgument("int"));
        AddFloatArgumentCommand = new CueEditorCommand(() => AddArgument("float"));
        AddTextArgumentCommand = new CueEditorCommand(() => AddArgument("text"));
        AddBooleanArgumentCommand = new CueEditorCommand(() => AddArgument("bool"));

        _workspace.PropertyChanged += Workspace_PropertyChanged;
        Reload();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public event EventHandler? TabsChanged;

    #region Identity / header

    internal string CueId => _cueId;

    internal KindDto Kind => Current?.Kind ?? _fallback.Kind;

    public GroupModeDto GroupMode
    {
        get => Current?.GroupMode ?? _fallback.GroupMode;
        set
        {
            if (Blocked(nameof(GroupMode)))
            {
                return;
            }

            Apply(c => c with
            {
                GroupMode = value,
                SecondTriggerAction = value != GroupModeDto.Playlist
                    && c.SecondTriggerAction is SecondTriggerDto.PlayNext or SecondTriggerDto.PlayPrevious
                        ? SecondTriggerDto.DoNothing
                        : c.SecondTriggerAction,
            });
        }
    }

    public string KindTitle => Kind switch
    {
        KindDto.Audio => "Audio",
        KindDto.Fade => "Fade",
        KindDto.Group => "Group",
        KindDto.Wait => "Wait",
        KindDto.Control => "Control",
        KindDto.Network => "Network",
        KindDto.Midi => "MIDI",
        KindDto.Memo => "Memo",
        _ => "Cue",
    };

    public bool IsReadOnly
    {
        get => _forceReadOnly || _localReadOnly || _workspace.ShowMode;
        set
        {
            if (_localReadOnly == value)
            {
                return;
            }

            _localReadOnly = value;
            OnPropertyChanged(nameof(IsReadOnly));
            OnPropertyChanged(nameof(CanEdit));
        }
    }

    public bool CanEdit => !IsReadOnly;

    public IReadOnlyList<ColorDto> ColorChoices { get; }

    public IReadOnlyList<ContinueDto> ContinueChoices { get; }

    public string? LastError
    {
        get => _lastError;
        private set
        {
            if (_lastError == value)
            {
                return;
            }

            _lastError = value;
            OnPropertyChanged(nameof(LastError));
        }
    }

    public string BrokenMessage
    {
        get
        {
            var cue = Current;
            if (cue is null || !cue.Broken)
            {
                return "";
            }

            return cue.Kind switch
            {
                KindDto.Audio => "No audio file",
                KindDto.Group => "A child cue is broken",
                _ => "Check target",
            };
        }
    }

    public string WarningsText => Current is null
        ? ""
        : string.Join(" · ", (Current.Warnings ?? Array.Empty<string>()).Where(w => !string.IsNullOrWhiteSpace(w)));

    public bool ShowsPreviewButton => Kind is KindDto.Audio or KindDto.Fade or KindDto.Network or KindDto.Midi;

    public bool CanPreview
    {
        get
        {
            var cue = Current;
            if (cue is null)
            {
                return false;
            }

            var snapshot = _workspace.Snapshot;
            var running = snapshot?.Running?.Any(r => r.CueId == cue.Id) == true;
            var armed = snapshot?.ArmOverrides is not null
                && snapshot.ArmOverrides.TryGetValue(cue.Id, out var overrideArmed)
                    ? overrideArmed
                    : cue.Armed;
            return running || (armed && !cue.Broken && snapshot?.Panicking != true);
        }
    }

    public string PreviewLabel
    {
        get
        {
            var cue = Current;
            if (cue is null)
            {
                return "Preview";
            }

            var running = _workspace.Snapshot?.Running?.FirstOrDefault(r => r.CueId == cue.Id);
            if (running is not null)
            {
                return running.Audition ? "Stop Audition" : "Stop";
            }

            return cue.Kind switch
            {
                KindDto.Audio => "Audition",
                KindDto.Network or KindDto.Midi => "Send Message",
                _ => "Preview",
            };
        }
    }

    public string ArmOverrideText
    {
        get
        {
            if (_workspace.Snapshot?.ArmOverrides is not null
                && _workspace.Snapshot.ArmOverrides.TryGetValue(_cueId, out var armed))
            {
                return armed ? "Armed by cue" : "Disarmed by cue";
            }

            return "";
        }
    }

    #endregion

    #region Basics

    public string Number
    {
        get => Current?.Number ?? "";
        set
        {
            if (Blocked(nameof(Number)))
            {
                return;
            }

            var trimmed = value ?? "";
            Apply(c => c with { Number = trimmed });
        }
    }

    public string Name
    {
        get => Current?.Name ?? "";
        set
        {
            if (Blocked(nameof(Name)))
            {
                return;
            }

            var trimmed = value ?? "";
            Apply(c => c with { Name = trimmed });
        }
    }

    public string Notes
    {
        get => Current?.Notes ?? "";
        set
        {
            if (Blocked(nameof(Notes)))
            {
                return;
            }

            var text = value ?? "";
            Apply(c => c with { Notes = text });
        }
    }

    public ColorDto Color
    {
        get => Current?.Color ?? ColorDto.None;
        set
        {
            if (Blocked(nameof(Color)))
            {
                return;
            }

            Apply(c => c with { Color = value });
        }
    }

    public bool Flagged
    {
        get => Current?.Flagged ?? false;
        set
        {
            if (Blocked(nameof(Flagged)))
            {
                return;
            }

            Apply(c => c with { Flagged = value });
        }
    }

    public bool Armed
    {
        get => Current?.Armed ?? true;
        set
        {
            if (Blocked(nameof(Armed)))
            {
                return;
            }

            Apply(c => c with { Armed = value });
        }
    }

    public bool AutoLoad
    {
        get => Current?.AutoLoad ?? false;
        set
        {
            if (Blocked(nameof(AutoLoad)))
            {
                return;
            }

            Apply(c => c with { AutoLoad = value });
        }
    }

    public bool SkipIfDisarmed
    {
        get => Current?.SkipIfDisarmed ?? false;
        set
        {
            if (Blocked(nameof(SkipIfDisarmed)))
            {
                return;
            }

            Apply(c => c with { SkipIfDisarmed = value });
        }
    }

    public ContinueDto ContinueMode
    {
        get => Current?.ContinueMode ?? ContinueDto.DoNotContinue;
        set
        {
            if (Blocked(nameof(ContinueMode)))
            {
                return;
            }

            Apply(c => c with { ContinueMode = value });
        }
    }

    public bool SequenceLocked => Current is not null && ComputeSequenceLocked(Current);

    public bool CanEditPostWait => ContinueMode == ContinueDto.AutoContinue && !SequenceLocked;

    public bool CanEditContinue => !SequenceLocked;

    public string PreWaitText
    {
        get => FormatTime(Current?.PreWaitSecs ?? 0);
        set
        {
            if (Blocked(nameof(PreWaitText)))
            {
                return;
            }

            if (TryParseTime(value, out var seconds))
            {
                Apply(c => c with { PreWaitSecs = Math.Max(0, seconds) });
            }
            else
            {
                OnPropertyChanged(nameof(PreWaitText));
            }
        }
    }

    public string PostWaitText
    {
        get => FormatTime(Current?.PostWaitSecs ?? 0);
        set
        {
            if (Blocked(nameof(PostWaitText)))
            {
                return;
            }

            if (TryParseTime(value, out var seconds))
            {
                Apply(c => c with { PostWaitSecs = Math.Max(0, seconds) });
            }
            else
            {
                OnPropertyChanged(nameof(PostWaitText));
            }
        }
    }

    public bool EditableDuration => Kind is KindDto.Wait or KindDto.Fade;

    public string DurationText
    {
        get => FormatTime(Current?.DurationSecs ?? 0);
        set
        {
            if (Blocked(nameof(DurationText)))
            {
                return;
            }

            if (TryParseTime(value, out var seconds))
            {
                Apply(c => c with { DurationSecs = Math.Max(0, seconds) });
            }
            else
            {
                OnPropertyChanged(nameof(DurationText));
            }
        }
    }

    public string DurationDisplay
    {
        get
        {
            var cue = Current;
            if (cue is null)
            {
                return "-";
            }

            if (cue.Looping)
            {
                return "∞";
            }

            if (cue.Kind is KindDto.Wait or KindDto.Fade)
            {
                return FormatTime(cue.DurationSecs);
            }

            var seconds = _workspace.Duration(cue);
            return seconds > 0 ? FormatTime(seconds) : "-";
        }
    }

    public ObservableCollection<CueEditorChoice> TargetChoices { get; } = new();

    public bool UsesTarget => Kind is KindDto.Control or KindDto.Fade;

    public CueEditorChoice? SelectedTarget
    {
        get
        {
            var id = Current?.TargetCueId;
            return TargetChoices.FirstOrDefault(choice => choice.Value == id)
                ?? TargetChoices.FirstOrDefault();
        }
        set
        {
            if (Blocked(nameof(SelectedTarget)) || value is null)
            {
                return;
            }

            if (value.Value == Current?.TargetCueId)
            {
                return;
            }

            Apply(c => c with { TargetCueId = value.Value });
        }
    }

    #endregion

    #region Triggers

    public string HotkeyDisplay
    {
        get
        {
            if (_hotkeyCapturing)
            {
                return "Press a key…";
            }

            var hotkey = Current?.Hotkey;
            return string.IsNullOrEmpty(hotkey) ? "Record Key" : hotkey;
        }
    }

    public string? HotkeyError
    {
        get => _hotkeyError;
        private set
        {
            if (_hotkeyError == value)
            {
                return;
            }

            _hotkeyError = value;
            OnPropertyChanged(nameof(HotkeyError));
        }
    }

    public void BeginHotkeyCapture()
    {
        _hotkeyCapturing = true;
        OnPropertyChanged(nameof(HotkeyDisplay));
    }

    public void EndHotkeyCapture()
    {
        _hotkeyCapturing = false;
        OnPropertyChanged(nameof(HotkeyDisplay));
    }

    public void SetHotkey(string key)
    {
        if (IsReadOnly)
        {
            return;
        }

        key = key.ToLowerInvariant();
        if (key is " " or "\u001b" or "\t")
        {
            HotkeyError = "Space, Escape and Tab are reserved.";
            return;
        }

        var cues = _workspace.Snapshot?.Cues ?? Array.Empty<CueDto>();
        if (cues.Any(cue => cue.Id != _cueId
                            && string.Equals(cue.Hotkey, key, StringComparison.OrdinalIgnoreCase)))
        {
            HotkeyError = "That key is already assigned to another cue.";
            return;
        }

        HotkeyError = null;
        Apply(c => c with { Hotkey = key });
    }

    public void ClearHotkey()
    {
        if (IsReadOnly)
        {
            return;
        }

        HotkeyError = null;
        Apply(c => c with { Hotkey = null });
    }

    public string OscTriggerText
    {
        get => Current?.OscTrigger ?? "";
        set
        {
            if (Blocked(nameof(OscTriggerText)))
            {
                return;
            }

            var text = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            Apply(c => c with { OscTrigger = text });
        }
    }

    public bool OscListenEnabled
    {
        get => _workspace.Snapshot?.OscEnabled == true;
        set
        {
            if (Blocked(nameof(OscListenEnabled)))
            {
                return;
            }

            try
            {
                _workspace.SetOscEnabled(value);
            }
            catch
            {
                // The core reports configuration failures through the snapshot.
            }

            Reload();
        }
    }

    public string OscListenLabel
    {
        get
        {
            var port = _workspace.Snapshot?.OscListenPort ?? 0;
            return $"Listen for OSC on 127.0.0.1:{port}";
        }
    }

    public bool HasMidiTrigger
    {
        get => Current?.MidiTrigger is not null;
        set
        {
            if (Blocked(nameof(HasMidiTrigger)))
            {
                return;
            }

            Apply(c => c with { MidiTrigger = value ? c.MidiTrigger ?? (byte)60 : null });
        }
    }

    public int MidiTriggerNumber
    {
        get => Current?.MidiTrigger is byte number ? number : 60;
        set
        {
            if (Blocked(nameof(MidiTriggerNumber)))
            {
                return;
            }

            Apply(c => c with { MidiTrigger = (byte)Math.Clamp(value, 0, 127) });
        }
    }

    public int TriggerChannel
    {
        get => Current?.TriggerChannel ?? 1;
        set
        {
            if (Blocked(nameof(TriggerChannel)))
            {
                return;
            }

            Apply(c => c with { TriggerChannel = (byte)Math.Clamp(value, 1, 16) });
        }
    }

    public bool TriggerCc
    {
        get => Current?.TriggerCc ?? false;
        set
        {
            if (Blocked(nameof(TriggerCc)))
            {
                return;
            }

            Apply(c => c with { TriggerCc = value });
        }
    }

    public IReadOnlyList<CueEditorMidiTriggerChoice> TriggerMessageChoices { get; }

    public CueEditorMidiTriggerChoice? TriggerMessage
    {
        get => TriggerMessageChoices.FirstOrDefault(choice => choice.IsControlChange == TriggerCc);
        set
        {
            if (Blocked(nameof(TriggerMessage)) || value is null)
            {
                return;
            }

            TriggerCc = value.IsControlChange;
        }
    }

    public ObservableCollection<SecondTriggerDto> SecondTriggerChoices { get; } = new();

    public SecondTriggerDto SecondTriggerAction
    {
        get => Current?.SecondTriggerAction ?? SecondTriggerDto.DoNothing;
        set
        {
            if (Blocked(nameof(SecondTriggerAction)))
            {
                return;
            }

            Apply(c => c with { SecondTriggerAction = value });
        }
    }

    public bool SecondTriggerOnRelease
    {
        get => Current?.SecondTriggerOnRelease ?? false;
        set
        {
            if (Blocked(nameof(SecondTriggerOnRelease)))
            {
                return;
            }

            Apply(c => c with { SecondTriggerOnRelease = value });
        }
    }

    #endregion

    #region Audio I/O

    public string? FilePath => Current?.FilePath;

    public bool HasFile => !string.IsNullOrWhiteSpace(FilePath);

    public string FilePathDisplay
    {
        get
        {
            var path = FilePath;
            if (string.IsNullOrWhiteSpace(path))
            {
                return "Choose Audio…";
            }

            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return !string.IsNullOrEmpty(home) && path.StartsWith(home, StringComparison.OrdinalIgnoreCase)
                ? "~" + path[home.Length..]
                : path;
        }
    }

    public ObservableCollection<CueEditorChoice> AudioPatchChoices { get; } = new();

    public CueEditorChoice? SelectedAudioPatch
    {
        get
        {
            var id = Current?.AudioPatchId;
            return AudioPatchChoices.FirstOrDefault(choice => choice.Value == id)
                ?? AudioPatchChoices.FirstOrDefault();
        }
        set
        {
            if (Blocked(nameof(SelectedAudioPatch)) || value is null)
            {
                return;
            }

            if (value.Value == Current?.AudioPatchId)
            {
                return;
            }

            Apply(c => c with { AudioPatchId = value.Value });
        }
    }

    public string AudioPatchDetail
    {
        get
        {
            var id = Current?.AudioPatchId;
            if (id is null)
            {
                return "";
            }

            var patch = _workspace.Snapshot?.AudioPatches?.FirstOrDefault(p => p.Id == id);
            if (patch is null)
            {
                return "The selected patch is missing.";
            }

            var device = string.IsNullOrWhiteSpace(patch.DeviceName) ? "System default output" : patch.DeviceName;
            var routing = patch.ChannelRouting is { Length: > 0 }
                ? string.Join(", ", patch.ChannelRouting)
                : "default";
            return $"{device} · Routing: {routing} · {patch.Channels} out";
        }
    }

    public ObservableCollection<CueEditorChoice> DeviceChoices { get; } = new();

    public CueEditorChoice? SelectedDevice
    {
        get
        {
            var uid = Current?.DeviceUid;
            return DeviceChoices.FirstOrDefault(choice => choice.Value == uid)
                ?? DeviceChoices.FirstOrDefault();
        }
        set
        {
            if (Blocked(nameof(SelectedDevice)) || value is null)
            {
                return;
            }

            if (value.Value == Current?.DeviceUid)
            {
                return;
            }

            Apply(c => c with { DeviceUid = value.Value });
        }
    }

    #endregion

    #region Time & loops

    public double WaveformStart
    {
        get => Current?.StartSecs ?? 0;
        set
        {
            if (Blocked(nameof(WaveformStart)))
            {
                return;
            }

            Apply(c => c with { StartSecs = Math.Max(0, value) });
        }
    }

    public double WaveformEnd
    {
        get => Current?.EndSecs ?? 0;
        set
        {
            if (Blocked(nameof(WaveformEnd)))
            {
                return;
            }

            Apply(c => c with
            {
                EndSecs = value > 0.001 ? Math.Max(value, c.StartSecs + 0.001) : null,
            });
        }
    }

    public string StartText
    {
        get => FormatTime(Current?.StartSecs ?? 0);
        set
        {
            if (Blocked(nameof(StartText)))
            {
                return;
            }

            if (!TryParseTime(value, out var seconds))
            {
                OnPropertyChanged(nameof(StartText));
                return;
            }

            seconds = Math.Max(0, seconds);
            Apply(c => c with
            {
                StartSecs = seconds,
                EndSecs = c.EndSecs is double end && end <= seconds ? seconds + 0.001 : c.EndSecs,
            });
        }
    }

    public bool HasEnd
    {
        get => Current?.EndSecs is not null;
        set
        {
            if (Blocked(nameof(HasEnd)))
            {
                return;
            }

            Apply(c => c with { EndSecs = value ? c.EndSecs ?? c.StartSecs + 1 : null });
        }
    }

    public string EndText
    {
        get => Current?.EndSecs is double end ? FormatTime(end) : "";
        set
        {
            if (Blocked(nameof(EndText)))
            {
                return;
            }

            if (!TryParseTime(value, out var seconds))
            {
                OnPropertyChanged(nameof(EndText));
                return;
            }

            Apply(c => c with { EndSecs = Math.Max(c.StartSecs + 0.001, seconds) });
        }
    }

    public bool Looping
    {
        get => Current?.Looping ?? false;
        set
        {
            if (Blocked(nameof(Looping)))
            {
                return;
            }

            Apply(c => c with { Looping = value });
        }
    }

    public bool CanEditPlayCount => !Looping;

    public int PlayCount
    {
        get => (int)(Current?.Repeats ?? 0) + 1;
        set
        {
            if (Blocked(nameof(PlayCount)))
            {
                return;
            }

            var repeats = (ushort)Math.Clamp(value - 1, 0, 998);
            Apply(c => c with { Repeats = repeats });
        }
    }

    public double Rate
    {
        get => Current?.Rate ?? 1.0;
        set
        {
            if (Blocked(nameof(Rate)))
            {
                return;
            }

            Apply(c => c with { Rate = Math.Clamp(value, 0.5, 2.0) });
        }
    }

    public string RateDisplay => $"{Rate:0.00}×";

    public bool PreservePitch
    {
        get => Current?.PreservePitch ?? false;
        set
        {
            if (Blocked(nameof(PreservePitch)))
            {
                return;
            }

            Apply(c => c with { PreservePitch = value });
        }
    }

    public bool IntegratedFade
    {
        get => Current?.IntegratedFade ?? false;
        set
        {
            if (Blocked(nameof(IntegratedFade)))
            {
                return;
            }

            Apply(c => c with { IntegratedFade = value });
        }
    }

    public CurveDto IntegratedFadeCurve
    {
        get => Current?.IntegratedFadeCurve ?? CurveDto.Linear;
        set
        {
            if (Blocked(nameof(IntegratedFadeCurve)))
            {
                return;
            }

            Apply(c => c with { IntegratedFadeCurve = value });
        }
    }

    public bool IntegratedFadeLocked
    {
        get => Current?.IntegratedFadeLocked ?? false;
        set
        {
            if (Blocked(nameof(IntegratedFadeLocked)))
            {
                return;
            }

            Apply(c => c with { IntegratedFadeLocked = value });
        }
    }

    public IReadOnlyList<CurveDto> CurveChoices { get; }

    private void ResetTiming()
    {
        Apply(c => c with
        {
            StartSecs = 0,
            EndSecs = null,
            Rate = 1,
            Repeats = 0,
            Looping = false,
        });
    }

    #endregion

    #region Levels

    public double MasterLevel
    {
        get => Current?.MasterDb ?? 0;
        set
        {
            if (Blocked(nameof(MasterLevel)))
            {
                return;
            }

            Apply(c => c with { MasterDb = (float)Math.Clamp(value, -60, 0) });
        }
    }

    public string MasterLevelText => $"{MasterLevel:0.0} dB";

    public double Pan
    {
        get => Current?.Pan ?? 0;
        set
        {
            if (Blocked(nameof(Pan)))
            {
                return;
            }

            Apply(c => c with { Pan = (float)Math.Clamp(value, -1, 1) });
        }
    }

    public string PanText
    {
        get
        {
            var pan = Pan;
            return Math.Abs(pan) < 0.005
                ? "C"
                : pan < 0
                    ? $"L {Math.Abs(pan) * 100:0}"
                    : $"R {pan * 100:0}";
        }
    }

    public ObservableCollection<CueEditorLevelRow> LevelRows { get; } = new();

    public ObservableCollection<string> OutputHeaders { get; } = new();

    public bool HasLevelMatrix => Current?.LevelMatrix is { Length: > 0 };

    public int ActiveRouteCount => Current?.LevelMatrix is null
        ? 0
        : Current.LevelMatrix.Sum(row => row.Count(gain => gain > -60));

    public int TotalRouteCount => Current?.LevelMatrix is null
        ? 0
        : Current.LevelMatrix.Sum(row => row.Length);

    public ObservableCollection<CueEditorMeter> Meters { get; } = new();

    public bool HasMeters => Meters.Count > 0;

    internal void SetMatrixCell(int row, int column, float db)
    {
        Apply(c =>
        {
            var matrix = CloneMatrix(c.LevelMatrix);
            if (row >= 0 && row < matrix.Length && column >= 0 && column < matrix[row].Length)
            {
                matrix[row][column] = db;
            }

            return c with { LevelMatrix = matrix };
        });
    }

    private void SetMatrix(Func<float[][], float[][]> transform)
    {
        Apply(c => c with { LevelMatrix = transform(CloneMatrix(c.LevelMatrix)) });
    }

    private static float[][] MatrixSilent(float[][] matrix)
        => matrix.Select(row => row.Select(_ => -96f).ToArray()).ToArray();

    private static float[][] MatrixDiagonal(float[][] matrix)
        => matrix.Select((row, index) => row.Select((_, column) => row.Length == 0
                ? -96f
                : (index == column ? 0f : -96f)).ToArray()).ToArray();

    private static float[][] CloneMatrix(float[][]? matrix)
    {
        if (matrix is null)
        {
            return Array.Empty<float[]>();
        }

        var copy = new float[matrix.Length][];
        for (var i = 0; i < matrix.Length; i++)
        {
            copy[i] = (float[])matrix[i].Clone();
        }

        return copy;
    }

    #endregion

    #region Fade

    public bool Relative
    {
        get => Current?.Relative ?? false;
        set
        {
            if (Blocked(nameof(Relative)))
            {
                return;
            }

            Apply(c => c with
            {
                Relative = value,
                FadeToDb = value ? c.FadeToDb : Math.Min(c.FadeToDb, 0),
            });
        }
    }

    public double FadeCeiling => Relative ? 60 : 0;

    public double FadeToDb
    {
        get => Current?.FadeToDb ?? 0;
        set
        {
            if (Blocked(nameof(FadeToDb)))
            {
                return;
            }

            Apply(c => c with { FadeToDb = (float)Math.Clamp(value, -60, Relative ? 60 : 0) });
        }
    }

    public string FadeLevelText => $"{FadeToDb:0.0} dB";

    public bool StopTargetWhenDone
    {
        get => Current?.StopTargetWhenDone ?? false;
        set
        {
            if (Blocked(nameof(StopTargetWhenDone)))
            {
                return;
            }

            Apply(c => c with { StopTargetWhenDone = value });
        }
    }

    public CurveDto Curve
    {
        get => Current?.Curve ?? CurveDto.Linear;
        set
        {
            if (Blocked(nameof(Curve)))
            {
                return;
            }

            Apply(c => c with { Curve = value });
        }
    }

    #endregion

    #region Group

    public bool IsPlaylistGroup => Kind == KindDto.Group && GroupMode == GroupModeDto.Playlist;

    public bool IsTimelineGroup => Kind == KindDto.Group && GroupMode == GroupModeDto.Timeline;

    public bool IsOtherGroup => Kind == KindDto.Group
        && GroupMode is not (GroupModeDto.Timeline or GroupModeDto.Playlist);

    public bool Shuffle
    {
        get => Current?.Shuffle ?? false;
        set
        {
            if (Blocked(nameof(Shuffle)))
            {
                return;
            }

            Apply(c => c with { Shuffle = value });
        }
    }

    public bool LoopPlaylist
    {
        get => Current?.LoopPlaylist ?? false;
        set
        {
            if (Blocked(nameof(LoopPlaylist)))
            {
                return;
            }

            Apply(c => c with { LoopPlaylist = value });
        }
    }

    public bool Crossfade
    {
        get => Current?.Crossfade ?? false;
        set
        {
            if (Blocked(nameof(Crossfade)))
            {
                return;
            }

            Apply(c => c with { Crossfade = value });
        }
    }

    public string CrossfadeText
    {
        get => FormatTime(Current?.CrossfadeSecs ?? 3);
        set
        {
            if (Blocked(nameof(CrossfadeText)))
            {
                return;
            }

            if (TryParseTime(value, out var seconds))
            {
                Apply(c => c with { CrossfadeSecs = Math.Max(0, seconds) });
            }
            else
            {
                OnPropertyChanged(nameof(CrossfadeText));
            }
        }
    }

    public CurveDto CrossfadeFadeOutCurve
    {
        get => Current?.CrossfadeFadeOutCurve ?? CurveDto.SCurve;
        set
        {
            if (Blocked(nameof(CrossfadeFadeOutCurve)))
            {
                return;
            }

            Apply(c => c with { CrossfadeFadeOutCurve = value });
        }
    }

    public CurveDto CrossfadeFadeInCurve
    {
        get => Current?.CrossfadeFadeInCurve ?? CurveDto.SCurve;
        set
        {
            if (Blocked(nameof(CrossfadeFadeInCurve)))
            {
                return;
            }

            Apply(c => c with { CrossfadeFadeInCurve = value });
        }
    }

    public string CrossfadeWarning
    {
        get
        {
            var cue = Current;
            if (cue is null || !cue.Crossfade || cue.CrossfadeSecs <= 0)
            {
                return "";
            }

            var cues = _workspace.Snapshot?.Cues ?? Array.Empty<CueDto>();
            var tooShort = cues
                .Where(child => child.ParentId == cue.Id)
                .Select(child => new { Cue = child, Duration = _workspace.Duration(child) })
                .Where(item => item.Duration > 0 && item.Duration < cue.CrossfadeSecs)
                .ToList();
            if (tooShort.Count == 0)
            {
                return "";
            }

            var lines = tooShort.Select(item =>
                $"{item.Cue.Number} {DisplayName(item.Cue)} lasts {FormatTime(item.Duration)}.");
            return "The crossfade is longer than some children.\n" + string.Join("\n", lines);
        }
    }

    public bool HasCrossfadeWarning => !string.IsNullOrWhiteSpace(CrossfadeWarning);

    public ObservableCollection<CueEditorPlaylistOrderItem> PlaylistOrder { get; } = new();

    public bool HasPlaylistOrder => PlaylistOrder.Count > 0;

    public ObservableCollection<CueEditorGroupChild> GroupChildren { get; } = new();

    public string GroupChildrenHelp => GroupMode switch
    {
        GroupModeDto.Timeline => "Each child starts at the group's start plus its own Pre-Wait. Timeline children ignore Continue and Post-Wait.",
        GroupModeDto.Playlist => "Children play in list order. Playlist children ignore Continue and Post-Wait.",
        GroupModeDto.StartFirstAndEnter => "Starts the first child, then enters the group so you can GO through the remaining children.",
        GroupModeDto.StartFirstAndGoToNext => "Starts the first child, then moves the playhead to the next cue.",
        GroupModeDto.Random => "Starts each armed child once in random order before repeating.",
        _ => "",
    };

    public IReadOnlyList<CueEditorKindChoice> KindChoices { get; }

    public CueEditorKindChoice AddChildKind { get; set; }

    public double TimelineWidth { get; private set; } = 360;

    public double TimelineHeight { get; private set; } = 60;

    private void ResetPlaylist()
    {
        Apply(c => c with
        {
            Shuffle = false,
            LoopPlaylist = false,
            Crossfade = false,
            CrossfadeSecs = 3,
            CrossfadeFadeOutCurve = CurveDto.SCurve,
            CrossfadeFadeInCurve = CurveDto.SCurve,
        });
    }

    #endregion

    #region Control / Network / MIDI

    public IReadOnlyList<ControlActionDto> ControlActionChoices { get; }

    public ControlActionDto ControlAction
    {
        get => Current?.ControlAction ?? ControlActionDto.Start;
        set
        {
            if (Blocked(nameof(ControlAction)))
            {
                return;
            }

            Apply(c => c with { ControlAction = value });
        }
    }

    public bool IsLoadAction => Kind == KindDto.Control && ControlAction == ControlActionDto.Load;

    public bool IsTargetAction => Kind == KindDto.Control && ControlAction == ControlActionDto.Target;

    public string LoadTimeText
    {
        get => FormatTime(Current?.LoadTime ?? 0);
        set
        {
            if (Blocked(nameof(LoadTimeText)))
            {
                return;
            }

            if (TryParseTime(value, out var seconds))
            {
                Apply(c => c with { LoadTime = Math.Max(0, seconds) });
            }
            else
            {
                OnPropertyChanged(nameof(LoadTimeText));
            }
        }
    }

    public string AssignedNumber
    {
        get => Current?.AssignedNumber ?? "";
        set
        {
            if (Blocked(nameof(AssignedNumber)))
            {
                return;
            }

            var text = value ?? "";
            Apply(c => c with { AssignedNumber = text });
        }
    }

    public bool IsControlPanel => Kind == KindDto.Control;

    public bool IsNetworkPanel => Kind == KindDto.Network;

    public bool IsMidiPanel => Kind == KindDto.Midi;

    public string OscHost
    {
        get => Current?.OscHost ?? "127.0.0.1";
        set
        {
            if (Blocked(nameof(OscHost)))
            {
                return;
            }

            var text = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            Apply(c => c with
            {
                OscHost = text,
                OscPort = text is null ? c.OscPort : (c.OscPort == 0 ? (ushort)8000 : c.OscPort),
            });
        }
    }

    public int OscPort
    {
        get => Current?.OscPort ?? 8000;
        set
        {
            if (Blocked(nameof(OscPort)))
            {
                return;
            }

            Apply(c => c with
            {
                OscPort = (ushort)Math.Clamp(value, 1, 65535),
                OscHost = c.OscHost ?? "127.0.0.1",
            });
        }
    }

    public string OscAddress
    {
        get => Current?.OscAddress ?? "";
        set
        {
            if (Blocked(nameof(OscAddress)))
            {
                return;
            }

            var text = value ?? "";
            Apply(c => c with { OscAddress = text });
        }
    }

    public ObservableCollection<CueEditorOscArgument> OscArguments { get; } = new();

    public ObservableCollection<CueEditorChoice> MidiDestinationChoices { get; } = new();

    public CueEditorChoice? SelectedMidiDestination
    {
        get
        {
            var destination = Current?.MidiDestination;
            return MidiDestinationChoices.FirstOrDefault(choice => choice.Value == destination)
                ?? MidiDestinationChoices.FirstOrDefault();
        }
        set
        {
            if (Blocked(nameof(SelectedMidiDestination)) || value is null)
            {
                return;
            }

            if (value.Value == Current?.MidiDestination)
            {
                return;
            }

            Apply(c => c with { MidiDestination = value.Value });
        }
    }

    public IReadOnlyList<MidiCommand> MidiCommandChoices { get; }

    public MidiCommand MidiCommandKind
    {
        get => Current?.MidiCommand ?? MidiCommand.NoteOn;
        set
        {
            if (Blocked(nameof(MidiCommandKind)))
            {
                return;
            }

            Apply(c => c with { MidiCommand = value });
        }
    }

    public bool IsShowControl => MidiCommandKind == MidiCommand.ShowControl;

    public bool IsProgramChange => MidiCommandKind == MidiCommand.ProgramChange;

    public bool ShowsChannel => !IsShowControl;

    public bool ShowsDataBytes => !IsShowControl && !IsProgramChange;

    public string ByteOneLabel => MidiCommandKind switch
    {
        MidiCommand.ControlChange => "Controller",
        MidiCommand.ProgramChange => "Program",
        MidiCommand.ShowControl => "Command format",
        _ => "Note",
    };

    public string ByteTwoLabel => MidiCommandKind switch
    {
        MidiCommand.ControlChange => "Value",
        MidiCommand.ShowControl => "Command",
        _ => "Velocity",
    };

    public int MidiChannel
    {
        get => Current?.Channel ?? 1;
        set
        {
            if (Blocked(nameof(MidiChannel)))
            {
                return;
            }

            Apply(c => c with { Channel = (byte)Math.Clamp(value, 1, 16) });
        }
    }

    public int MidiDeviceId
    {
        get => Current?.Channel ?? 1;
        set
        {
            if (Blocked(nameof(MidiDeviceId)))
            {
                return;
            }

            Apply(c => c with { Channel = (byte)Math.Clamp(value, 0, 127) });
        }
    }

    public int MidiByteOne
    {
        get => Current?.ByteOne ?? 0;
        set
        {
            if (Blocked(nameof(MidiByteOne)))
            {
                return;
            }

            Apply(c => c with { ByteOne = (byte)Math.Clamp(value, 0, 127) });
        }
    }

    public int MidiByteTwo
    {
        get => Current?.ByteTwo ?? 0;
        set
        {
            if (Blocked(nameof(MidiByteTwo)))
            {
                return;
            }

            Apply(c => c with { ByteTwo = (byte)Math.Clamp(value, 0, 127) });
        }
    }

    public string MscNumber
    {
        get => Current?.MscNumber ?? "";
        set
        {
            if (Blocked(nameof(MscNumber)))
            {
                return;
            }

            var text = value ?? "";
            Apply(c => c with { MscNumber = text });
        }
    }

    #endregion

    #region Commands

    public CueEditorCommand PreviewCommand { get; }
    public CueEditorCommand ChooseAudioCommand { get; }
    public CueEditorCommand ClearAudioCommand { get; }
    public CueEditorCommand RevealAudioCommand { get; }
    public CueEditorCommand RefreshDevicesCommand { get; }
    public CueEditorCommand CenterPanCommand { get; }
    public CueEditorCommand ResetTimingCommand { get; }
    public CueEditorCommand MatrixSilentCommand { get; }
    public CueEditorCommand MatrixDiagonalCommand { get; }
    public CueEditorCommand ResetPlaylistCommand { get; }
    public CueEditorCommand AddChildCommand { get; }
    public CueEditorCommand AddIntegerArgumentCommand { get; }
    public CueEditorCommand AddFloatArgumentCommand { get; }
    public CueEditorCommand AddTextArgumentCommand { get; }
    public CueEditorCommand AddBooleanArgumentCommand { get; }

    private void ExecutePreview()
    {
        var cue = Current;
        if (cue is null)
        {
            return;
        }

        var running = _workspace.Snapshot?.Running?.FirstOrDefault(r => r.CueId == cue.Id);
        try
        {
            if (running is not null)
            {
                _workspace.StopCue(cue.Id);
            }
            else if (cue.Kind == KindDto.Audio)
            {
                _workspace.AuditionCue(cue.Id);
            }
            else
            {
                _workspace.PreviewCue(cue.Id);
            }
        }
        catch
        {
            // Core reports trigger failures through the snapshot / output error.
        }

        Reload();
    }

    private void ChooseAudio()
    {
        if (IsReadOnly)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Choose Audio",
            CheckFileExists = true,
            Filter = "Audio files|*.wav;*.mp3;*.aiff;*.aif;*.m4a;*.wma;*.flac;*.ogg|All files|*.*",
        };
        if (dialog.ShowDialog() == true)
        {
            var path = dialog.FileName;
            Apply(c => c with { FilePath = path });
        }
    }

    private void ClearAudio() => Apply(c => c with { FilePath = null });

    private void RevealAudio()
    {
        var path = FilePath;
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"")
            {
                UseShellExecute = true,
            });
        }
        catch
        {
            LastError = "Windows Explorer could not be opened for this file.";
        }
    }

    private void RefreshDevices()
    {
        _workspace.Refresh();
        Reload();
    }

    private void AddArgument(string type)
    {
        if (Blocked(nameof(OscArguments)))
        {
            return;
        }

        var cue = Current;
        if (cue is null)
        {
            return;
        }

        var arguments = (cue.Arguments ?? Array.Empty<Argument>()).ToList();
        arguments.Add(type switch
        {
            "int" => new Argument.Integer(0),
            "float" => new Argument.Float(0),
            "text" => new Argument.Text(""),
            _ => new Argument.Boolean(true),
        });
        Apply(c => c with { Arguments = arguments.ToArray() });
    }

    internal void ReplaceArgument(int index, Argument argument)
    {
        var cue = Current;
        if (IsReadOnly || cue is null)
        {
            return;
        }

        var arguments = (cue.Arguments ?? Array.Empty<Argument>()).ToArray();
        if (index < 0 || index >= arguments.Length)
        {
            return;
        }

        arguments[index] = argument;
        Apply(c => c with { Arguments = arguments });
    }

    internal void RemoveArgument(int index)
    {
        var cue = Current;
        if (IsReadOnly || cue is null)
        {
            return;
        }

        var arguments = (cue.Arguments ?? Array.Empty<Argument>()).ToList();
        if (index < 0 || index >= arguments.Count)
        {
            return;
        }

        arguments.RemoveAt(index);
        Apply(c => c with { Arguments = arguments.ToArray() });
    }

    #endregion

    #region Child and selection operations

    internal void SelectCue(string id)
    {
        _workspace.SelectCue(id);
    }

    internal void SetChildPreWait(string id, double seconds)
    {
        if (IsReadOnly)
        {
            return;
        }

        var child = FindCue(id);
        if (child is null)
        {
            return;
        }

        try
        {
            _workspace.UpdateCue(child with { PreWaitSecs = Math.Max(0, seconds) });
        }
        catch
        {
            // Keep the previous value; the next snapshot restores the display.
        }

        Reload();
    }

    internal void MoveChild(string id, int delta)
    {
        if (IsReadOnly)
        {
            return;
        }

        try
        {
            _workspace.MoveCue(id, delta);
        }
        catch
        {
            // Move failures are non-fatal; the snapshot is the source of truth.
        }

        Reload();
    }

    internal void AddChild(KindDto kind)
    {
        if (IsReadOnly)
        {
            return;
        }

        try
        {
            _workspace.Core.AddChild(_cueId, kind);
        }
        catch
        {
            LastError = "The child cue could not be added.";
        }

        _workspace.Refresh();
        Reload();
    }

    #endregion

    #region Reload / sync

    public void Detach()
    {
        if (_detached)
        {
            return;
        }

        _detached = true;
        _workspace.PropertyChanged -= Workspace_PropertyChanged;
    }

    internal void ReloadFrom(CueDto cue)
    {
        if (cue.Id != _cueId)
        {
            return;
        }

        _fallback = cue;
        Reload();
    }

    public void Reload()
    {
        if (_detached || _reloading)
        {
            return;
        }

        _reloading = true;
        try
        {
            var cue = FindCue(_cueId) ?? _fallback;
            _fallback = cue;

            SyncTargets(cue);
            SyncAudioPatches(cue);
            SyncDevices(cue);
            SyncMatrix(cue);
            SyncChildren(cue);
            SyncPlaylist(cue);
            SyncMeters();
            SyncArguments(cue);
            SyncSecondTriggers(cue);
            SyncMidiDestinations(cue);

            OnPropertyChanged(string.Empty);

            var signature = $"{cue.Kind}|{cue.GroupMode}|{cue.ControlAction}|{cue.MidiCommand}";
            if (signature != _tabSignature)
            {
                _tabSignature = signature;
                TabsChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            _reloading = false;
        }
    }

    private void Workspace_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_detached)
        {
            return;
        }

        var name = e.PropertyName;
        if (string.IsNullOrEmpty(name)
            || name == nameof(WorkspaceViewModel.Snapshot)
            || name == nameof(WorkspaceViewModel.SelectedCue)
            || name == nameof(WorkspaceViewModel.EditingCue))
        {
            Reload();
        }

        if (string.IsNullOrEmpty(name) || name == nameof(WorkspaceViewModel.ShowMode))
        {
            OnPropertyChanged(nameof(IsReadOnly));
            OnPropertyChanged(nameof(CanEdit));
        }
    }

    private void SyncTargets(CueDto cue)
    {
        var choices = new List<CueEditorChoice> { new(null, "None") };
        var cues = _workspace.Snapshot?.Cues ?? Array.Empty<CueDto>();
        foreach (var item in cues)
        {
            if (item.Id == cue.Id || IsDescendantOf(item, cue.Id, cues))
            {
                continue;
            }

            if (cue.Kind == KindDto.Fade && item.Kind is not (KindDto.Audio or KindDto.Group))
            {
                continue;
            }

            choices.Add(new CueEditorChoice(item.Id, $"{item.Number}  {DisplayName(item)}"));
        }

        var selected = cue.TargetCueId;
        if (selected is not null && choices.All(choice => choice.Value != selected))
        {
            choices.Add(new CueEditorChoice(selected, "Missing cue"));
        }

        var signature = string.Join("|", choices.Select(choice => $"{choice.Value}:{choice.Label}"))
            + "|" + selected;
        if (signature == _targetSignature)
        {
            return;
        }

        _targetSignature = signature;
        ReplaceChoices(TargetChoices, choices);
        OnPropertyChanged(nameof(SelectedTarget));
    }

    private void SyncAudioPatches(CueDto cue)
    {
        var choices = new List<CueEditorChoice> { new(null, "No patch") };
        var patches = _workspace.Snapshot?.AudioPatches ?? Array.Empty<AudioPatchDto>();
        foreach (var patch in patches)
        {
            choices.Add(new CueEditorChoice(patch.Id, $"{patch.Name} · {patch.Channels} out"));
        }

        var selected = cue.AudioPatchId;
        if (selected is not null && choices.All(choice => choice.Value != selected))
        {
            choices.Add(new CueEditorChoice(selected, "Missing patch"));
        }

        var signature = string.Join("|", choices.Select(choice => $"{choice.Value}:{choice.Label}"))
            + "|" + selected;
        if (signature == _patchSignature)
        {
            return;
        }

        _patchSignature = signature;
        ReplaceChoices(AudioPatchChoices, choices);
        OnPropertyChanged(nameof(SelectedAudioPatch));
        OnPropertyChanged(nameof(AudioPatchDetail));
    }

    private void SyncDevices(CueDto cue)
    {
        var choices = new List<CueEditorChoice>
        {
            new(null, "Use patch / system default"),
        };
        if (!string.IsNullOrWhiteSpace(cue.DeviceUid))
        {
            choices.Add(new CueEditorChoice(cue.DeviceUid, $"{cue.DeviceUid} (current)"));
        }

        var signature = string.Join("|", choices.Select(choice => choice.Value));
        if (signature == _deviceSignature)
        {
            return;
        }

        _deviceSignature = signature;
        ReplaceChoices(DeviceChoices, choices);
        OnPropertyChanged(nameof(SelectedDevice));
    }

    private void SyncMidiDestinations(CueDto cue)
    {
        var choices = new List<CueEditorChoice> { new(null, "Unpatched") };
        if (!string.IsNullOrWhiteSpace(cue.MidiDestination))
        {
            choices.Add(new CueEditorChoice(cue.MidiDestination, $"{cue.MidiDestination} (current)"));
        }

        var signature = string.Join("|", choices.Select(choice => choice.Value));
        if (signature == _midiDestinationSignature)
        {
            return;
        }

        _midiDestinationSignature = signature;
        ReplaceChoices(MidiDestinationChoices, choices);
        OnPropertyChanged(nameof(SelectedMidiDestination));
    }

    private void SyncSecondTriggers(CueDto cue)
    {
        var desired = new List<SecondTriggerDto>
        {
            SecondTriggerDto.DoNothing,
            SecondTriggerDto.Panic,
            SecondTriggerDto.Stop,
            SecondTriggerDto.HardStop,
            SecondTriggerDto.HardStopAndRestart,
            SecondTriggerDto.Devamp,
        };
        if (cue.Kind == KindDto.Group && cue.GroupMode == GroupModeDto.Playlist)
        {
            desired.Add(SecondTriggerDto.PlayNext);
            desired.Add(SecondTriggerDto.PlayPrevious);
        }

        if (SecondTriggerChoices.SequenceEqual(desired))
        {
            return;
        }

        SecondTriggerChoices.Clear();
        foreach (var item in desired)
        {
            SecondTriggerChoices.Add(item);
        }

        OnPropertyChanged(nameof(SecondTriggerAction));
    }

    private void SyncMatrix(CueDto cue)
    {
        var matrix = cue.LevelMatrix ?? Array.Empty<float[]>();
        var rows = matrix.Length;
        var columns = rows == 0 ? 0 : matrix.Max(row => row.Length);

        if (rows != _matrixRows || columns != _matrixColumns)
        {
            _matrixRows = rows;
            _matrixColumns = columns;
            LevelRows.Clear();
            OutputHeaders.Clear();
            for (var column = 0; column < columns; column++)
            {
                OutputHeaders.Add($"Out {column + 1}");
            }

            for (var row = 0; row < rows; row++)
            {
                var cells = new List<CueEditorLevelCell>();
                for (var column = 0; column < matrix[row].Length; column++)
                {
                    cells.Add(new CueEditorLevelCell(this, row, column, matrix[row][column]));
                }

                LevelRows.Add(new CueEditorLevelRow($"In {row + 1}", cells));
            }
        }
        else
        {
            for (var row = 0; row < LevelRows.Count && row < matrix.Length; row++)
            {
                var cells = LevelRows[row].Cells;
                for (var column = 0; column < cells.Count && column < matrix[row].Length; column++)
                {
                    cells[column].SetSilent(matrix[row][column]);
                }
            }
        }

        OnPropertyChanged(nameof(HasLevelMatrix));
        OnPropertyChanged(nameof(ActiveRouteCount));
        OnPropertyChanged(nameof(TotalRouteCount));
    }

    private void SyncMeters()
    {
        var levels = _workspace.Snapshot?.OutputLevels ?? Array.Empty<float>();
        if (levels.Length == 0)
        {
            if (Meters.Count > 0)
            {
                Meters.Clear();
            }

            _meterCount = 0;
            OnPropertyChanged(nameof(HasMeters));
            return;
        }

        if (levels.Length != _meterCount)
        {
            _meterCount = levels.Length;
            Meters.Clear();
            for (var i = 0; i < levels.Length; i++)
            {
                Meters.Add(new CueEditorMeter(i + 1, levels[i]));
            }
        }
        else
        {
            for (var i = 0; i < Meters.Count && i < levels.Length; i++)
            {
                Meters[i].Update(levels[i]);
            }
        }

        OnPropertyChanged(nameof(HasMeters));
    }

    private void SyncChildren(CueDto cue)
    {
        var cues = _workspace.Snapshot?.Cues ?? Array.Empty<CueDto>();
        var children = cues.Where(item => item.ParentId == cue.Id).ToList();
        var signature = string.Join("|", children.Select(child => child.Id));
        var running = new HashSet<string>(
            (_workspace.Snapshot?.Running ?? Array.Empty<RunningDto>()).Select(item => item.CueId),
            StringComparer.Ordinal);
        var fading = new HashSet<string>(
            (_workspace.Snapshot?.Running ?? Array.Empty<RunningDto>())
                .SelectMany(item => item.FadingOut ?? Array.Empty<string>()),
            StringComparer.Ordinal);

        if (signature != _childrenSignature || GroupChildren.Count != children.Count)
        {
            _childrenSignature = signature;
            GroupChildren.Clear();
            for (var index = 0; index < children.Count; index++)
            {
                GroupChildren.Add(new CueEditorGroupChild(
                    this,
                    children[index],
                    index,
                    children.Count,
                    running,
                    fading,
                    _workspace.Duration(children[index])));
            }
        }
        else
        {
            for (var index = 0; index < children.Count && index < GroupChildren.Count; index++)
            {
                GroupChildren[index].Update(
                    children[index],
                    index,
                    children.Count,
                    running,
                    fading,
                    _workspace.Duration(children[index]));
            }
        }

        var width = GroupChildren.Count == 0
            ? 360
            : GroupChildren.Max(child => child.BarLeft + child.BarWidth) + 24;
        var height = Math.Max(60, GroupChildren.Count * 26 + 10);
        if (Math.Abs(width - TimelineWidth) > 0.5)
        {
            TimelineWidth = Math.Max(360, width);
            OnPropertyChanged(nameof(TimelineWidth));
        }

        if (Math.Abs(height - TimelineHeight) > 0.5)
        {
            TimelineHeight = height;
            OnPropertyChanged(nameof(TimelineHeight));
        }

        OnPropertyChanged(nameof(GroupChildrenHelp));
        OnPropertyChanged(nameof(IsPlaylistGroup));
        OnPropertyChanged(nameof(IsTimelineGroup));
        OnPropertyChanged(nameof(IsOtherGroup));
    }

    private void SyncPlaylist(CueDto cue)
    {
        var cues = _workspace.Snapshot?.Cues ?? Array.Empty<CueDto>();
        var running = _workspace.Snapshot?.Running?.FirstOrDefault(item => item.CueId == cue.Id);
        var order = running?.PlaylistOrder is { Length: > 0 } active
            ? active
            : Array.Empty<string>();
        if (order.Length == 0
            && _workspace.Snapshot?.ShuffleOrders is not null
            && _workspace.Snapshot.ShuffleOrders.TryGetValue(cue.Id, out var cached))
        {
            order = cached;
        }
        var activeIds = new HashSet<string>(
            (_workspace.Snapshot?.Running ?? Array.Empty<RunningDto>()).Select(item => item.CueId),
            StringComparer.Ordinal);
        var fadingIds = new HashSet<string>(
            (_workspace.Snapshot?.Running ?? Array.Empty<RunningDto>())
                .SelectMany(item => item.FadingOut ?? Array.Empty<string>()),
            StringComparer.Ordinal);

        var entries = new List<CueEditorPlaylistOrderItem>();
        for (var index = 0; index < order.Length; index++)
        {
            var id = order[index];
            var child = cues.FirstOrDefault(item => item.Id == id);
            var status = fadingIds.Contains(id)
                ? "fading out"
                : running is not null && activeIds.Contains(id)
                    ? "playing"
                    : "";
            entries.Add(new CueEditorPlaylistOrderItem(
                index + 1,
                child is null ? "Missing cue" : $"{child.Number}  {DisplayName(child)}",
                status));
        }

        var signature = string.Join("|", entries.Select(entry => $"{entry.Text}:{entry.Status}"));
        if (signature == _playlistSignature)
        {
            return;
        }

        _playlistSignature = signature;
        PlaylistOrder.Clear();
        foreach (var entry in entries)
        {
            PlaylistOrder.Add(entry);
        }

        OnPropertyChanged(nameof(HasPlaylistOrder));
    }

    private void SyncArguments(CueDto cue)
    {
        var arguments = cue.Arguments ?? Array.Empty<Argument>();
        var types = string.Join("|", arguments.Select(argument => argument switch
        {
            Argument.Integer => "i",
            Argument.Float => "f",
            Argument.Text => "t",
            Argument.Boolean => "b",
            _ => "?",
        }));

        if (types != _argumentSignature || OscArguments.Count != arguments.Length)
        {
            _argumentSignature = types;
            OscArguments.Clear();
            for (var index = 0; index < arguments.Length; index++)
            {
                OscArguments.Add(new CueEditorOscArgument(this, index, arguments[index]));
            }
        }
        else
        {
            for (var index = 0; index < arguments.Length && index < OscArguments.Count; index++)
            {
                OscArguments[index].Update(arguments[index]);
            }
        }
    }

    private static void ReplaceChoices(
        ObservableCollection<CueEditorChoice> target,
        IReadOnlyList<CueEditorChoice> choices)
    {
        target.Clear();
        foreach (var choice in choices)
        {
            target.Add(choice);
        }
    }

    #endregion

    #region Helpers

    private CueDto? Current => FindCue(_cueId) ?? _fallback;

    internal CueDto? FindCue(string id)
    {
        var cues = _workspace.Snapshot?.Cues;
        if (cues is null)
        {
            return null;
        }

        for (var i = 0; i < cues.Length; i++)
        {
            if (cues[i].Id == id)
            {
                return cues[i];
            }
        }

        return null;
    }

    private bool Apply(Func<CueDto, CueDto> change)
    {
        if (IsReadOnly)
        {
            return false;
        }

        var cue = FindCue(_cueId);
        if (cue is null)
        {
            return false;
        }

        CueDto updated;
        try
        {
            updated = change(cue);
        }
        catch
        {
            return false;
        }

        if (updated.Equals(cue))
        {
            return true;
        }

        bool accepted;
        try
        {
            accepted = _workspace.UpdateCue(updated);
        }
        catch (Exception error)
        {
            LastError = error.Message;
            return false;
        }

        if (!accepted)
        {
            LastError = "Cue numbers must be non-empty and unique.";
        }
        else
        {
            LastError = null;
            _fallback = updated;
        }

        Reload();
        return accepted;
    }

    private bool Blocked(string propertyName)
    {
        if (!IsReadOnly)
        {
            return false;
        }

        OnPropertyChanged(propertyName);
        return true;
    }

    private bool ComputeSequenceLocked(CueDto cue)
    {
        var cues = _workspace.Snapshot?.Cues;
        if (cues is null)
        {
            return false;
        }

        var parentId = cue.ParentId;
        var guard = 0;
        while (parentId is not null && guard++ < 32)
        {
            var parent = cues.FirstOrDefault(item => item.Id == parentId);
            if (parent is null)
            {
                break;
            }

            if (parent.Kind == KindDto.Group
                && parent.GroupMode is GroupModeDto.Timeline or GroupModeDto.Playlist)
            {
                return true;
            }

            parentId = parent.ParentId;
        }

        return false;
    }

    private static bool IsDescendantOf(CueDto item, string ancestorId, CueDto[] cues)
    {
        var parentId = item.ParentId;
        var guard = 0;
        while (parentId is not null && guard++ < 32)
        {
            if (parentId == ancestorId)
            {
                return true;
            }

            parentId = cues.FirstOrDefault(cue => cue.Id == parentId)?.ParentId;
        }

        return false;
    }

    private static string DisplayName(CueDto cue)
        => string.IsNullOrWhiteSpace(cue.Name) ? "Untitled cue" : cue.Name;

    internal static string FormatTime(double seconds)
    {
        if (!double.IsFinite(seconds))
        {
            return "-";
        }

        var milliseconds = (long)Math.Round(Math.Max(0, seconds) * 1000);
        var minutes = milliseconds / 60_000;
        var remainder = (milliseconds % 60_000) / 1000.0;
        return $"{minutes:00}:{remainder:00.000}";
    }

    internal static bool TryParseTime(string? text, out double seconds)
    {
        seconds = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var parts = text.Trim().Replace(',', '.').Split(':');
        if (parts.Length is < 1 or > 3)
        {
            return false;
        }

        var result = 0.0;
        foreach (var part in parts)
        {
            if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                || value < 0
                || !double.IsFinite(value))
            {
                return false;
            }

            result = result * 60 + value;
        }

        seconds = result;
        return double.IsFinite(result);
    }

    private void OnPropertyChanged(string? propertyName)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    #endregion
}

#endregion

internal sealed class CueEditorLevelRow
{
    public CueEditorLevelRow(string header, IReadOnlyList<CueEditorLevelCell> cells)
    {
        Header = header;
        Cells = new ObservableCollection<CueEditorLevelCell>(cells);
    }

    public string Header { get; }

    public ObservableCollection<CueEditorLevelCell> Cells { get; }
}

internal sealed class CueEditorLevelCell : INotifyPropertyChanged
{
    private readonly CueEditorViewModel _owner;
    private readonly int _row;
    private readonly int _column;
    private double _value;
    private bool _silent;

    public CueEditorLevelCell(CueEditorViewModel owner, int row, int column, double value)
    {
        _owner = owner;
        _row = row;
        _column = column;
        _value = value;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string ToolTip => $"Input {_row + 1} → output {_column + 1}";

    public double Value
    {
        get => _value;
        set
        {
            if (Math.Abs(value - _value) < 0.0001)
            {
                return;
            }

            _value = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
            if (!_silent)
            {
                _owner.SetMatrixCell(_row, _column, (float)value);
            }
        }
    }

    internal void SetSilent(double value)
    {
        if (Math.Abs(value - _value) < 0.0001)
        {
            return;
        }

        _silent = true;
        _value = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
        _silent = false;
    }
}

internal sealed class CueEditorMeter : INotifyPropertyChanged
{
    private double _level;

    public CueEditorMeter(int channel, double level)
    {
        ChannelLabel = $"Out {channel}";
        _level = Math.Clamp(level, 0, 1);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string ChannelLabel { get; }

    public double Level => _level;

    public string LevelText => _level.ToString("0.00", CultureInfo.InvariantCulture);

    internal void Update(double level)
    {
        var next = Math.Clamp(level, 0, 1);
        if (Math.Abs(next - _level) < 0.0005)
        {
            return;
        }

        _level = next;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Level)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LevelText)));
    }
}

internal sealed class CueEditorGroupChild : INotifyPropertyChanged
{
    private readonly CueEditorViewModel _owner;
    private readonly string _id;
    private double _preWaitSecs;
    private string _number = "";
    private string _name = "";
    private string _summary = "";
    private bool _showRunning;
    private bool _showFading;
    private double _barLeft;
    private double _barWidth = 24;

    public CueEditorGroupChild(
        CueEditorViewModel owner,
        CueDto cue,
        int index,
        int count,
        HashSet<string> running,
        HashSet<string> fading,
        double duration)
    {
        _owner = owner;
        _id = cue.Id;
        SelectCommand = new CueEditorCommand(() => _owner.SelectCue(_id));
        MoveUpCommand = new CueEditorCommand(() => _owner.MoveChild(_id, -1));
        MoveDownCommand = new CueEditorCommand(() => _owner.MoveChild(_id, 1));
        Update(cue, index, count, running, fading, duration);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Id => _id;

    public string Index { get; private set; } = "1";

    public string Number => _number;

    public string Name => _name;

    public string DisplayName => string.IsNullOrWhiteSpace(_number)
        ? NameOrUntitled
        : $"{_number}  {NameOrUntitled}";

    private string NameOrUntitled => string.IsNullOrWhiteSpace(_name) ? "Untitled cue" : _name;

    public string Summary => _summary;

    public bool CanEdit => !_owner.IsReadOnly;

    public string PreWaitText
    {
        get => CueEditorViewModel.FormatTime(_preWaitSecs);
        set
        {
            if (_owner.IsReadOnly)
            {
                OnPropertyChanged(nameof(PreWaitText));
                return;
            }

            if (CueEditorViewModel.TryParseTime(value, out var seconds))
            {
                _owner.SetChildPreWait(_id, Math.Max(0, seconds));
            }
            else
            {
                OnPropertyChanged(nameof(PreWaitText));
            }
        }
    }

    public double BarLeft => _barLeft;

    public double BarWidth => _barWidth;

    public double BarTop { get; private set; }

    public string BarText => DisplayName;

    public string BarToolTip => $"{DisplayName} - starts at {CueEditorViewModel.FormatTime(_preWaitSecs)}. Drag Pre-Wait in the list below.";

    public bool IsRunning => _showRunning;

    public bool IsFading => _showFading;

    public bool CanMoveUp { get; private set; }

    public bool CanMoveDown { get; private set; }

    public CueEditorCommand SelectCommand { get; }

    public CueEditorCommand MoveUpCommand { get; }

    public CueEditorCommand MoveDownCommand { get; }

    internal void Update(
        CueDto cue,
        int index,
        int count,
        HashSet<string> running,
        HashSet<string> fading,
        double duration)
    {
        Index = (index + 1).ToString(CultureInfo.InvariantCulture);
        BarTop = index * 26 + 4;
        _number = cue.Number;
        _name = cue.Name;
        _summary = string.IsNullOrWhiteSpace(cue.Summary) ? cue.Kind.ToString() : cue.Summary;
        _preWaitSecs = cue.PreWaitSecs;
        _showRunning = running.Contains(cue.Id);
        _showFading = fading.Contains(cue.Id);
        CanMoveUp = index > 0;
        CanMoveDown = index < count - 1;
        _barLeft = Math.Max(0, cue.PreWaitSecs) * 40 + 4;
        _barWidth = Math.Max(24, duration * 40);

        OnPropertyChanged(string.Empty);
    }

    private void OnPropertyChanged(string? propertyName)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

internal sealed class CueEditorPlaylistOrderItem
{
    public CueEditorPlaylistOrderItem(int index, string text, string status)
    {
        Index = index;
        Text = text;
        Status = status;
    }

    public int Index { get; }

    public string IndexText => $"{Index}.";

    public string Text { get; }

    public string Status { get; }

    public bool HasStatus => !string.IsNullOrEmpty(Status);
}

internal sealed class CueEditorOscArgument : INotifyPropertyChanged
{
    private readonly CueEditorViewModel _owner;
    private readonly int _index;
    private Argument _argument;

    public CueEditorOscArgument(CueEditorViewModel owner, int index, Argument argument)
    {
        _owner = owner;
        _index = index;
        _argument = argument;
        RemoveCommand = new CueEditorCommand(() => _owner.RemoveArgument(_index));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsInteger => _argument is Argument.Integer;

    public bool IsFloat => _argument is Argument.Float;

    public bool IsText => _argument is Argument.Text;

    public bool IsBoolean => _argument is Argument.Boolean;

    public string TypeLabel => _argument switch
    {
        Argument.Integer => "Integer",
        Argument.Float => "Float",
        Argument.Text => "String",
        Argument.Boolean => "Boolean",
        _ => "Value",
    };

    public int IntegerValue
    {
        get => _argument is Argument.Integer value ? value.Value : 0;
        set => _owner.ReplaceArgument(_index, new Argument.Integer(value));
    }

    public double FloatValue
    {
        get => _argument is Argument.Float value ? value.Value : 0;
        set => _owner.ReplaceArgument(_index, new Argument.Float((float)value));
    }

    public string TextValue
    {
        get => _argument is Argument.Text value ? value.Value : "";
        set => _owner.ReplaceArgument(_index, new Argument.Text(value ?? ""));
    }

    public bool BooleanValue
    {
        get => _argument is Argument.Boolean value && value.Value;
        set => _owner.ReplaceArgument(_index, new Argument.Boolean(value));
    }

    public CueEditorCommand RemoveCommand { get; }

    internal void Update(Argument argument)
    {
        _argument = argument;
        OnPropertyChanged(string.Empty);
    }

    private void OnPropertyChanged(string? propertyName)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
