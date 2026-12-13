using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using uniffi.fineq_ffi;
using FineQ.Windows.ViewModels;

namespace FineQ.Windows.Views
{
    /// <summary>
    /// Values passed to <c>WorkspaceViewModel.AddTransportCueCommand</c>. XAML needs a public
    /// static member to build a <c>CommandParameter</c>, so the internal generated enum values
    /// are exposed as <see cref="object"/> fields.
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
    /// </summary>
    public partial class TransportBar : UserControl, INotifyPropertyChanged
    {
        private WorkspaceViewModel? _viewModel;
        private readonly HashSet<CueRowViewModel> _subscribedRows = new();

        private string _standbyNumber = string.Empty;
        private string _standbyName = "No cue on standby";
        private string _runningLabel = "Idle";
        private Visibility _warningsVisibility = Visibility.Collapsed;

        public TransportBar()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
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

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            DetachFromDataContext();
            AttachToDataContext();
        }

        private void AttachToDataContext()
        {
            if (_viewModel != null || !(DataContext is WorkspaceViewModel viewModel))
            {
                return;
            }

            _viewModel = viewModel;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            if (_viewModel.Cues is INotifyCollectionChanged collection)
            {
                collection.CollectionChanged += OnCuesChanged;
            }

            SyncRowSubscriptions();
            RefreshDerivedState();
        }

        private void DetachFromDataContext()
        {
            if (_viewModel != null)
            {
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
                if (_viewModel.Cues is INotifyCollectionChanged collection)
                {
                    collection.CollectionChanged -= OnCuesChanged;
                }
                _viewModel = null;
            }

            foreach (CueRowViewModel row in _subscribedRows)
            {
                row.PropertyChanged -= OnCueRowPropertyChanged;
            }
            _subscribedRows.Clear();
            RefreshDerivedState();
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
                return;
            }

            CueRowViewModel? standby = viewModel.Standby
                ?? viewModel.Cues?.FirstOrDefault(row => row.IsStandby);
            if (standby == null && viewModel.Snapshot?.Playhead is string playhead)
            {
                standby = viewModel.Cues?.FirstOrDefault(row => row.Cue.Id == playhead);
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
        }

        private void SetField<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
            {
                return;
            }

            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
