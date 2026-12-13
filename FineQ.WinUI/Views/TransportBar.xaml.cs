using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using uniffi.fineq_ffi;
using FineQ.Windows.ViewModels;

namespace FineQ.Windows.Views;

/// <summary>
/// Values passed to <c>WorkspaceViewModel.AddTransportCueCommand</c>. XAML needed a public
/// static member to build a CommandParameter in the WPF app; the WinUI transport bar wires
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
    public static readonly object Control = KindDto.Control;
}

/// <summary>
/// Header toolbar: GO with the current standby cue, one-click transport-cue creation,
/// transport utilities, Show Mode, warnings and settings.
///
/// Commands are assigned from the workspace when the view attaches, so the control works
/// with whatever DataContext the shell provides and no command binding is evaluated against
/// a null workspace.
/// </summary>
public sealed partial class TransportBar : UserControl, INotifyPropertyChanged
{
    // Double-GO protection: QLab draws a red GO border while a GO is suppressed.
    private static readonly SolidColorBrush GoBlockedBrush =
        new(Color.FromArgb(0xFF, 0xD1, 0x34, 0x38));

    private static readonly SolidColorBrush GoBorderNormalBrush =
        new(Microsoft.UI.Colors.Transparent);

    private readonly HashSet<CueRowViewModel> _subscribedRows = new();

    private WorkspaceViewModel? _viewModel;

    private string _standbyNumber = string.Empty;
    private string _standbyName = "No cue on standby";
    private string _runningLabel = "Idle";
    private Visibility _warningsVisibility = Visibility.Collapsed;

    public TransportBar()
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

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Number of the cue on standby; empty when the playhead is not on a cue.</summary>
    public string StandbyNumber
    {
        get => _standbyNumber;
        private set => SetField(ref _standbyNumber, value);
    }

    /// <summary>Name of the cue on standby, or a hint when nothing is on standby.</summary>
    public string StandbyName
    {
        get => _standbyName;
        private set => SetField(ref _standbyName, value);
    }

    /// <summary>Short running summary, e.g. "3 running" or "Idle".</summary>
    public string RunningLabel
    {
        get => _runningLabel;
        private set => SetField(ref _runningLabel, value);
    }

    /// <summary>Visibility of the warning dot on the warnings button.</summary>
    public Visibility WarningsVisibility
    {
        get => _warningsVisibility;
        private set => SetField(ref _warningsVisibility, value);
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
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.Cues.CollectionChanged += OnCuesChanged;

        AssignCommands(viewModel);
        SyncRowSubscriptions();
        RefreshDerivedState();
    }

    private void DetachFromDataContext()
    {
        if (_viewModel != null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.Cues.CollectionChanged -= OnCuesChanged;
            ClearCommands();
            _viewModel = null;
        }

        foreach (CueRowViewModel row in _subscribedRows)
        {
            row.PropertyChanged -= OnCueRowPropertyChanged;
        }

        _subscribedRows.Clear();
        RefreshDerivedState();
    }

    private void AssignCommands(WorkspaceViewModel viewModel)
    {
        GoButton.Command = viewModel.GoCommand;
        PanicButton.Command = viewModel.PanicCommand;
        StopAllButton.Command = viewModel.StopAllCommand;
        PauseAllButton.Command = viewModel.PauseAllCommand;
        ResumeAllButton.Command = viewModel.ResumeAllCommand;
        ResetAllButton.Command = viewModel.ResetAllCommand;
        ShowModeToggle.Command = viewModel.ToggleShowModeCommand;
        WarningsButton.Command = viewModel.ShowWarningsCommand;
        SettingsButton.Command = viewModel.ShowSettingsCommand;

        var transportButtons = new (AppBarButton Button, object Action)[]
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
    }

    private void ClearCommands()
    {
        GoButton.Command = null;
        PanicButton.Command = null;
        StopAllButton.Command = null;
        PauseAllButton.Command = null;
        ResumeAllButton.Command = null;
        ResetAllButton.Command = null;
        ShowModeToggle.Command = null;
        WarningsButton.Command = null;
        SettingsButton.Command = null;

        foreach (AppBarButton button in new[]
                 {
                     StartCueButton, StopCueButton, PauseCueButton, LoadCueButton,
                     ResetCueButton, GoToCueButton, ArmCueButton, DisarmCueButton,
                     DevampCueButton, TargetCueButton, ControlCueButton,
                 })
        {
            button.Command = null;
            button.CommandParameter = null;
        }
    }

    private void OnCuesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        SyncRowSubscriptions();
        RefreshDerivedState();
    }

    private void SyncRowSubscriptions()
    {
        if (_viewModel?.Cues == null)
        {
            return;
        }

        var present = new HashSet<CueRowViewModel>(_viewModel.Cues);
        foreach (CueRowViewModel row in _subscribedRows.Where(row => !present.Contains(row)).ToList())
        {
            row.PropertyChanged -= OnCueRowPropertyChanged;
            _subscribedRows.Remove(row);
        }

        foreach (CueRowViewModel row in present.Where(row => !_subscribedRows.Contains(row)))
        {
            row.PropertyChanged += OnCueRowPropertyChanged;
            _subscribedRows.Add(row);
        }
    }

    private void OnCueRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CueRowViewModel.IsStandby) or nameof(CueRowViewModel.Number)
            or nameof(CueRowViewModel.Name))
        {
            RefreshDerivedState();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(WorkspaceViewModel.Snapshot):
            case nameof(WorkspaceViewModel.Live):
            case nameof(WorkspaceViewModel.Cues):
            case nameof(WorkspaceViewModel.SelectedCue):
            case nameof(WorkspaceViewModel.Standby):
            case nameof(WorkspaceViewModel.StandbyCue):
            case nameof(WorkspaceViewModel.OutputError):
            case nameof(WorkspaceViewModel.IsPanicking):
            case nameof(WorkspaceViewModel.RunningCount):
            case nameof(WorkspaceViewModel.ShowMode):
                RefreshDerivedState();
                break;
        }
    }

    private void RefreshDerivedState()
    {
        WorkspaceViewModel? viewModel = _viewModel;
        if (viewModel == null)
        {
            StandbyNumber = string.Empty;
            StandbyName = "No cue on standby";
            RunningLabel = "Idle";
            WarningsVisibility = Visibility.Collapsed;
            ShowModeToggle.IsChecked = false;
            GoButton.BorderBrush = GoBorderNormalBrush;
            return;
        }

        CueRowViewModel? standby = viewModel.Standby
            ?? viewModel.Cues.FirstOrDefault(row => row.IsStandby);
        if (standby == null && viewModel.Snapshot?.Playhead is string playhead)
        {
            standby = viewModel.Cues.FirstOrDefault(row => row.Cue.Id == playhead);
        }

        StandbyNumber = standby?.Number ?? string.Empty;
        StandbyName = standby == null
            ? "No cue on standby"
            : (string.IsNullOrWhiteSpace(standby.Name) ? "Untitled cue" : standby.Name);

        RunningLabel = viewModel.RunningCount <= 0
            ? "Idle"
            : viewModel.RunningCount == 1 ? "1 running" : $"{viewModel.RunningCount} running";

        bool hasWarning = viewModel.OutputError != null
            || viewModel.IsPanicking
            || viewModel.Snapshot?.EngineFaulted == true
            || viewModel.Snapshot?.RecoveryNotice != null;
        WarningsVisibility = hasWarning ? Visibility.Visible : Visibility.Collapsed;

        ShowModeToggle.IsChecked = viewModel.ShowMode;

        bool goBlocked = viewModel.Live.GoBlocked || viewModel.Live.Panicking;
        GoButton.BorderBrush = goBlocked ? GoBlockedBrush : GoBorderNormalBrush;
    }

    private void SetField<T>(
        ref T field,
        T value,
        [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
