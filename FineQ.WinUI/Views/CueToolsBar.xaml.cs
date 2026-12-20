using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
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
    private int _warningCount;
    private string _warningsToolTip = "Show warnings";
    private bool _syncingShowMode;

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
        _viewModel.Cues.CollectionChanged += OnCuesChanged;
        AssignCommands(viewModel);
        RefreshWarnings();
        UpdateShowModeToggle();
    }

    private void DetachFromDataContext()
    {
        if (_viewModel != null)
        {
            _viewModel.PropertyChanged -= OnWorkspacePropertyChanged;
            _viewModel.Cues.CollectionChanged -= OnCuesChanged;
            ClearCommands();
            _viewModel = null;
        }

        WarningCount = 0;
        WarningsVisibility = Visibility.Collapsed;
        WarningsToolTip = "Show warnings";
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Visibility of the warning badge, mirroring the macOS header Warnings button.</summary>
    public Visibility WarningsVisibility
    {
        get => _warningsVisibility;
        private set => SetField(ref _warningsVisibility, value);
    }

    /// <summary>Total count of broken cues, warning cues, and active global warnings.</summary>
    public int WarningCount
    {
        get => _warningCount;
        private set => SetField(ref _warningCount, value);
    }

    public string WarningsToolTip
    {
        get => _warningsToolTip;
        private set => SetField(ref _warningsToolTip, value);
    }

    private void OnCuesChanged(object? sender, NotifyCollectionChangedEventArgs e) => RefreshWarnings();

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
            UpdateShowModeToggle();
        }
    }

    private void UpdateShowModeToggle()
    {
        bool isShowMode = _viewModel?.ShowMode ?? false;
        _syncingShowMode = true;
        try
        {
            ShowModeToggle.SelectedIndex = isShowMode ? 1 : 0;
        }
        finally
        {
            _syncingShowMode = false;
        }

        if (isShowMode)
        {
            ToolTipService.SetToolTip(ShowModeToggle, "Show Mode (view only). Switch to Edit Mode to edit.");
            AutomationProperties.SetHelpText(ShowModeToggle, "Show Mode active; select Edit Mode to edit.");
        }
        else
        {
            ToolTipService.SetToolTip(ShowModeToggle, "Edit Mode. Switch to Show Mode for view only.");
            AutomationProperties.SetHelpText(ShowModeToggle, "Edit Mode active; select Show Mode for view only.");
        }
    }

    private void OnShowModeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingShowMode || _viewModel is null)
        {
            return;
        }

        bool wantShowMode = ShowModeToggle.SelectedIndex == 1;
        if (_viewModel.ShowMode != wantShowMode)
        {
            _viewModel.ShowMode = wantShowMode;
        }
    }

    private void RefreshWarnings()
    {
        var viewModel = _viewModel;
        if (viewModel is null)
        {
            WarningCount = 0;
            WarningsVisibility = Visibility.Collapsed;
            WarningsToolTip = "Show warnings";
            return;
        }

        int count = 0;
        foreach (var row in viewModel.Cues)
        {
            if (row.Cue.Broken || row.Cue.Warnings.Length > 0)
            {
                count++;
            }
        }

        if (viewModel.OutputError != null) count++;
        if (viewModel.IsPanicking) count++;
        if (viewModel.Snapshot.EngineFaulted) count++;
        if (viewModel.Snapshot.RecoveryNotice != null) count++;

        WarningCount = count;
        WarningsVisibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        WarningsToolTip = count switch
        {
            0 => "Show warnings (no issues)",
            1 => "Show warnings (1 issue)",
            _ => $"Show warnings ({count} issues)",
        };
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
    }
}
