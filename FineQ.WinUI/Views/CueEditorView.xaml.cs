#nullable enable

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using FineQ.Windows.Platform;
using FineQ.Windows.ViewModels;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using uniffi.fineq_ffi;
using Windows.Foundation;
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
    private readonly HashSet<string> _dismissedTips = new(StringComparer.Ordinal);
    private string? _activeTipKey;
    private Action? _activeTipAction;
    private bool _selectedDownGraph;
    private int? _selectedPointIndex;
    private int? _draggingPointIndex;
    private bool _draggingDownGraph;
    private bool _draggingFader;
    private int? _selectedEnvelopeIndex;
    private int? _draggingEnvelopeIndex;

    private static readonly SolidColorBrush FadeYellowBrush = new(Color.FromArgb(255, 245, 222, 41));
    private static readonly SolidColorBrush FadePolygonBrush = new(Color.FromArgb(215, 143, 158, 235));
    private static readonly SolidColorBrush FadeGridBrush = new(Color.FromArgb(22, 255, 255, 255));
    private static readonly SolidColorBrush FadeGridBgBrush = new(Color.FromArgb(255, 26, 26, 26));
    private static readonly SolidColorBrush FadeLabelBrush = new(Color.FromArgb(165, 255, 255, 255));
    private static readonly SolidColorBrush FadeActivePillBrush = new(Color.FromArgb(255, 158, 153, 64));
    private static readonly SolidColorBrush FadeInactivePillBrush = new(Color.FromArgb(255, 36, 36, 36));
    private static readonly SolidColorBrush FadeTrackBrush = new(Color.FromArgb(62, 255, 255, 255));
    private static readonly SolidColorBrush FadeThumbInactiveBrush = new(Color.FromArgb(190, 255, 255, 255));
    private static readonly SolidColorBrush FadeBadgeBgBrush = new(Color.FromArgb(195, 0, 0, 0));
    private static readonly SolidColorBrush WhiteBrush = new(Color.FromArgb(255, 255, 255, 255));
    private static readonly SolidColorBrush MutedBrush = new(Color.FromArgb(170, 255, 255, 255));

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
            _workspace.NavigateToIssueRequested -= Workspace_NavigateToIssueRequested;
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
            _workspace.NavigateToIssueRequested -= Workspace_NavigateToIssueRequested;
        }

        _workspace = workspace;
        if (_workspace is not null)
        {
            _workspace.EditCueRequested += Workspace_EditCueRequested;
            _workspace.EditFieldRequested += Workspace_EditFieldRequested;
            _workspace.SwitchInspectorTabRequested += Workspace_SwitchInspectorTabRequested;
            _workspace.NavigateToIssueRequested += Workspace_NavigateToIssueRequested;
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

    private void BrokenWarningButton_Click(object sender, RoutedEventArgs e)
    {
        if (_workspace is null || _editor is null)
        {
            return;
        }

        _workspace.RequestShowWarnings(_editor.CueId);
    }

    private void Workspace_NavigateToIssueRequested(object? sender, CueIssueNavigationRequest request)
    {
        if (_editor is null || !string.Equals(_editor.CueId, request.CueId, StringComparison.Ordinal))
        {
            // Cue selection updates Cue asynchronously on the dispatcher; retry once queued.
            DispatcherQueue.TryEnqueue(() => ApplyIssueNavigation(request));
            return;
        }

        ApplyIssueNavigation(request);
    }

    private void ApplyIssueNavigation(CueIssueNavigationRequest request)
    {
        if (_editor is null)
        {
            return;
        }

        SelectorBarItem targetTab = request.Target switch
        {
            CueIssueTarget.AudioFile or CueIssueTarget.AudioPatch => AudioIoTab,
            CueIssueTarget.AudioTiming or CueIssueTarget.AudioRate => AudioTimeTab,
            CueIssueTarget.FadeLevels => FadeLevelsTab,
            CueIssueTarget.OscAddress or CueIssueTarget.OscDestination or CueIssueTarget.MidiDestination => SettingsTab,
            CueIssueTarget.GroupChildren => GroupModeTab,
            _ => BasicsTab,
        };

        if (targetTab.Visibility == Visibility.Visible)
        {
            Tabs.SelectedItem = targetTab;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            FrameworkElement? highlight = request.Target switch
            {
                CueIssueTarget.AudioFile => AudioFileSection,
                CueIssueTarget.AudioPatch => AudioPatchSection,
                CueIssueTarget.CueTarget => TargetBox,
                _ => null,
            };

            if (highlight is null)
            {
                return;
            }

            highlight.StartBringIntoView();
            if (highlight is Control control)
            {
                control.Focus(FocusState.Programmatic);
            }
            else if (request.Target == CueIssueTarget.AudioFile)
            {
                ChooseAudioButton?.Focus(FocusState.Programmatic);
            }

            FlashHighlight(highlight);
        });
    }

    private async void FlashHighlight(FrameworkElement element)
    {
        var originalBorder = element is Control c ? c.BorderBrush : null;
        var originalThickness = element is Control ct ? ct.BorderThickness : new Thickness(0);
        var originalBg = element is Panel p ? p.Background : null;
        var highlightBrush = Application.Current.Resources.TryGetValue("WarningSubtleBrush", out var b) && b is Brush wb
            ? wb
            : new SolidColorBrush(Color.FromArgb(48, 252, 225, 0));
        var warningStroke = Application.Current.Resources.TryGetValue("WarningBrush", out var s) && s is Brush sb
            ? sb
            : new SolidColorBrush(Color.FromArgb(255, 252, 225, 0));

        if (element is Control ctrl)
        {
            ctrl.BorderBrush = warningStroke;
            ctrl.BorderThickness = new Thickness(1.5);
        }
        else if (element is Panel panel)
        {
            panel.Background = highlightBrush;
        }

        await System.Threading.Tasks.Task.Delay(1600);

        if (element is Control restoreCtrl)
        {
            restoreCtrl.BorderBrush = originalBorder;
            restoreCtrl.BorderThickness = originalThickness;
        }
        else if (element is Panel restorePanel)
        {
            restorePanel.Background = originalBg;
        }
    }

    private void MaybeShowContextualHelp(CueDto cue)
    {
        if (ContextualHelpTip is null || IsReadOnly)
        {
            return;
        }

        if (cue.Kind == KindDto.Audio
            && string.IsNullOrWhiteSpace(cue.FilePath)
            && Tabs.SelectedItem == BasicsTab
            && AudioIoTab.Visibility == Visibility.Visible
            && !_dismissedTips.Contains("audio-source-in-io"))
        {
            ShowContextualHelp(
                "audio-source-in-io",
                AudioIoTab,
                "Audio file is in I/O",
                "Choose your audio source file and configure output routing in the I/O tab.",
                "Open I/O",
                () => Tabs.SelectedItem = AudioIoTab);
            return;
        }

        if ((cue.Kind == KindDto.Fade || cue.Kind == KindDto.Control)
            && string.IsNullOrWhiteSpace(cue.TargetCueId)
            && Tabs.SelectedItem == BasicsTab
            && TargetBox.Visibility == Visibility.Visible
            && !_dismissedTips.Contains("target-cue-needed"))
        {
            ShowContextualHelp(
                "target-cue-needed",
                TargetBox,
                "Choose a target cue",
                "This cue needs a target cue before it can run. Select one from the Target field.",
                "Set Target",
                () =>
                {
                    TargetBox.StartBringIntoView();
                    TargetBox.Focus(FocusState.Programmatic);
                });
        }
    }

    private void ShowContextualHelp(
        string key,
        FrameworkElement target,
        string title,
        string subtitle,
        string actionLabel,
        Action action)
    {
        if (ContextualHelpTip is null)
        {
            return;
        }

        _activeTipKey = key;
        _activeTipAction = action;
        ContextualHelpTip.Target = target;
        ContextualHelpTip.Title = title;
        ContextualHelpTip.Subtitle = subtitle;
        ContextualHelpTip.ActionButtonContent = actionLabel;
        ContextualHelpTip.CloseButtonContent = "Dismiss";
        ContextualHelpTip.IsOpen = true;
    }

    private void ContextualHelpTip_ActionButtonClick(TeachingTip sender, object args)
    {
        var action = _activeTipAction;
        if (_activeTipKey is not null)
        {
            _dismissedTips.Add(_activeTipKey);
        }

        sender.IsOpen = false;
        _activeTipAction = null;
        _activeTipKey = null;
        action?.Invoke();
    }

    private void ContextualHelpTip_CloseButtonClick(TeachingTip sender, object args)
    {
        if (_activeTipKey is not null)
        {
            _dismissedTips.Add(_activeTipKey);
        }

        _activeTipAction = null;
        _activeTipKey = null;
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
            RenderFadeVisuals();
            return;
        }

        DetachEditor();
        _selectedPointIndex = null;
        _draggingPointIndex = null;
        _selectedEnvelopeIndex = null;
        _draggingEnvelopeIndex = null;
        _editor = new CueEditorViewModel(_workspace, cue, IsReadOnly);
        _editor.TabsChanged += Editor_TabsChanged;
        _editor.PropertyChanged += Editor_PropertyChanged;
        ContentRoot.DataContext = _editor;
        ApplyTabs();
        RenderFadeVisuals();
        MaybeShowContextualHelp(cue);
    }

    private void DetachEditor()
    {
        if (_editor is null)
        {
            return;
        }

        _editor.TabsChanged -= Editor_TabsChanged;
        _editor.PropertyChanged -= Editor_PropertyChanged;
        _editor.Detach();
        _editor = null;
        if (ContentRoot is not null)
        {
            ContentRoot.DataContext = null;
        }
    }

    private void Editor_TabsChanged(object? sender, EventArgs e) => ApplyTabs();

    private void Editor_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_editor is null)
        {
            return;
        }

        if (_editor.Kind == KindDto.Audio)
        {
            if (e.PropertyName is "" or null
                or nameof(CueEditorViewModel.IntegratedFade)
                or nameof(CueEditorViewModel.IntegratedFadeCurve)
                or nameof(CueEditorViewModel.IntegratedFadeLocked)
                or nameof(CueEditorViewModel.IntegratedFadePoints))
            {
                RenderIntegratedFadeCanvas();
            }
            return;
        }

        if (_editor.Kind != KindDto.Fade)
        {
            return;
        }

        if (e.PropertyName is "" or null
            or nameof(CueEditorViewModel.FadeCurveShape)
            or nameof(CueEditorViewModel.FadeAudioDomain)
            or nameof(CueEditorViewModel.FadeIntensity)
            or nameof(CueEditorViewModel.FadeMirrorCurves)
            or nameof(CueEditorViewModel.FadeCustomUpPoints)
            or nameof(CueEditorViewModel.FadeCustomDownPoints)
            or nameof(CueEditorViewModel.FadeDurationSecs)
            or nameof(CueEditorViewModel.DurationText)
            or nameof(CueEditorViewModel.FadeLevelEnabled)
            or nameof(CueEditorViewModel.FadeToDb)
            or nameof(CueEditorViewModel.Relative))
        {
            if (_editor.FadeCurveShape != FadeCurveShapeDto.Custom)
            {
                _selectedPointIndex = null;
                _draggingPointIndex = null;
            }
            RenderFadeVisuals();
        }
    }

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
        AudioTrimTab.Visibility = isAudio ? Visibility.Visible : Visibility.Collapsed;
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
        AudioTrimPanel.Visibility = selected == AudioTrimTab ? Visibility.Visible : Visibility.Collapsed;
        if (selected == AudioTimeTab)
        {
            RenderIntegratedFadeCanvas();
        }
        FadeCurvePanel.Visibility = selected == FadeCurveTab ? Visibility.Visible : Visibility.Collapsed;
        FadeLevelsPanel.Visibility = selected == FadeLevelsTab ? Visibility.Visible : Visibility.Collapsed;
        if (selected == FadeCurveTab || selected == FadeLevelsTab)
        {
            RenderFadeVisuals();
        }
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

    #region Fade visuals (QLab-style dual curve editor & main fader)

    private void RenderFadeVisuals()
    {
        if (_editor is null || _editor.Kind != KindDto.Fade)
        {
            return;
        }

        if (FadeUpCanvas is not null)
        {
            RenderCurveCanvas(FadeUpCanvas, isDown: false);
        }
        if (FadeDownCanvas is not null)
        {
            RenderCurveCanvas(FadeDownCanvas, isDown: true);
        }
        if (FadeDeletePointButton is not null)
        {
            FadeDeletePointButton.IsEnabled = _editor.CanEdit
                && _editor.FadeCurveShape == FadeCurveShapeDto.Custom
                && _selectedPointIndex.HasValue;
        }
        if (FadeMainFaderCanvas is not null)
        {
            RenderMainFader();
        }
        if (FadeLevelPillBox is not null)
        {
            FadeLevelPillBox.Background = _editor.FadeLevelEnabled ? FadeActivePillBrush : FadeInactivePillBrush;
            FadeLevelPillBox.Foreground = _editor.FadeLevelEnabled ? WhiteBrush : MutedBrush;
        }
    }

    private FadeCurvePointDto[] EditablePoints(bool isDown)
    {
        if (_editor is null)
        {
            return Array.Empty<FadeCurvePointDto>();
        }

        if (isDown)
        {
            return _editor.FadeMirrorCurves
                ? FadeCurveMath.Mirrored(_editor.FadeCustomUpPoints)
                : _editor.FadeCustomDownPoints;
        }

        return _editor.FadeCustomUpPoints;
    }

    private void RenderCurveCanvas(Canvas canvas, bool isDown)
    {
        canvas.Children.Clear();
        if (_editor is null)
        {
            return;
        }

        var w = canvas.ActualWidth;
        var h = canvas.ActualHeight;
        if (w < 16 || h < 16)
        {
            return;
        }

        const double padX = 4;
        const double padY = 6;
        var innerW = Math.Max(1, w - padX * 2);
        var innerH = Math.Max(1, h - padY * 2);

        Point ToScreen(double x, double y) =>
            new(padX + x * innerW, padY + (1.0 - y) * innerH);

        for (var step = 1; step < 10; step++)
        {
            var x = padX + innerW * step / 10.0;
            canvas.Children.Add(new Line
            {
                X1 = x,
                Y1 = padY,
                X2 = x,
                Y2 = padY + innerH,
                Stroke = FadeGridBrush,
                StrokeThickness = 1,
            });
        }
        for (var row = 1; row < 4; row++)
        {
            var y = padY + innerH * row / 4.0;
            canvas.Children.Add(new Line
            {
                X1 = padX,
                Y1 = y,
                X2 = padX + innerW,
                Y2 = y,
                Stroke = FadeGridBrush,
                StrokeThickness = 1,
            });
        }

        var duration = _editor.FadeDurationSecs;
        for (var step = 0; step < 10; step++)
        {
            var label = new TextBlock
            {
                Text = (duration * step / 10.0).ToString("0.0", CultureInfo.InvariantCulture),
                FontSize = 9,
                Foreground = FadeLabelBrush,
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(label, padX + innerW * step / 10.0 + 3);
            Canvas.SetTop(label, 3);
            canvas.Children.Add(label);
        }

        var shape = _editor.FadeCurveShape;
        var points = EditablePoints(isDown);
        var start = (0.0, isDown ? 1.0 : 0.0);
        var end = (1.0, isDown ? 0.0 : 1.0);

        if (shape == FadeCurveShapeDto.Custom)
        {
            var polygon = FadeCurveMath.ControlPolygon(start, points, end);
            var poly = new Polyline
            {
                Stroke = FadePolygonBrush,
                StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 3, 3 },
                IsHitTestVisible = false,
            };
            foreach (var pt in polygon)
            {
                poly.Points.Add(ToScreen(pt.X, pt.Y));
            }
            canvas.Children.Add(poly);
        }

        var curveLine = new Polyline
        {
            Stroke = FadeYellowBrush,
            StrokeThickness = 2,
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false,
        };
        const int samples = 72;
        if (shape == FadeCurveShapeDto.Custom && points.Length > 0)
        {
            var polygon = FadeCurveMath.ControlPolygon(start, points, end);
            for (var i = 0; i <= samples; i++)
            {
                var p = FadeCurveMath.DeCasteljau(polygon, i / (double)samples);
                curveLine.Points.Add(ToScreen(p.X, p.Y));
            }
        }
        else
        {
            for (var i = 0; i <= samples; i++)
            {
                var t = i / (double)samples;
                var y = isDown
                    ? FadeCurveMath.EvaluateDown(
                        shape, _editor.FadeIntensity, _editor.FadeMirrorCurves,
                        _editor.FadeCustomUpPoints, _editor.FadeCustomDownPoints, t)
                    : FadeCurveMath.EvaluateUp(shape, _editor.FadeIntensity, _editor.FadeCustomUpPoints, t);
                curveLine.Points.Add(ToScreen(t, y));
            }
        }
        canvas.Children.Add(curveLine);

        if (shape != FadeCurveShapeDto.Custom)
        {
            return;
        }

        for (var i = 0; i < points.Length; i++)
        {
            var selected = _selectedDownGraph == isDown && _selectedPointIndex == i;
            var center = ToScreen(points[i].X, points[i].Y);
            const double radius = 4.5;
            var dot = new Ellipse
            {
                Width = radius * 2,
                Height = radius * 2,
                Fill = selected ? FadeYellowBrush : FadeGridBgBrush,
                Stroke = FadeYellowBrush,
                StrokeThickness = 1.5,
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(dot, center.X - radius);
            Canvas.SetTop(dot, center.Y - radius);
            canvas.Children.Add(dot);
        }

        if (_selectedDownGraph == isDown && _selectedPointIndex is int idx && idx >= 0 && idx < points.Length)
        {
            var pt = points[idx];
            var time = duration * pt.X;
            var mins = (int)(time / 60);
            var secs = time % 60;
            var badge = new Border
            {
                Background = FadeBadgeBgBrush,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 2, 6, 2),
                IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = $"{pt.Y * 100:0.0}% @ {mins:00}:{secs:00.0}",
                    FontSize = 10,
                    Foreground = FadeYellowBrush,
                },
            };
            Canvas.SetLeft(badge, Math.Max(4, w / 2 - 48));
            Canvas.SetTop(badge, Math.Max(4, h - 26));
            canvas.Children.Add(badge);
        }
    }

    private void FadeGraphCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is Canvas canvas)
        {
            RenderCurveCanvas(canvas, ReferenceEquals(canvas, FadeDownCanvas));
        }
    }

    private void FadeUpCanvas_PointerPressed(object sender, PointerRoutedEventArgs e) =>
        HandleGraphPointerPressed(FadeUpCanvas, isDown: false, e);

    private void FadeDownCanvas_PointerPressed(object sender, PointerRoutedEventArgs e) =>
        HandleGraphPointerPressed(FadeDownCanvas, isDown: true, e);

    private void HandleGraphPointerPressed(Canvas canvas, bool isDown, PointerRoutedEventArgs e)
    {
        if (_editor is null || !_editor.CanEdit || _editor.FadeCurveShape != FadeCurveShapeDto.Custom)
        {
            return;
        }

        canvas.Focus(FocusState.Pointer);
        var pos = e.GetCurrentPoint(canvas).Position;
        var norm = CanvasToNorm(canvas, pos);
        var current = EditablePoints(isDown).ToList();
        const double hitRadius = 12;
        var existing = -1;
        for (var i = 0; i < current.Count; i++)
        {
            var sp = NormToCanvas(canvas, current[i].X, current[i].Y);
            var dx = sp.X - pos.X;
            var dy = sp.Y - pos.Y;
            if (dx * dx + dy * dy <= hitRadius * hitRadius)
            {
                existing = i;
                break;
            }
        }

        if (existing >= 0)
        {
            _selectedPointIndex = existing;
            _draggingPointIndex = existing;
            current[existing] = norm;
        }
        else
        {
            var insertIdx = current.FindIndex(p => p.X > norm.X);
            if (insertIdx < 0)
            {
                insertIdx = current.Count;
            }
            current.Insert(insertIdx, norm);
            _selectedPointIndex = insertIdx;
            _draggingPointIndex = insertIdx;
        }

        _selectedDownGraph = isDown;
        _draggingDownGraph = isDown;
        canvas.CapturePointer(e.Pointer);
        CommitPoints(isDown, current.ToArray());
        e.Handled = true;
    }

    private void FadeGraphCanvas_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_editor is null || _draggingPointIndex is not int idx || sender is not Canvas canvas)
        {
            return;
        }

        var isDown = _draggingDownGraph;
        var current = EditablePoints(isDown).ToList();
        if (idx < 0 || idx >= current.Count)
        {
            return;
        }

        current[idx] = CanvasToNorm(canvas, e.GetCurrentPoint(canvas).Position);
        CommitPoints(isDown, current.ToArray());
        e.Handled = true;
    }

    private void FadeGraphCanvas_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Canvas canvas)
        {
            canvas.ReleasePointerCapture(e.Pointer);
        }
        _draggingPointIndex = null;
    }

    private void FadeGraphCanvas_PointerCaptureLost(object sender, PointerRoutedEventArgs e) =>
        _draggingPointIndex = null;

    private void FadeGraphCanvas_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is VirtualKey.Delete or VirtualKey.Back)
        {
            DeleteSelectedCurvePoint();
            e.Handled = true;
        }
    }

    private void FadeDeletePointButton_Click(object sender, RoutedEventArgs e) =>
        DeleteSelectedCurvePoint();

    private void DeleteSelectedCurvePoint()
    {
        if (_editor is null || !_editor.CanEdit || _editor.FadeCurveShape != FadeCurveShapeDto.Custom
            || _selectedPointIndex is not int idx)
        {
            return;
        }

        var isDown = _selectedDownGraph;
        var current = EditablePoints(isDown).ToList();
        if (idx < 0 || idx >= current.Count)
        {
            return;
        }

        current.RemoveAt(idx);
        _selectedPointIndex = null;
        CommitPoints(isDown, current.ToArray());
    }

    private void CommitPoints(bool isDown, FadeCurvePointDto[] points)
    {
        if (_editor is null)
        {
            return;
        }

        if (isDown)
        {
            _editor.UpdateCustomDownPoints(points);
        }
        else
        {
            _editor.UpdateCustomUpPoints(points);
        }
        RenderFadeVisuals();
    }

    private static FadeCurvePointDto CanvasToNorm(Canvas canvas, Point pos)
    {
        const double padX = 4;
        const double padY = 6;
        var innerW = Math.Max(1, canvas.ActualWidth - padX * 2);
        var innerH = Math.Max(1, canvas.ActualHeight - padY * 2);
        return new FadeCurvePointDto(
            FadeCurveMath.Clamp01((pos.X - padX) / innerW),
            FadeCurveMath.Clamp01(1.0 - (pos.Y - padY) / innerH));
    }

    private static Point NormToCanvas(Canvas canvas, double x, double y)
    {
        const double padX = 4;
        const double padY = 6;
        var innerW = Math.Max(1, canvas.ActualWidth - padX * 2);
        var innerH = Math.Max(1, canvas.ActualHeight - padY * 2);
        return new Point(padX + x * innerW, padY + (1.0 - y) * innerH);
    }

    private void RenderMainFader()
    {
        FadeMainFaderCanvas.Children.Clear();
        if (_editor is null)
        {
            return;
        }

        var w = FadeMainFaderCanvas.Width;
        var h = FadeMainFaderCanvas.Height;
        var cx = w / 2.0;

        if (_editor.Relative)
        {
            // Hourglass track highlights 0 dB offset at center, matching QLab's Relative mode.
            var track = new Polygon
            {
                Fill = FadeTrackBrush,
                Points = new PointCollection
                {
                    new(cx - 6, 4),
                    new(cx + 6, 4),
                    new(cx + 2, h / 2),
                    new(cx + 6, h - 4),
                    new(cx - 6, h - 4),
                    new(cx - 2, h / 2),
                },
            };
            FadeMainFaderCanvas.Children.Add(track);
        }
        else
        {
            var track = new Border
            {
                Width = 9,
                Height = h - 8,
                CornerRadius = new CornerRadius(4.5),
                Background = FadeTrackBrush,
            };
            Canvas.SetLeft(track, cx - 4.5);
            Canvas.SetTop(track, 4);
            FadeMainFaderCanvas.Children.Add(track);
        }

        var ceiling = _editor.FadeCeiling;
        var range = ceiling - (-60.0);
        var norm = _editor.FadeLevelEnabled
            ? Math.Clamp((_editor.FadeToDb - (-60.0)) / range, 0, 1)
            : (_editor.Relative ? 0.5 : 0.0);
        var thumbY = (1.0 - norm) * (h - 14) + 7;
        var thumb = new Border
        {
            Width = 20,
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = _editor.FadeLevelEnabled ? FadeYellowBrush : FadeThumbInactiveBrush,
        };
        Canvas.SetLeft(thumb, cx - 10);
        Canvas.SetTop(thumb, thumbY - 3);
        FadeMainFaderCanvas.Children.Add(thumb);
    }

    private void FadeMainFaderCanvas_SizeChanged(object sender, SizeChangedEventArgs e) =>
        RenderMainFader();

    private void FadeMainFaderCanvas_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_editor is null || !_editor.CanEdit)
        {
            return;
        }

        _draggingFader = true;
        FadeMainFaderCanvas.CapturePointer(e.Pointer);
        ApplyFaderPointer(e.GetCurrentPoint(FadeMainFaderCanvas).Position.Y);
        e.Handled = true;
    }

    private void FadeMainFaderCanvas_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_draggingFader || _editor is null)
        {
            return;
        }

        ApplyFaderPointer(e.GetCurrentPoint(FadeMainFaderCanvas).Position.Y);
        e.Handled = true;
    }

    private void FadeMainFaderCanvas_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        FadeMainFaderCanvas.ReleasePointerCapture(e.Pointer);
        _draggingFader = false;
    }

    private void FadeMainFaderCanvas_PointerCaptureLost(object sender, PointerRoutedEventArgs e) =>
        _draggingFader = false;

    private void ApplyFaderPointer(double y)
    {
        if (_editor is null)
        {
            return;
        }

        var h = FadeMainFaderCanvas.Height;
        var frac = Math.Clamp(1.0 - (y - 7) / Math.Max(1, h - 14), 0, 1);
        var range = _editor.FadeCeiling - (-60.0);
        _editor.FadeToDb = -60.0 + frac * range;
        RenderFadeVisuals();
    }

    private void FadeLevelPillBox_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_editor is not null && _editor.CanEdit && !_editor.FadeLevelEnabled)
        {
            _editor.FadeToDb = 0;
            RenderFadeVisuals();
        }
    }

    #endregion

    #region Integrated fade envelope (Audio Time & Loops)

    private void RenderIntegratedFadeCanvas()
    {
        if (IntegratedFadeCanvas is null)
        {
            return;
        }

        IntegratedFadeCanvas.Children.Clear();
        if (_editor is null || _editor.Kind != KindDto.Audio || !_editor.IntegratedFade)
        {
            if (EnvelopeDeletePointButton is not null)
            {
                EnvelopeDeletePointButton.IsEnabled = false;
            }
            return;
        }

        var w = IntegratedFadeCanvas.ActualWidth;
        var h = IntegratedFadeCanvas.ActualHeight;
        if (w < 16 || h < 16)
        {
            return;
        }

        const double padY = 6;
        var innerH = Math.Max(1, h - padY * 2);
        var points = _editor.IntegratedFadePoints;
        var curve = _editor.IntegratedFadeCurve;

        var line = new Polyline
        {
            Stroke = FadeYellowBrush,
            StrokeThickness = 2,
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false,
        };
        const int samples = 80;
        for (var i = 0; i <= samples; i++)
        {
            var t = i / (double)samples;
            var y = FadeCurveMath.EvaluateIntegratedFade(points, curve, t);
            line.Points.Add(new Point(t * w, padY + (1.0 - y) * innerH));
        }
        IntegratedFadeCanvas.Children.Add(line);

        foreach (var ex in new[] { 0.0, w })
        {
            var ep = new Ellipse
            {
                Width = 8,
                Height = 8,
                Stroke = FadeYellowBrush,
                StrokeThickness = 1.5,
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(ep, ex - 4);
            Canvas.SetTop(ep, padY - 4);
            IntegratedFadeCanvas.Children.Add(ep);
        }

        for (var i = 0; i < points.Length; i++)
        {
            var selected = _selectedEnvelopeIndex == i;
            var cx = FadeCurveMath.Clamp01(points[i].X) * w;
            var cy = padY + (1.0 - FadeCurveMath.Clamp01(points[i].Y)) * innerH;
            const double radius = 4.5;
            var dot = new Ellipse
            {
                Width = radius * 2,
                Height = radius * 2,
                Fill = selected ? FadeYellowBrush : FadeGridBgBrush,
                Stroke = FadeYellowBrush,
                StrokeThickness = 1.5,
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(dot, cx - radius);
            Canvas.SetTop(dot, cy - radius);
            IntegratedFadeCanvas.Children.Add(dot);
        }

        if (EnvelopeDeletePointButton is not null)
        {
            EnvelopeDeletePointButton.IsEnabled = _editor.CanEdit
                && _selectedEnvelopeIndex.HasValue
                && _selectedEnvelopeIndex.Value >= 0
                && _selectedEnvelopeIndex.Value < points.Length;
        }
    }

    private void IntegratedFadeCanvas_SizeChanged(object sender, SizeChangedEventArgs e) =>
        RenderIntegratedFadeCanvas();

    private void IntegratedFadeCanvas_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_editor is null || !_editor.CanEdit || !_editor.IntegratedFade)
        {
            return;
        }

        IntegratedFadeCanvas.Focus(FocusState.Pointer);
        var pos = e.GetCurrentPoint(IntegratedFadeCanvas).Position;
        var norm = EnvelopeCanvasToNorm(pos);
        var current = _editor.IntegratedFadePoints.ToList();
        const double hitRadius = 12;
        var existing = -1;
        for (var i = 0; i < current.Count; i++)
        {
            var pt = EnvelopeNormToCanvas(current[i]);
            var dx = pt.X - pos.X;
            var dy = pt.Y - pos.Y;
            if (dx * dx + dy * dy <= hitRadius * hitRadius)
            {
                existing = i;
                break;
            }
        }

        if (existing >= 0)
        {
            _selectedEnvelopeIndex = existing;
            _draggingEnvelopeIndex = existing;
            current[existing] = norm;
        }
        else
        {
            var insertIdx = current.FindIndex(p => p.X > norm.X);
            if (insertIdx < 0)
            {
                insertIdx = current.Count;
            }
            current.Insert(insertIdx, norm);
            _selectedEnvelopeIndex = insertIdx;
            _draggingEnvelopeIndex = insertIdx;
        }

        IntegratedFadeCanvas.CapturePointer(e.Pointer);
        _editor.UpdateIntegratedFadePoints(current.ToArray());
        RenderIntegratedFadeCanvas();
        e.Handled = true;
    }

    private void IntegratedFadeCanvas_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_editor is null || _draggingEnvelopeIndex is not int idx)
        {
            return;
        }

        var current = _editor.IntegratedFadePoints.ToList();
        if (idx < 0 || idx >= current.Count)
        {
            return;
        }

        current[idx] = EnvelopeCanvasToNorm(e.GetCurrentPoint(IntegratedFadeCanvas).Position);
        _editor.UpdateIntegratedFadePoints(current.ToArray());
        RenderIntegratedFadeCanvas();
        e.Handled = true;
    }

    private void IntegratedFadeCanvas_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        IntegratedFadeCanvas.ReleasePointerCapture(e.Pointer);
        _draggingEnvelopeIndex = null;
    }

    private void IntegratedFadeCanvas_PointerCaptureLost(object sender, PointerRoutedEventArgs e) =>
        _draggingEnvelopeIndex = null;

    private void IntegratedFadeCanvas_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is VirtualKey.Delete or VirtualKey.Back)
        {
            DeleteSelectedEnvelopePoint();
            e.Handled = true;
        }
    }

    private void EnvelopeDeletePointButton_Click(object sender, RoutedEventArgs e) =>
        DeleteSelectedEnvelopePoint();

    private void DeleteSelectedEnvelopePoint()
    {
        if (_editor is null || !_editor.CanEdit || _selectedEnvelopeIndex is not int idx)
        {
            return;
        }

        var current = _editor.IntegratedFadePoints.ToList();
        if (idx < 0 || idx >= current.Count)
        {
            return;
        }

        current.RemoveAt(idx);
        _selectedEnvelopeIndex = null;
        _editor.UpdateIntegratedFadePoints(current.ToArray());
        RenderIntegratedFadeCanvas();
    }

    private FadeCurvePointDto EnvelopeCanvasToNorm(Point pos)
    {
        const double padY = 6;
        var w = Math.Max(1, IntegratedFadeCanvas.ActualWidth);
        var innerH = Math.Max(1, IntegratedFadeCanvas.ActualHeight - padY * 2);
        return new FadeCurvePointDto(
            FadeCurveMath.Clamp01(pos.X / w),
            FadeCurveMath.Clamp01(1.0 - (pos.Y - padY) / innerH));
    }

    private Point EnvelopeNormToCanvas(FadeCurvePointDto pt)
    {
        const double padY = 6;
        var w = Math.Max(1, IntegratedFadeCanvas.ActualWidth);
        var innerH = Math.Max(1, IntegratedFadeCanvas.ActualHeight - padY * 2);
        return new Point(FadeCurveMath.Clamp01(pt.X) * w, padY + (1.0 - FadeCurveMath.Clamp01(pt.Y)) * innerH);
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
        FadeCurveShapeDto s => s switch
        {
            FadeCurveShapeDto.SCurve => "S-Curve",
            FadeCurveShapeDto.Custom => "Custom Curve",
            FadeCurveShapeDto.Parametric => "Parametric Curve",
            FadeCurveShapeDto.Linear => "Linear Curve",
            _ => s.ToString(),
        },
        FadeAudioDomainDto d => d switch
        {
            FadeAudioDomainDto.Slider => "Slider",
            FadeAudioDomainDto.Decibel => "Decibel",
            FadeAudioDomainDto.Linear => "Linear",
            _ => d.ToString(),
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
