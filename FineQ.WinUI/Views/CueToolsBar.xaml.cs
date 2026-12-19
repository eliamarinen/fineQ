using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using uniffi.fineq_ffi;
using FineQ.Windows.ViewModels;

namespace FineQ.Windows.Views;

/// <summary>
/// Values passed to <c>WorkspaceViewModel.AddTransportCueCommand</c>. XAML needed a public
/// static member to build a CommandParameter in the WPF app; the WinUI cue toolbox wires
/// the same values in code-behind, so these stay public for parity.
/// </summary>
public static class TransportCueParameters
{
    public static readonly object Start = ControlActionDto.Start;
    public static readonly object Stop = ControlActionDto.Stop;
    public static readonly object Pause = ControlActionDto.Pause;
    public static readonly object Load = ControlActionDto.Load;
    public static readonly object Reset = ControlActionDto.Reset;
    public static readonly object GoTo = ControlActionDto.GoTo;
    public static readonly object Arm = ControlActionDto.Arm;
    public static readonly object Disarm = ControlActionDto.Disarm;
    public static readonly object Devamp = ControlActionDto.Devamp;
    public static readonly object Target = ControlActionDto.Target;
}

/// <summary>Parameter values for <c>WorkspaceViewModel.AddCueCommand</c>.</summary>
public static class CueKindParameters
{
    public static readonly object Audio = KindDto.Audio;
    public static readonly object Fade = KindDto.Fade;
    public static readonly object Group = KindDto.Group;
    public static readonly object Wait = KindDto.Wait;
    public static readonly object Memo = KindDto.Memo;
    public static readonly object Control = KindDto.Control;
    public static readonly object Network = KindDto.Network;
    public static readonly object Midi = KindDto.Midi;
}

/// <summary>
/// Cue toolbox strip: cue-kind and transport-cue pills, plus the trailing Cue Actions
/// menu and the accent Show Mode button.
///
/// Commands are assigned from the workspace when the view attaches, so the control works
/// with whatever DataContext the shell provides and no command binding is evaluated against
/// a null workspace.
/// </summary>
public sealed partial class CueToolsBar : UserControl, INotifyPropertyChanged
{
    private WorkspaceViewModel? _viewModel;
    private Visibility _warningsVisibility = Visibility.Collapsed;

    public CueToolsBar()
    {
        InitializeComponent();

        DataContextChanged += (_, _) =>
        {
            DetachFromDataContext();
            AttachToDataContext();
        };
        Loaded += (_, _) => AttachToDataContext();
        Unloaded += (_, _) => DetachFromDataContext();
    }

    private void AttachToDataContext()
    {
        if (_viewModel != null)
        {
            return;
        }

        var viewModel = DataContext as WorkspaceViewModel ?? FineQ_WinUI.App.Workspace;
        if (viewModel == null)
        {
            return;
        }

        _viewModel = viewModel;
        _viewModel.PropertyChanged += OnWorkspacePropertyChanged;
        AssignCommands(viewModel);
        RefreshWarnings();
        UpdateShowModeToggle(animate: false);
    }

    private void DetachFromDataContext()
    {
        if (_viewModel != null)
        {
            _viewModel.PropertyChanged -= OnWorkspacePropertyChanged;
            ClearCommands();
            _viewModel = null;
        }

        WarningsVisibility = Visibility.Collapsed;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Visibility of the warning badge, mirroring the macOS header Warnings button.</summary>
    public Visibility WarningsVisibility
    {
        get => _warningsVisibility;
        private set => SetField(ref _warningsVisibility, value);
    }

    private void OnWorkspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(WorkspaceViewModel.OutputError)
            or nameof(WorkspaceViewModel.IsPanicking)
            or nameof(WorkspaceViewModel.Snapshot))
        {
            RefreshWarnings();
        }
        else if (e.PropertyName == nameof(WorkspaceViewModel.ShowMode))
        {
            UpdateShowModeToggle(animate: true);
        }
    }

    private void UpdateShowModeToggle(bool animate)
    {
        bool isShowMode = _viewModel?.ShowMode ?? false;
        double targetX = isShowMode ? 28.0 : 0.0;

        if (animate)
        {
            var slide = new DoubleAnimation
            {
                To = targetX,
                Duration = TimeSpan.FromMilliseconds(160),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            Storyboard.SetTarget(slide, ShowModeThumbTransform);
            Storyboard.SetTargetProperty(slide, "X");
            var storyboard = new Storyboard();
            storyboard.Children.Add(slide);
            storyboard.Begin();
        }
        else
        {
            ShowModeThumbTransform.X = targetX;
        }

        static Brush? ResourceBrush(string key) =>
            Application.Current.Resources.TryGetValue(key, out var value) ? value as Brush : null;

        if (isShowMode)
        {
            ShowModeThumb.Background = ResourceBrush("AccentBrush") ?? ShowModeThumb.Background;
            ViewModeGlyph.Foreground = ResourceBrush("TextOnAccentBrush") ?? ViewModeGlyph.Foreground;
            EditModeGlyph.Foreground = ResourceBrush("TextSecondaryBrush") ?? EditModeGlyph.Foreground;
            ToolTipService.SetToolTip(ShowModeButton, "Show Mode (view only). Click to edit.");
            AutomationProperties.SetHelpText(ShowModeButton, "Show Mode active; click to return to Edit Mode.");
        }
        else
        {
            ShowModeThumb.Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(0x2B, 0xFF, 0xFF, 0xFF));
            EditModeGlyph.Foreground = ResourceBrush("TextPrimaryBrush") ?? EditModeGlyph.Foreground;
            ViewModeGlyph.Foreground = ResourceBrush("TextSecondaryBrush") ?? ViewModeGlyph.Foreground;
            ToolTipService.SetToolTip(ShowModeButton, "Edit Mode. Click to enter Show Mode.");
            AutomationProperties.SetHelpText(ShowModeButton, "Edit Mode active; click to enter Show Mode.");
        }
    }

    private void RefreshWarnings()
    {
        var viewModel = _viewModel;
        bool hasWarning = viewModel is null
            || viewModel.OutputError != null
            || viewModel.IsPanicking
            || viewModel.Snapshot.EngineFaulted
            || viewModel.Snapshot.RecoveryNotice != null;
        WarningsVisibility = hasWarning ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetField<T>(
        ref T field,
        T value,
        [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private void AssignCommands(WorkspaceViewModel viewModel)
    {
        var cueKindButtons = new (Button Button, object Kind)[]
        {
            (AudioCueButton, CueKindParameters.Audio),
            (FadeCueButton, CueKindParameters.Fade),
            (GroupCueButton, CueKindParameters.Group),
            (WaitCueButton, CueKindParameters.Wait),
            (MemoCueButton, CueKindParameters.Memo),
            (ControlKindButton, CueKindParameters.Control),
            (NetworkCueButton, CueKindParameters.Network),
            (MidiCueButton, CueKindParameters.Midi),
        };

        foreach (var (button, kind) in cueKindButtons)
        {
            button.Command = viewModel.AddCueCommand;
            button.CommandParameter = kind;
        }

        var transportButtons = new (Button Button, object Action)[]
        {
            (StartCueButton, TransportCueParameters.Start),
            (StopCueButton, TransportCueParameters.Stop),
            (PauseCueButton, TransportCueParameters.Pause),
            (LoadCueButton, TransportCueParameters.Load),
            (ResetCueButton, TransportCueParameters.Reset),
            (GoToCueButton, TransportCueParameters.GoTo),
            (ArmCueButton, TransportCueParameters.Arm),
            (DisarmCueButton, TransportCueParameters.Disarm),
            (DevampCueButton, TransportCueParameters.Devamp),
            (TargetCueButton, TransportCueParameters.Target),
        };

        foreach (var (button, action) in transportButtons)
        {
            button.Command = viewModel.AddTransportCueCommand;
            button.CommandParameter = action;
        }

        ControlCueButton.Command = viewModel.AddCueCommand;
        ControlCueButton.CommandParameter = CueKindParameters.Control;

        PauseAllMenuItem.Command = viewModel.PauseAllCommand;
        ResumeAllMenuItem.Command = viewModel.ResumeAllCommand;
        ResetAllMenuItem.Command = viewModel.ResetAllCommand;
        SettingsMenuItem.Command = viewModel.ShowSettingsCommand;
        ShowWarningsMenuItem.Command = viewModel.ShowWarningsCommand;
        WarningsButton.Command = viewModel.ShowWarningsCommand;
        ShowModeButton.Command = viewModel.ToggleShowModeCommand;
    }

    private void ClearCommands()
    {
        foreach (Button button in new[]
                 {
                     AudioCueButton, FadeCueButton, GroupCueButton, WaitCueButton,
                     MemoCueButton, ControlKindButton, NetworkCueButton, MidiCueButton,
                     StartCueButton, StopCueButton, PauseCueButton, LoadCueButton,
                     ResetCueButton, GoToCueButton, ArmCueButton, DisarmCueButton,
                     DevampCueButton, TargetCueButton, ControlCueButton,
                 })
        {
            button.Command = null;
            button.CommandParameter = null;
        }

        PauseAllMenuItem.Command = null;
        ResumeAllMenuItem.Command = null;
        ResetAllMenuItem.Command = null;
        SettingsMenuItem.Command = null;
        ShowWarningsMenuItem.Command = null;
        WarningsButton.Command = null;
        ShowModeButton.Command = null;
    }
}
