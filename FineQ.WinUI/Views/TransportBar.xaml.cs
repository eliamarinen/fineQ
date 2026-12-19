using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using uniffi.fineq_ffi;
using FineQ.Windows.ViewModels;

namespace FineQ.Windows.Views;

/// <summary>
/// Header transport: GO with the current standby cue and notes, the Active Cues
/// popover opened from the standby running count, and the trailing Stop All / Panic buttons.
///
/// Commands are assigned from the workspace when the view attaches, so the control works
/// with whatever DataContext the shell provides and no command binding is evaluated against
/// a null workspace.
/// </summary>
public sealed partial class TransportBar : UserControl, INotifyPropertyChanged
{
    // GO border state colours, matching the macOS transport:
    // secondary when idle, green when armed, orange when broken, red when blocked/panicking.
    private static readonly Brush GoReadyBrush =
        CueListTheme.ResolveBrush("GoReadyBrush", 0x30, 0xD1, 0x58);
    private static readonly Brush GoBlockedBrush =
        CueListTheme.ResolveBrush("GoBlockedBrush", 0xFF, 0x45, 0x3A);
    private static readonly Brush GoBrokenBrush =
        CueListTheme.ResolveBrush("GoBrokenBrush", 0xFF, 0x9F, 0x0A);
    private static readonly Brush GoIdleBrush =
        CueListTheme.ResolveBrush("GoIdleBrush", 0xA1, 0xA1, 0xA6);

    private readonly HashSet<CueRowViewModel> _subscribedRows = new();

    private WorkspaceViewModel? _viewModel;

    private string _standbyNumber = string.Empty;
    private string _standbyName = "No cue on standby";
    private string _runningLabel = "Idle";
    private string _notesText = string.Empty;
    private string _outputErrorText = string.Empty;
    private Visibility _warningsVisibility = Visibility.Collapsed;
    private Visibility _brokenVisibility = Visibility.Collapsed;
    private Visibility _panickingVisibility = Visibility.Collapsed;
    private Visibility _goBlockedVisibility = Visibility.Collapsed;
    private Visibility _runningVisibility = Visibility.Collapsed;
    private Visibility _errorVisibility = Visibility.Collapsed;
    private Visibility _notesVisibility = Visibility.Visible;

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

    /// <summary>Notes of the standby cue, shown in the notes strip when there is no error.</summary>
    public string NotesText
    {
        get => _notesText;
        private set => SetField(ref _notesText, value);
    }

    /// <summary>Output error text, shown in place of the notes while non-empty.</summary>
    public string OutputErrorText
    {
        get => _outputErrorText;
        private set => SetField(ref _outputErrorText, value);
    }

    /// <summary>Visibility of the warning indicator state (warnings live in the menus).</summary>
    public Visibility WarningsVisibility
    {
        get => _warningsVisibility;
        private set => SetField(ref _warningsVisibility, value);
    }

    /// <summary>Visibility of the "broken" hint in the standby strip.</summary>
    public Visibility BrokenVisibility
    {
        get => _brokenVisibility;
        private set => SetField(ref _brokenVisibility, value);
    }

    /// <summary>Visibility of the panic state text in the standby strip.</summary>
    public Visibility PanickingVisibility
    {
        get => _panickingVisibility;
        private set => SetField(ref _panickingVisibility, value);
    }

    /// <summary>Visibility of the "GO blocked" text in the standby strip.</summary>
    public Visibility GoBlockedVisibility
    {
        get => _goBlockedVisibility;
        private set => SetField(ref _goBlockedVisibility, value);
    }

    /// <summary>Visibility of the running count in the standby strip.</summary>
    public Visibility RunningVisibility
    {
        get => _runningVisibility;
        private set => SetField(ref _runningVisibility, value);
    }

    /// <summary>Visibility of the optional error row in the notes strip.</summary>
    public Visibility ErrorVisibility
    {
        get => _errorVisibility;
        private set => SetField(ref _errorVisibility, value);
    }

    /// <summary>Visibility of the notes text when no output error is shown.</summary>
    public Visibility NotesVisibility
    {
        get => _notesVisibility;
        private set => SetField(ref _notesVisibility, value);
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
        RunningCountFlyout.Content = new ActiveCuesView { DataContext = viewModel };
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
            RunningCountFlyout.Content = null;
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
        DismissErrorButton.Command = viewModel.DismissErrorCommand;
    }

    private void ClearCommands()
    {
        GoButton.Command = null;
        PanicButton.Command = null;
        StopAllButton.Command = null;
        DismissErrorButton.Command = null;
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
            or nameof(CueRowViewModel.Name) or nameof(CueRowViewModel.IsBroken))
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
            RunningLabel = string.Empty;
            NotesText = string.Empty;
            OutputErrorText = string.Empty;
            WarningsVisibility = Visibility.Collapsed;
            BrokenVisibility = Visibility.Collapsed;
            PanickingVisibility = Visibility.Collapsed;
            GoBlockedVisibility = Visibility.Collapsed;
            RunningVisibility = Visibility.Collapsed;
            ErrorVisibility = Visibility.Collapsed;
            NotesVisibility = Visibility.Visible;
            GoButton.BorderBrush = GoIdleBrush;
            return;
        }

        CueRowViewModel? standby = viewModel.Standby
            ?? viewModel.Cues.FirstOrDefault(row => row.IsStandby);
        if (standby == null && viewModel.Snapshot?.Playhead is string playhead)
        {
            standby = viewModel.Cues.FirstOrDefault(row => row.Cue.Id == playhead);
        }

        CueDto? standbyCue = viewModel.StandbyCue ?? standby?.Cue;
        bool standbyBroken = standbyCue?.Broken == true || standby?.IsBroken == true;

        StandbyNumber = standby?.Number ?? string.Empty;
        StandbyName = standby == null
            ? "No cue on standby"
            : (string.IsNullOrWhiteSpace(standby.Name) ? "Untitled cue" : standby.Name);

        NotesText = standbyCue?.Notes ?? string.Empty;

        OutputErrorText = viewModel.OutputError ?? string.Empty;
        bool hasError = !string.IsNullOrWhiteSpace(OutputErrorText);
        ErrorVisibility = hasError ? Visibility.Visible : Visibility.Collapsed;
        NotesVisibility = hasError ? Visibility.Collapsed : Visibility.Visible;

        BrokenVisibility = standbyBroken ? Visibility.Visible : Visibility.Collapsed;

        bool panicking = viewModel.IsPanicking || viewModel.Live.Panicking;
        bool protection = viewModel.Live.GoBlocked && standbyCue != null;
        bool hasRunning = viewModel.RunningCount > 0;

        // macOS shows only one trailing state: panic, then GO blocked, then count.
        PanickingVisibility = panicking ? Visibility.Visible : Visibility.Collapsed;
        GoBlockedVisibility = !panicking && protection ? Visibility.Visible : Visibility.Collapsed;
        RunningVisibility = !panicking && !protection && hasRunning ? Visibility.Visible : Visibility.Collapsed;
        RunningLabel = hasRunning
            ? (viewModel.RunningCount == 1 ? "1 running" : $"{viewModel.RunningCount} running")
            : string.Empty;

        bool hasWarning = viewModel.OutputError != null
            || viewModel.IsPanicking
            || viewModel.Snapshot?.EngineFaulted == true
            || viewModel.Snapshot?.RecoveryNotice != null;
        WarningsVisibility = hasWarning ? Visibility.Visible : Visibility.Collapsed;

        // Match the macOS GO border: no standby -> gray, protection -> red,
        // broken -> orange, otherwise green. Panicking and armed state are
        // described by the strip text, not by the border color.
        if (standbyCue == null)
        {
            GoButton.BorderBrush = GoIdleBrush;
        }
        else if (protection)
        {
            GoButton.BorderBrush = GoBlockedBrush;
        }
        else if (standbyBroken)
        {
            GoButton.BorderBrush = GoBrokenBrush;
        }
        else
        {
            GoButton.BorderBrush = GoReadyBrush;
        }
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
