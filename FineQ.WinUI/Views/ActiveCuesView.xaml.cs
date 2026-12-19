using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using FineQ.Windows.ViewModels;
using uniffi.fineq_ffi;

namespace FineQ.Windows.Views;

/// <summary>
/// Active Cues popover: every running cue with number, name, phase, optional
/// Audition/Paused tags, a progress bar and per-row pause/resume and stop controls.
///
/// Rows are refreshed from <see cref="WorkspaceViewModel.Live"/> when the workspace
/// notifies (Snapshot, Live, RunningCount) and on a lightweight 10 Hz timer, because the
/// workspace polls playback progress without raising PropertyChanged for each tick.
/// Existing row objects are updated in place so the list keeps focus and scroll position.
/// </summary>
public sealed partial class ActiveCuesView : UserControl, INotifyPropertyChanged
{
    private const int ProgressTickMilliseconds = 100;

    private readonly DispatcherTimer _progressTimer;
    private readonly Dictionary<string, CueDto> _cuesById = new(StringComparer.Ordinal);

    private WorkspaceViewModel? _viewModel;
    private Snapshot? _indexedSnapshot;
    private bool _loaded;

    private string _countLabel = "0 running";
    private Visibility _emptyVisibility = Visibility.Visible;
    private Visibility _listVisibility = Visibility.Collapsed;

    public ActiveCuesView()
    {
        InitializeComponent();

        _progressTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(ProgressTickMilliseconds),
        };
        _progressTimer.Tick += (_, _) => RefreshRows();

        DataContextChanged += (_, _) =>
        {
            if (_loaded)
            {
                DetachFromWorkspace();
                AttachToWorkspace();
            }
        };
        Loaded += (_, _) =>
        {
            _loaded = true;
            AttachToWorkspace();
            _progressTimer.Start();
        };
        Unloaded += (_, _) =>
        {
            _loaded = false;
            _progressTimer.Stop();
            DetachFromWorkspace();
        };
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Running cues in workspace order, projected for the row template.</summary>
    public ObservableCollection<ActiveCueRow> Rows { get; } = new();

    /// <summary>Running count label, e.g. "3 running".</summary>
    public string CountLabel
    {
        get => _countLabel;
        private set => SetField(ref _countLabel, value);
    }

    /// <summary>Visibility of the empty-state text when nothing is running.</summary>
    public Visibility EmptyVisibility
    {
        get => _emptyVisibility;
        private set => SetField(ref _emptyVisibility, value);
    }

    /// <summary>Visibility of the scrolling row list when at least one cue is running.</summary>
    public Visibility ListVisibility
    {
        get => _listVisibility;
        private set => SetField(ref _listVisibility, value);
    }

    private WorkspaceViewModel? Workspace
        => DataContext as WorkspaceViewModel ?? FineQ_WinUI.App.Workspace;

    private void AttachToWorkspace()
    {
        if (_viewModel != null)
        {
            return;
        }

        var viewModel = Workspace;
        if (viewModel == null)
        {
            RefreshRows();
            return;
        }

        _viewModel = viewModel;
        _viewModel.PropertyChanged += OnWorkspacePropertyChanged;
        _indexedSnapshot = null;
        _cuesById.Clear();
        RefreshRows();
    }

    private void DetachFromWorkspace()
    {
        if (_viewModel != null)
        {
            _viewModel.PropertyChanged -= OnWorkspacePropertyChanged;
            _viewModel = null;
        }

        _indexedSnapshot = null;
        _cuesById.Clear();
        RefreshRows();
    }

    private void OnWorkspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(WorkspaceViewModel.Snapshot)
            or nameof(WorkspaceViewModel.Live)
            or nameof(WorkspaceViewModel.RunningCount))
        {
            RefreshRows();
        }
    }

    private void RefreshRows()
    {
        WorkspaceViewModel? viewModel = _viewModel;
        if (viewModel == null)
        {
            Rows.Clear();
            CountLabel = "0 running";
            EmptyVisibility = Visibility.Visible;
            ListVisibility = Visibility.Collapsed;
            return;
        }

        IReadOnlyDictionary<string, CueDto> cuesById = GetCueIndex(viewModel);
        RunningDto[] running = viewModel.Live?.Running ?? Array.Empty<RunningDto>();

        var ordered = new List<ActiveCueRow>(running.Length);
        foreach (RunningDto run in running)
        {
            CueDto? cue = null;
            if (cuesById.TryGetValue(run.CueId, out var foundCue))
            {
                cue = foundCue;
            }

            ActiveCueRow? row = FindRow(run.CueId);
            if (row == null)
            {
                row = new ActiveCueRow(run.CueId);
            }

            row.Update(run, cue);
            ordered.Add(row);
        }

        SyncRows(ordered);

        int count = running.Length;
        CountLabel = count == 1 ? "1 running" : $"{count} running";
        EmptyVisibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ListVisibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private IReadOnlyDictionary<string, CueDto> GetCueIndex(WorkspaceViewModel viewModel)
    {
        Snapshot snapshot = viewModel.Snapshot;
        if (ReferenceEquals(_indexedSnapshot, snapshot))
        {
            return _cuesById;
        }

        _indexedSnapshot = snapshot;
        _cuesById.Clear();
        if (snapshot?.Cues != null)
        {
            foreach (CueDto cue in snapshot.Cues)
            {
                _cuesById[cue.Id] = cue;
            }
        }

        return _cuesById;
    }

    private ActiveCueRow? FindRow(string cueId)
    {
        foreach (ActiveCueRow row in Rows)
        {
            if (string.Equals(row.CueId, cueId, StringComparison.Ordinal))
            {
                return row;
            }
        }

        return null;
    }

    private void SyncRows(List<ActiveCueRow> ordered)
    {
        for (int index = 0; index < ordered.Count; index++)
        {
            ActiveCueRow row = ordered[index];
            if (index < Rows.Count && ReferenceEquals(Rows[index], row))
            {
                continue;
            }

            int existingIndex = -1;
            for (int probe = index + 1; probe < Rows.Count; probe++)
            {
                if (ReferenceEquals(Rows[probe], row))
                {
                    existingIndex = probe;
                    break;
                }
            }

            if (existingIndex >= 0)
            {
                Rows.Move(existingIndex, index);
            }
            else
            {
                Rows.Insert(index, row);
            }
        }

        while (Rows.Count > ordered.Count)
        {
            Rows.RemoveAt(Rows.Count - 1);
        }
    }

    private void OnPauseResumeClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ActiveCueRow row || _viewModel == null)
        {
            return;
        }

        if (row.Paused)
        {
            _viewModel.ResumeCue(row.CueId);
        }
        else
        {
            _viewModel.PauseCue(row.CueId);
        }
    }

    private void OnStopClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ActiveCueRow row || _viewModel == null)
        {
            return;
        }

        _viewModel.StopCue(row.CueId);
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
}

/// <summary>
/// One running cue, projected from <see cref="RunningDto"/> plus the matching
/// <see cref="CueDto"/> for its number and name.
/// </summary>
public sealed class ActiveCueRow : INotifyPropertyChanged
{
    private string _number = "-";
    private string _name = "Unknown cue";
    private string _phase = "Action";
    private double _progress;
    private bool _paused;
    private bool _audition;

    public ActiveCueRow(string cueId)
    {
        CueId = cueId;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string CueId { get; }

    public string Number
    {
        get => _number;
        private set => SetField(ref _number, value);
    }

    public string Name
    {
        get => _name;
        private set => SetField(ref _name, value);
    }

    public string Phase
    {
        get => _phase;
        private set => SetField(ref _phase, value);
    }

    /// <summary>Playback progress 0..1, or negative when indeterminate.</summary>
    public double Progress
    {
        get => _progress;
        private set => SetField(ref _progress, value);
    }

    public bool Paused
    {
        get => _paused;
        private set => SetField(ref _paused, value);
    }

    public bool Audition
    {
        get => _audition;
        private set => SetField(ref _audition, value);
    }

    /// <summary>Progress bar value clamped to 0..100.</summary>
    public double ProgressValue => Math.Clamp(_progress * 100.0, 0.0, 100.0);

    /// <summary>True when progress is negative (duration not known).</summary>
    public bool IsIndeterminate => _progress < 0;

    public Visibility AuditionVisibility => _audition ? Visibility.Visible : Visibility.Collapsed;

    public Visibility PausedVisibility => _paused ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Pause glyph while running (E769), play glyph while paused (E768).</summary>
    public string PauseGlyph => _paused ? "\uE768" : "\uE769";

    public string PauseToolTip => _paused ? "Resume this cue" : "Pause this cue";

    public string PauseActionName => (_paused ? "Resume " : "Pause ") + _name;

    public string StopActionName => "Stop " + _name;

    internal void Update(RunningDto running, CueDto? cue)
    {
        string number = cue == null || string.IsNullOrEmpty(cue.Number) ? "-" : cue.Number;
        string name = cue == null
            ? "Unknown cue"
            : (string.IsNullOrEmpty(cue.Name) ? "Untitled cue" : cue.Name);
        string phase = running.Phase == PhaseDto.PreWait ? "Pre-Wait" : "Action";

        SetField(ref _number, number, nameof(Number));
        Phase = phase;

        if (SetField(ref _name, name, nameof(Name)))
        {
            OnPropertyChanged(nameof(PauseActionName));
            OnPropertyChanged(nameof(StopActionName));
        }

        if (SetField(ref _paused, running.Paused, nameof(Paused)))
        {
            OnPropertyChanged(nameof(PausedVisibility));
            OnPropertyChanged(nameof(PauseGlyph));
            OnPropertyChanged(nameof(PauseToolTip));
            OnPropertyChanged(nameof(PauseActionName));
        }

        if (SetField(ref _audition, running.Audition, nameof(Audition)))
        {
            OnPropertyChanged(nameof(AuditionVisibility));
        }

        if (SetField(ref _progress, running.Progress, nameof(Progress)))
        {
            OnPropertyChanged(nameof(ProgressValue));
            OnPropertyChanged(nameof(IsIndeterminate));
        }
    }

    private bool SetField<T>(
        ref T field,
        T value,
        [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }

    private void OnPropertyChanged(string propertyName)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
