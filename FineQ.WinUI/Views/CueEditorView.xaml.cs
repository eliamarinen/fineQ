#nullable enable

using System;
using System.Globalization;
using FineQ.Windows.ViewModels;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using uniffi.fineq_ffi;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;

namespace FineQ.Windows.Views;

/// <summary>
/// Hosts the cue editor tabs. The view receives the cue to edit from the inspector and keeps
/// the workspace reference used by <see cref="CueEditorViewModel"/>. All writes go through the
/// edit adapter, which calls the Core update commands and then asks
/// <see cref="WorkspaceViewModel"/> to refresh.
///
/// The WPF reference used a <c>TabControl</c> whose <c>TabItem</c>s were shown and hidden per
/// cue kind. WinUI's lightweight <see cref="SelectorBar"/> keeps the same model: an item per
/// editor page that is collapsed when the current cue kind does not have that page, with
/// fallback to Basics.
/// </summary>
public sealed partial class CueEditorView : UserControl
{
    private WorkspaceViewModel? _workspace;
    private CueEditorViewModel? _editor;

    public CueEditorView()
    {
        InitializeComponent();
        Loaded += CueEditorView_Loaded;
        Unloaded += CueEditorView_Unloaded;
        DataContextChanged += CueEditorView_DataContextChanged;
    }

    #region Cue inputs

    public static readonly DependencyProperty CueProperty = DependencyProperty.Register(
        nameof(Cue),
        typeof(CueDto),
        typeof(CueEditorView),
        new PropertyMetadata(null, OnCueChanged));

    /// <summary>The cue the editor is bound to. Set by the inspector host.</summary>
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

    /// <summary>Forces every editing surface off (Show Mode and the inspector both use it).</summary>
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

    #endregion

    #region Workspace lifetime

    private void CueEditorView_Loaded(object sender, RoutedEventArgs e)
    {
        AttachWorkspace(ResolveWorkspace());
        if (_editor is null)
        {
            RebuildEditor();
        }
    }

    private void CueEditorView_Unloaded(object sender, RoutedEventArgs e)
    {
        DetachEditor();
        if (_workspace is not null)
        {
            _workspace.EditCueRequested -= Workspace_EditCueRequested;
            _workspace.EditFieldRequested -= Workspace_EditFieldRequested;
            _workspace.SwitchInspectorTabRequested -= Workspace_SwitchInspectorTabRequested;
        }

        _workspace = null;
    }

    private void CueEditorView_DataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
        => AttachWorkspace(ResolveWorkspace());

    private WorkspaceViewModel? ResolveWorkspace()
        => DataContext as WorkspaceViewModel ?? FineQ_WinUI.App.Workspace;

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
            _workspace.EditFieldRequested -= Workspace_EditFieldRequested;
            _workspace.SwitchInspectorTabRequested -= Workspace_SwitchInspectorTabRequested;
        }

        _workspace = workspace;
        if (_workspace is not null)
        {
            _workspace.EditCueRequested += Workspace_EditCueRequested;
            _workspace.EditFieldRequested += Workspace_EditFieldRequested;
            _workspace.SwitchInspectorTabRequested += Workspace_SwitchInspectorTabRequested;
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
        NameBox.Focus(FocusState.Programmatic);
        NameBox.SelectAll();
    }

    private void Workspace_EditFieldRequested(object? sender, CueEditorField field)
    {
        if (_editor is null || IsReadOnly)
        {
            return;
        }

        Tabs.SelectedItem = BasicsTab;
        Control? target = field switch
        {
            CueEditorField.Number => NumberBox,
            CueEditorField.Name => NameBox,
            CueEditorField.Notes => NotesBox,
            CueEditorField.Target => TargetBox.Visibility == Visibility.Visible ? TargetBox : null,
            CueEditorField.PreWait => PreWaitBox,
            CueEditorField.Duration => DurationBox.Visibility == Visibility.Visible ? DurationBox : null,
            CueEditorField.PostWait => PostWaitBox.IsEnabled ? PostWaitBox : null,
            _ => null,
        };

        if (target is null)
        {
            return;
        }

        target.Focus(FocusState.Programmatic);
        if (target is TextBox box)
        {
            box.SelectAll();
        }
    }

    private void Workspace_SwitchInspectorTabRequested(object? sender, int delta)
    {
        if (_editor is null || Tabs is null || Tabs.Items.Count == 0)
        {
            return;
        }

        var visible = new System.Collections.Generic.List<SelectorBarItem>();
        foreach (var item in Tabs.Items)
        {
            if (item is SelectorBarItem tab && tab.Visibility == Visibility.Visible)
            {
                visible.Add(tab);
            }
        }

        if (visible.Count == 0)
        {
            return;
        }

        var current = Tabs.SelectedItem is SelectorBarItem selected ? visible.IndexOf(selected) : 0;
        if (current < 0)
        {
            current = 0;
        }

        var next = (current + delta + visible.Count) % visible.Count;
        Tabs.SelectedItem = visible[next];
    }

    #endregion

    #region Editor lifetime

    private void RebuildEditor()
    {
        // DataContextChanged can fire while the XAML tree is still being built; the
        // Loaded handler runs the rebuild again once every named element exists.
        if (ContentRoot is null)
        {
            return;
        }

        if (_workspace is null)
        {
            var workspace = ResolveWorkspace();
            if (workspace is null)
            {
                return;
            }

            // AttachWorkspace rebuilds the editor once the workspace reference is stored.
            AttachWorkspace(workspace);
            return;
        }

        var cue = Cue;
        if (cue is null)
        {
            DetachEditor();
            ContentRoot.DataContext = null;
            ContentRoot.Visibility = Visibility.Collapsed;
            return;
        }

        ContentRoot.Visibility = Visibility.Visible;

        if (_editor is not null && _editor.CueId == cue.Id)
        {
            _editor.ReloadFrom(cue);
            _editor.IsReadOnly = IsReadOnly;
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
        if (ContentRoot is not null)
        {
            ContentRoot.DataContext = null;
        }
    }

    private void Editor_TabsChanged(object? sender, EventArgs e) => ApplyTabs();

    private void ApplyTabs()
    {
        if (_editor is null)
        {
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
        GroupTimelineTab.Text = mode == GroupModeDto.Timeline ? "Timeline" : "Children";
        SettingsTab.Visibility = isMessage ? Visibility.Visible : Visibility.Collapsed;

        if (Tabs.SelectedItem is not SelectorBarItem selected || selected.Visibility != Visibility.Visible)
        {
            Tabs.SelectedItem = BasicsTab;
        }

        UpdateActiveTabPanel();
    }

    private void Tabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (Tabs is null || BasicsTab is null)
        {
            return;
        }

        if (Tabs.SelectedItem is not SelectorBarItem selected || selected.Visibility != Visibility.Visible)
        {
            Tabs.SelectedItem = BasicsTab;
        }

        UpdateActiveTabPanel();
    }

    private void UpdateActiveTabPanel()
    {
        if (BasicsPanel is null)
        {
            return;
        }

        var selected = Tabs.SelectedItem ?? BasicsTab;
        BasicsPanel.Visibility = selected == BasicsTab ? Visibility.Visible : Visibility.Collapsed;
        TriggersPanel.Visibility = selected == TriggersTab ? Visibility.Visible : Visibility.Collapsed;
        AudioIoPanel.Visibility = selected == AudioIoTab ? Visibility.Visible : Visibility.Collapsed;
        AudioTimePanel.Visibility = selected == AudioTimeTab ? Visibility.Visible : Visibility.Collapsed;
        AudioLevelsPanel.Visibility = selected == AudioLevelsTab ? Visibility.Visible : Visibility.Collapsed;
        FadeCurvePanel.Visibility = selected == FadeCurveTab ? Visibility.Visible : Visibility.Collapsed;
        FadeLevelsPanel.Visibility = selected == FadeLevelsTab ? Visibility.Visible : Visibility.Collapsed;
        GroupModePanel.Visibility = selected == GroupModeTab ? Visibility.Visible : Visibility.Collapsed;
        GroupPlaylistPanel.Visibility = selected == GroupPlaylistTab ? Visibility.Visible : Visibility.Collapsed;
        GroupTimelinePanel.Visibility = selected == GroupTimelineTab ? Visibility.Visible : Visibility.Collapsed;
        SettingsPanel.Visibility = selected == SettingsTab ? Visibility.Visible : Visibility.Collapsed;
    }

    #endregion

    #region Hotkey capture and focus

    private void HotkeyBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_editor is null)
        {
            return;
        }

        var key = e.Key;
        if (key is VirtualKey.LeftShift or VirtualKey.RightShift or VirtualKey.LeftControl
            or VirtualKey.RightControl or VirtualKey.LeftMenu or VirtualKey.RightMenu
            or VirtualKey.LeftWindows or VirtualKey.RightWindows or VirtualKey.Tab)
        {
            return;
        }

        if (key is VirtualKey.Escape)
        {
            FocusManager.TryMoveFocus(FocusNavigationDirection.Next);
            e.Handled = true;
            return;
        }

        if (key is VirtualKey.Delete or VirtualKey.Back)
        {
            _editor.ClearHotkey();
            e.Handled = true;
            return;
        }

        if (IsDown(VirtualKey.Control) || IsDown(VirtualKey.Menu)
            || IsDown(VirtualKey.LeftWindows) || IsDown(VirtualKey.RightWindows))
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

    private static bool IsDown(VirtualKey key)
        => (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;

    private void HotkeyBox_GotFocus(object sender, RoutedEventArgs e)
        => _editor?.BeginHotkeyCapture();

    private void HotkeyBox_LostFocus(object sender, RoutedEventArgs e)
        => _editor?.EndHotkeyCapture();

    private void ClearHotkey_Click(object sender, RoutedEventArgs e) => _editor?.ClearHotkey();

    private static string? KeyToHotkey(VirtualKey key)
    {
        var code = (int)key;
        if (code >= (int)VirtualKey.A && code <= (int)VirtualKey.Z)
        {
            return ((char)('a' + (code - (int)VirtualKey.A))).ToString();
        }

        if (code >= (int)VirtualKey.Number0 && code <= (int)VirtualKey.Number9)
        {
            return ((char)('0' + (code - (int)VirtualKey.Number0))).ToString();
        }

        if (code >= (int)VirtualKey.NumberPad0 && code <= (int)VirtualKey.NumberPad9)
        {
            return ((char)('0' + (code - (int)VirtualKey.NumberPad0))).ToString();
        }

        // Windows.System.VirtualKey does not name the OEM punctuation keys, but key events
        // still carry their Win32 virtual-key codes.
        return code switch
        {
            0x20 => " ",
            0xBD => "-",
            0xBB => "=",
            0xBC => ",",
            0xBE => ".",
            0xBF => "/",
            0xBA => ";",
            0xDE => "'",
            0xDB => "[",
            0xDD => "]",
            0xDC => "\\",
            0xC0 => "`",
            _ => null,
        };
    }

    #endregion
}

#region Converters

public sealed class CueEditorBooleanToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
        => value is true ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => DependencyProperty.UnsetValue;
}

public sealed class CueEditorEnumDisplayConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) => value switch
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

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => DependencyProperty.UnsetValue;
}

public sealed class CueEditorColorBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        var color = value is ColorDto c
            ? c switch
            {
                ColorDto.Red => Color.FromArgb(0xFF, 0xE5, 0x39, 0x35),
                ColorDto.Orange => Color.FromArgb(0xFF, 0xFB, 0x8C, 0x00),
                ColorDto.Yellow => Color.FromArgb(0xFF, 0xFD, 0xD8, 0x35),
                ColorDto.Green => Color.FromArgb(0xFF, 0x43, 0xA0, 0x47),
                ColorDto.Cyan => Color.FromArgb(0xFF, 0x00, 0xAC, 0xC1),
                ColorDto.Blue => Color.FromArgb(0xFF, 0x1E, 0x88, 0xE5),
                ColorDto.Purple => Color.FromArgb(0xFF, 0x8E, 0x24, 0xAA),
                ColorDto.Pink => Color.FromArgb(0xFF, 0xEC, 0x40, 0x7A),
                _ => Color.FromArgb(0xFF, 0xA0, 0xA0, 0xA0),
            }
            : Color.FromArgb(0xFF, 0x80, 0x80, 0x80);

        return new SolidColorBrush(color);
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => DependencyProperty.UnsetValue;
}

public sealed class CueEditorInverseBooleanToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
        => value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => DependencyProperty.UnsetValue;
}

public sealed class CueEditorStringToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
        => string.IsNullOrWhiteSpace(value as string) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => DependencyProperty.UnsetValue;
}

public sealed class CueEditorGroupModeToBooleanConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is GroupModeDto mode && parameter is string text
            && Enum.TryParse<GroupModeDto>(text, ignoreCase: true, out var expected))
        {
            return mode == expected;
        }

        return false;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        if (value is true && parameter is string text
            && Enum.TryParse<GroupModeDto>(text, ignoreCase: true, out var mode))
        {
            return mode;
        }

        return DependencyProperty.UnsetValue;
    }
}

/// <summary>
/// Formats numeric editor fields and parses the typed text back. WinUI's classic binding does
/// not guarantee string-to-number conversion on the way back to the source, so every TextBox
/// bound to an int or double property uses this converter with <c>int</c>/<c>double</c> as the
/// parameter. Unparsable text cancels the update, the same as the WPF adapter did.
/// </summary>
public sealed class CueEditorNumberConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) => value switch
    {
        int number => number.ToString(CultureInfo.CurrentCulture),
        double number => number.ToString("0.###", CultureInfo.CurrentCulture),
        float number => number.ToString("0.###", CultureInfo.CurrentCulture),
        _ => value?.ToString() ?? "",
    };

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        var text = (value as string ?? "").Trim();
        var wantsDouble = parameter is string type
            ? string.Equals(type, "double", StringComparison.OrdinalIgnoreCase)
            : targetType == typeof(double) || targetType == typeof(float);

        if (wantsDouble)
        {
            return double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var number)
                ? number
                : DependencyProperty.UnsetValue;
        }

        return int.TryParse(text, NumberStyles.Integer, CultureInfo.CurrentCulture, out var integer)
            ? integer
            : DependencyProperty.UnsetValue;
    }
}

#endregion
