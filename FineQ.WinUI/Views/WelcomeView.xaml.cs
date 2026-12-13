using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using FineQ.Windows.Services;
using FineQ.Windows.ViewModels;

namespace FineQ.Windows.Views;

/// <summary>
/// First-run / no-show surface: brand, New and Browse, recent shows, and file drop for
/// audio files and portable <c>.fineq</c> shows. Visible only while
/// <c>WorkspaceViewModel.ShowsWelcome</c> is true.
///
/// App hosts this view inside the shell. The view reads the workspace from its DataContext,
/// so it works with the same DataContext the shell gives CueListView and TransportBar.
/// </summary>
public sealed partial class WelcomeView : UserControl, INotifyPropertyChanged
{
    private WorkspaceViewModel? _viewModel;
    private WelcomeRecentItem? _menuEntry;
    private string? _statusMessage;

    public WelcomeView()
    {
        InitializeComponent();

        DataContextChanged += (_, _) =>
        {
            DetachFromDataContext();
            AttachToDataContext();
        };
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

        string? version = typeof(WelcomeView).Assembly.GetName().Version?.ToString(3);
        VersionText.Text = string.IsNullOrEmpty(version) ? string.Empty : $"Version {version}";
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// The workspace's recent-show entries projected for the list. The persisted entry type is
    /// internal to the services layer, so the view exposes only display strings plus the entry
    /// it needs for open, reveal and remove.
    /// </summary>
    public ObservableCollection<WelcomeRecentItem> RecentItems { get; } = new();

    public Visibility RecentsVisibility =>
        RecentItems.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

    public Visibility RecentsEmptyVisibility =>
        RecentItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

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

    public string OutputErrorText => _viewModel?.OutputError ?? string.Empty;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachToDataContext();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        DetachFromDataContext();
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
            UpdateVisibility();
            return;
        }

        _viewModel = viewModel;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.RecentShows.PropertyChanged += OnRecentServiceChanged;
        _viewModel.RecentShowEntries.CollectionChanged += OnRecentEntriesChanged;

        NewShowButton.Command = _viewModel.NewCommand;
        BrowseShowsButton.Command = _viewModel.OpenCommand;
        DismissErrorButton.Command = _viewModel.DismissErrorCommand;

        RaiseRecentPropertyChanged();
        RaisePropertyChanged(nameof(ErrorVisibility));
        RaisePropertyChanged(nameof(OutputErrorText));
        UpdateVisibility();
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

        NewShowButton.Command = null;
        BrowseShowsButton.Command = null;
        DismissErrorButton.Command = null;

        RaiseRecentPropertyChanged();
        RaisePropertyChanged(nameof(ErrorVisibility));
        RaisePropertyChanged(nameof(OutputErrorText));
        Visibility = Visibility.Collapsed;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WorkspaceViewModel.OutputError))
        {
            RaisePropertyChanged(nameof(ErrorVisibility));
            RaisePropertyChanged(nameof(OutputErrorText));
        }
        else if (e.PropertyName == nameof(WorkspaceViewModel.ShowsWelcome))
        {
            UpdateVisibility();
        }
    }

    private void OnRecentServiceChanged(object? sender, PropertyChangedEventArgs e)
    {
        RaiseRecentPropertyChanged();
    }

    private void OnRecentEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RaiseRecentPropertyChanged();
    }

    private void UpdateVisibility()
    {
        Visibility = _viewModel?.ShowsWelcome == true
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void RaiseRecentPropertyChanged()
    {
        RebuildRecentItems();
        RaisePropertyChanged(nameof(RecentsVisibility));
        RaisePropertyChanged(nameof(RecentsEmptyVisibility));
    }

    private void RebuildRecentItems()
    {
        RecentItems.Clear();
        if (_viewModel != null)
        {
            foreach (RecentShowEntry entry in _viewModel.RecentShowEntries)
            {
                RecentItems.Add(new WelcomeRecentItem(entry));
            }
        }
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

    private void OnDismissStatus(object sender, RoutedEventArgs e)
    {
        StatusMessage = null;
    }

    private void OnRecentDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        var item = EntryFrom(e.OriginalSource as DependencyObject)
                   ?? RecentList.SelectedItem as WelcomeRecentItem;
        if (item != null)
        {
            OpenRecent(item.Entry);
        }
    }

    private void OnRecentKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && RecentList.SelectedItem is WelcomeRecentItem item)
        {
            OpenRecent(item.Entry);
            e.Handled = true;
        }
    }

    private void OnRecentContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        var item = EntryFrom(args.OriginalSource as DependencyObject)
                   ?? RecentList.SelectedItem as WelcomeRecentItem;
        if (item == null)
        {
            return;
        }

        _menuEntry = item;
        if (Resources["RecentItemMenu"] is MenuFlyout menu)
        {
            if (args.TryGetPosition(RecentList, out var position))
            {
                menu.ShowAt(RecentList, position);
            }
            else
            {
                menu.ShowAt(RecentList);
            }

            args.Handled = true;
        }
    }

    private static WelcomeRecentItem? EntryFrom(DependencyObject? source)
    {
        DependencyObject? current = source;
        while (current != null)
        {
            if (current is FrameworkElement element && element.DataContext is WelcomeRecentItem item)
            {
                return item;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private void OnOpenRecentMenu(object sender, RoutedEventArgs e)
    {
        OpenRecent(_menuEntry?.Entry);
    }

    private void OnRevealRecentMenu(object sender, RoutedEventArgs e)
    {
        if (_menuEntry?.Entry is not RecentShowEntry entry)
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
        if (_menuEntry?.Entry is RecentShowEntry entry)
        {
            _viewModel?.ForgetRecentShow(entry.Path);
        }
    }

    private void OnClearRecentsMenu(object sender, RoutedEventArgs e)
    {
        _viewModel?.ClearRecentShows();
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        bool accepts = e.DataView.Contains(StandardDataFormats.StorageItems);
        e.AcceptedOperation = accepts ? DataPackageOperation.Copy : DataPackageOperation.None;
        DropOverlay.Visibility = accepts ? Visibility.Visible : Visibility.Collapsed;
        e.Handled = true;
    }

    private void OnDragLeave(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        e.Handled = true;

        var deferral = e.GetDeferral();
        try
        {
            if (_viewModel == null)
            {
                return;
            }

            var items = await e.DataView.GetStorageItemsAsync();
            var paths = new List<string>();
            foreach (var item in items)
            {
                var path = item.Path;
                if (!string.IsNullOrEmpty(path) && (File.Exists(path) || Directory.Exists(path)))
                {
                    paths.Add(path);
                }
            }

            if (paths.Count == 0)
            {
                return;
            }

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
        finally
        {
            deferral.Complete();
        }
    }

    private void RaisePropertyChanged(string propertyName)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

/// <summary>One recent-show row. Only display strings cross the XAML boundary.</summary>
public sealed class WelcomeRecentItem
{
    internal WelcomeRecentItem(RecentShowEntry entry)
    {
        Entry = entry;
    }

    internal RecentShowEntry Entry { get; }

    public string DisplayName => Entry.DisplayName;

    public string Path => Entry.Path;
}
