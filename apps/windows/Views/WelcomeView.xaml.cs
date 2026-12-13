using System;
using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FineQ.Windows.Services;
using FineQ.Windows.ViewModels;

namespace FineQ.Windows.Views
{
    /// <summary>
    /// First-run / no-show surface: brand, New and Browse, recent shows, and file drop for
    /// audio files and portable <c>.fineq</c> shows. Visible only while
    /// <c>WorkspaceViewModel.ShowsWelcome</c> is true.
    /// </summary>
    public partial class WelcomeView : UserControl, INotifyPropertyChanged
    {
        private readonly RelayCommand _dismissStatusCommand;
        private WorkspaceViewModel? _viewModel;
        private string? _statusMessage;

        public WelcomeView()
        {
            InitializeComponent();
            _dismissStatusCommand = new RelayCommand(() => StatusMessage = null);

            DataContextChanged += OnDataContextChanged;
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;

            string? version = typeof(WelcomeView).Assembly.GetName().Version?.ToString(3);
            VersionText.Text = string.IsNullOrEmpty(version) ? string.Empty : $"Version {version}";
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>
        /// The workspace's recent-show entries. Exposed as <see cref="IEnumerable"/> because the
        /// persisted entry type is internal; the underlying observable collection still drives
        /// live list updates.
        /// </summary>
        public IEnumerable Recents =>
            _viewModel is null ? (IEnumerable)Array.Empty<object>() : _viewModel.RecentShowEntries;

        public Visibility RecentsVisibility =>
            RecentCount == 0 ? Visibility.Collapsed : Visibility.Visible;

        public Visibility RecentsEmptyVisibility =>
            RecentCount == 0 ? Visibility.Visible : Visibility.Collapsed;

        public ICommand DismissStatusCommand => _dismissStatusCommand;

        public string? StatusMessage
        {
            get => _statusMessage;
            private set
            {
                if (_statusMessage == value)
                {
                    return;
                }
                _statusMessage = value;
                RaisePropertyChanged(nameof(StatusMessage));
                RaisePropertyChanged(nameof(StatusVisibility));
            }
        }

        public Visibility StatusVisibility =>
            string.IsNullOrWhiteSpace(StatusMessage) ? Visibility.Collapsed : Visibility.Visible;

        public Visibility ErrorVisibility =>
            string.IsNullOrWhiteSpace(_viewModel?.OutputError) ? Visibility.Collapsed : Visibility.Visible;

        private int RecentCount => _viewModel?.RecentShowEntries.Count ?? 0;

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            AttachToDataContext();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            DetachFromDataContext();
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
            _viewModel.RecentShows.PropertyChanged += OnRecentServiceChanged;
            _viewModel.RecentShowEntries.CollectionChanged += OnRecentEntriesChanged;

            RaisePropertyChanged(nameof(Recents));
            RaisePropertyChanged(nameof(RecentsVisibility));
            RaisePropertyChanged(nameof(RecentsEmptyVisibility));
            RaisePropertyChanged(nameof(ErrorVisibility));
        }

        private void DetachFromDataContext()
        {
            if (_viewModel == null)
            {
                return;
            }

            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.RecentShows.PropertyChanged -= OnRecentServiceChanged;
            _viewModel.RecentShowEntries.CollectionChanged -= OnRecentEntriesChanged;
            _viewModel = null;

            RaisePropertyChanged(nameof(Recents));
            RaisePropertyChanged(nameof(RecentsVisibility));
            RaisePropertyChanged(nameof(RecentsEmptyVisibility));
            RaisePropertyChanged(nameof(ErrorVisibility));
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(WorkspaceViewModel.OutputError))
            {
                RaisePropertyChanged(nameof(ErrorVisibility));
            }
        }

        private void OnRecentServiceChanged(object? sender, PropertyChangedEventArgs e)
        {
            RaisePropertyChanged(nameof(RecentsVisibility));
            RaisePropertyChanged(nameof(RecentsEmptyVisibility));
        }

        private void OnRecentEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            RaisePropertyChanged(nameof(RecentsVisibility));
            RaisePropertyChanged(nameof(RecentsEmptyVisibility));
        }

        private void OpenRecent(RecentShowEntry? entry)
        {
            if (entry == null || _viewModel == null)
            {
                return;
            }

            try
            {
                if (!_viewModel.OpenShow(entry.Path))
                {
                    SetStatus($"Could not open '{entry.DisplayName}'.");
                }
            }
            catch (Exception exception)
            {
                SetStatus($"Could not open '{entry.DisplayName}': {exception.Message}");
            }
        }

        private void SetStatus(string message)
        {
            StatusMessage = message;
        }

        private void OnRecentDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (RecentList.SelectedItem is RecentShowEntry entry)
            {
                OpenRecent(entry);
            }
        }

        private void OnRecentKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && RecentList.SelectedItem is RecentShowEntry entry)
            {
                OpenRecent(entry);
                e.Handled = true;
            }
        }

        private static RecentShowEntry? EntryFromMenu(object sender)
        {
            return (sender as FrameworkElement)?.DataContext as RecentShowEntry;
        }

        private void OnOpenRecentMenu(object sender, RoutedEventArgs e)
        {
            OpenRecent(EntryFromMenu(sender));
        }

        private void OnRevealRecentMenu(object sender, RoutedEventArgs e)
        {
            if (!(EntryFromMenu(sender) is RecentShowEntry entry))
            {
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{entry.Path}\"")
                {
                    UseShellExecute = true,
                });
            }
            catch (Exception exception)
            {
                SetStatus($"Could not show '{entry.DisplayName}' in Explorer: {exception.Message}");
            }
        }

        private void OnRemoveRecentMenu(object sender, RoutedEventArgs e)
        {
            if (EntryFromMenu(sender) is RecentShowEntry entry)
            {
                _viewModel?.ForgetRecentShow(entry.Path);
            }
        }

        private void OnClearRecentsMenu(object sender, RoutedEventArgs e)
        {
            _viewModel?.ClearRecentShows();
        }

        private static string[] DroppedPaths(DragEventArgs e)
        {
            return e.Data.GetDataPresent(DataFormats.FileDrop)
                && e.Data.GetData(DataFormats.FileDrop) is string[] paths
                    ? paths.Where(path => File.Exists(path) || Directory.Exists(path)).ToArray()
                    : Array.Empty<string>();
        }

        private void OnDragOver(object sender, DragEventArgs e)
        {
            bool accepts = DroppedPaths(e).Length > 0;
            e.Effects = accepts ? DragDropEffects.Copy : DragDropEffects.None;
            DropOverlay.Visibility = accepts ? Visibility.Visible : Visibility.Collapsed;
            e.Handled = true;
        }

        private void OnDragLeave(object sender, DragEventArgs e)
        {
            DropOverlay.Visibility = Visibility.Collapsed;
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            DropOverlay.Visibility = Visibility.Collapsed;
            e.Handled = true;

            if (_viewModel == null)
            {
                return;
            }

            string[] paths = DroppedPaths(e);
            if (paths.Length == 0)
            {
                return;
            }

            try
            {
                // The workspace classifies the drop: a single .fineq opens, audio becomes cues in
                // the current (or new) show, and unsupported files are reported through
                // OutputError. Recents are updated by OpenShow itself.
                _viewModel.ImportFiles(paths);
                StatusMessage = null;
            }
            catch (Exception exception)
            {
                SetStatus($"Could not open the dropped files: {exception.Message}");
            }
        }

        private void RaisePropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        private sealed class RelayCommand : ICommand
        {
            private readonly Action _execute;

            public RelayCommand(Action execute)
            {
                _execute = execute;
            }

            public event EventHandler? CanExecuteChanged
            {
                add { }
                remove { }
            }

            public bool CanExecute(object? parameter) => true;

            public void Execute(object? parameter) => _execute();
        }
    }
}
