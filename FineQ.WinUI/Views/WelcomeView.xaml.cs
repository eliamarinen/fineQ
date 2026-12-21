using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using FineQ.Windows.Services;
using FineQ.Windows.ViewModels;

namespace FineQ.Windows.Views;

/// <summary>
/// First-run / no-show surface: header, filterable grouped recent shows, getting-started
/// actions, and file drop for audio files and portable <c>.fineq</c> shows. Hosted in the
/// dedicated <see cref="WelcomeWindow"/> until a show opens.
/// </summary>
public sealed partial class WelcomeView : UserControl, INotifyPropertyChanged
{
    private WorkspaceViewModel? _viewModel;
    private WelcomeRecentItem? _menuEntry;
    private string? _statusMessage;
    private string _filterText = string.Empty;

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
    /// The workspace's recent-show entries grouped by recency and filtered by the search box.
    /// </summary>
    public ObservableCollection<WelcomeRecentGroup> RecentGroups { get; } = new();

    public Visibility RecentsVisibility =>
        RecentGroups.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

    public Visibility RecentsEmptyVisibility =>
        RecentGroups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    public string EmptyRecentsTitle =>
        HasFilterText ? "No matching shows" : "No recent shows";

    public string EmptyRecentsSubtitle =>
        HasFilterText
            ? "Try a different show name or folder path."
            : "Shows you open will appear here for quick access.";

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

    private bool HasFilterText => !string.IsNullOrWhiteSpace(_filterText);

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
            return;
        }

        _viewModel = viewModel;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.RecentShows.PropertyChanged += OnRecentServiceChanged;
        _viewModel.RecentShowEntries.CollectionChanged += OnRecentEntriesChanged;

        NewShowButton.Command = _viewModel.NewCommand;
        BrowseShowsButton.Command = _viewModel.OpenCommand;
        SettingsLinkButton.Command = _viewModel.ShowSettingsCommand;
        DismissErrorButton.Command = _viewModel.DismissErrorCommand;

        RaiseRecentPropertyChanged();
        RaisePropertyChanged(nameof(ErrorVisibility));
        RaisePropertyChanged(nameof(OutputErrorText));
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
        SettingsLinkButton.Command = null;
        DismissErrorButton.Command = null;

        RaiseRecentPropertyChanged();
        RaisePropertyChanged(nameof(ErrorVisibility));
        RaisePropertyChanged(nameof(OutputErrorText));
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WorkspaceViewModel.OutputError))
        {
            RaisePropertyChanged(nameof(ErrorVisibility));
            RaisePropertyChanged(nameof(OutputErrorText));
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

    private void RaiseRecentPropertyChanged()
    {
        RebuildRecentGroups();
        RaisePropertyChanged(nameof(RecentsVisibility));
        RaisePropertyChanged(nameof(RecentsEmptyVisibility));
        RaisePropertyChanged(nameof(EmptyRecentsTitle));
        RaisePropertyChanged(nameof(EmptyRecentsSubtitle));
    }

    private void RebuildRecentGroups()
    {
        RecentGroups.Clear();
        if (_viewModel == null)
        {
            return;
        }

        var query = _filterText.Trim();
        var today = DateTime.Today;
        var yesterday = today.AddDays(-1);
        var weekStart = today.AddDays(-6);

        var todayItems = new List<WelcomeRecentItem>();
        var yesterdayItems = new List<WelcomeRecentItem>();
        var thisWeekItems = new List<WelcomeRecentItem>();
        var olderItems = new List<WelcomeRecentItem>();

        foreach (RecentShowEntry entry in _viewModel.RecentShowEntries)
        {
            if (query.Length > 0
                && entry.DisplayName.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0
                && entry.Path.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
            {
                continue;
            }

            var modified = ResolveLastModified(entry.Path);
            var item = new WelcomeRecentItem(entry, modified);
            if (modified is { } stamp)
            {
                var date = stamp.Date;
                if (date >= today)
                {
                    todayItems.Add(item);
                }
                else if (date == yesterday)
                {
                    yesterdayItems.Add(item);
                }
                else if (date >= weekStart)
                {
                    thisWeekItems.Add(item);
                }
                else
                {
                    olderItems.Add(item);
                }
            }
            else
            {
                olderItems.Add(item);
            }
        }

        AddGroupIfAny("Today", todayItems);
        AddGroupIfAny("Yesterday", yesterdayItems);
        AddGroupIfAny("This week", thisWeekItems);
        AddGroupIfAny("Older", olderItems);
    }

    private void AddGroupIfAny(string title, List<WelcomeRecentItem> items)
    {
        if (items.Count > 0)
        {
            RecentGroups.Add(new WelcomeRecentGroup(title, items));
        }
    }

    private static DateTime? ResolveLastModified(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                return Directory.GetLastWriteTime(path);
            }

            if (File.Exists(path))
            {
                return File.GetLastWriteTime(path);
            }
        }
        catch (Exception)
        {
            // Timestamps are decorative; skip inaccessible metadata without blocking recents.
        }

        return null;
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
        => StatusMessage = null;

    private void OnRecentFilterChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason is not (AutoSuggestionBoxTextChangeReason.UserInput
            or AutoSuggestionBoxTextChangeReason.ProgrammaticChange))
        {
            return;
        }

        _filterText = sender.Text ?? string.Empty;
        RaiseRecentPropertyChanged();
    }

    private void OnToggleGroup(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: WelcomeRecentGroup group })
        {
            group.IsExpanded = !group.IsExpanded;
        }
    }

    private void OnRecentItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: WelcomeRecentItem item })
        {
            OpenRecent(item.Entry);
        }
    }

    private async void OnImportAudioClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_viewModel == null || FineQ_WinUI.App.Pickers == null)
            {
                return;
            }

            var files = await FineQ_WinUI.App.Pickers.PickAudioFilesAsync();
            if (files.Count == 0)
            {
                return;
            }

            await _viewModel.ImportFilesAsync(files);
            StatusMessage = null;
        }
        catch (Exception exception)
        {
            SetStatus($"Could not import audio files: {exception.Message}");
        }
    }

    private void OnRecentContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        var item = EntryFrom(args.OriginalSource as DependencyObject)
                   ?? (sender as FrameworkElement)?.DataContext as WelcomeRecentItem;
        if (item == null)
        {
            return;
        }

        _menuEntry = item;
        if (Resources["RecentItemMenu"] is MenuFlyout menu && sender is FrameworkElement target)
        {
            if (args.TryGetPosition(target, out var position))
            {
                menu.ShowAt(target, position);
            }
            else
            {
                menu.ShowAt(target);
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

/// <summary>Collapsible recency bucket shown in the Welcome recent-shows list.</summary>
public sealed class WelcomeRecentGroup : INotifyPropertyChanged
{
    private bool _isExpanded = true;

    public WelcomeRecentGroup(string title, IEnumerable<WelcomeRecentItem> items)
    {
        Title = title;
        Items = new ObservableCollection<WelcomeRecentItem>(items);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Title { get; }

    public ObservableCollection<WelcomeRecentItem> Items { get; }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value)
            {
                return;
            }

            _isExpanded = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ItemsVisibility)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ChevronGlyph)));
        }
    }

    public Visibility ItemsVisibility => _isExpanded ? Visibility.Visible : Visibility.Collapsed;

    public string ChevronGlyph => _isExpanded ? "\uE70D" : "\uE76C";
}

/// <summary>One recent-show row. Only display strings cross the XAML boundary.</summary>
public sealed class WelcomeRecentItem
{
    internal WelcomeRecentItem(RecentShowEntry entry, DateTime? lastModified)
    {
        Entry = entry;
        LastModifiedText = lastModified is { } stamp
            ? stamp.ToString("g", CultureInfo.CurrentCulture)
            : string.Empty;

        var trimmed = entry.Path.TrimEnd(
            System.IO.Path.DirectorySeparatorChar,
            System.IO.Path.AltDirectorySeparatorChar);
        var directory = System.IO.Path.GetDirectoryName(trimmed);
        DirectoryPath = string.IsNullOrWhiteSpace(directory) ? entry.Path : directory;
    }

    internal RecentShowEntry Entry { get; }

    public string DisplayName => Entry.DisplayName;

    public string Path => Entry.Path;

    public string DirectoryPath { get; }

    public string LastModifiedText { get; }
}
