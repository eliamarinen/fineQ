#nullable enable

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FineQ.Windows.Services;
using FineQ.Windows.ViewModels;
using FineQ_WinUI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RibbonSpace.Controls;
using uniffi.fineq_ffi;

namespace FineQ.Windows.Views;

/// <summary>
/// Full-window Office-style workspace backstage built on <see cref="RibbonBackstage"/>.
/// Consolidates Info, New, Open/Recent/Import, Save, Save As, Print, Settings, Close Show,
/// and Exit in a single surface beneath the main window title bar.
/// </summary>
public sealed partial class BackstageView : UserControl
{
    private WorkspaceViewModel? _viewModel;

    public BackstageView()
    {
        InitializeComponent();

        DataContextChanged += (_, _) =>
        {
            DetachFromDataContext();
            AttachToDataContext();
            RefreshAll();
        };
        Loaded += (_, _) =>
        {
            AttachToDataContext();
            RefreshAll();
        };
        Unloaded += (_, _) => DetachFromDataContext();
    }

    public event EventHandler? CloseRequested;

    public event EventHandler? ExitRequested;

    /// <summary>Selects the requested backstage page (or keeps the current page) and refreshes data.</summary>
    public void OpenTo(string? itemId = null)
    {
        AttachToDataContext();
        if (!string.IsNullOrEmpty(itemId))
        {
            var match = Backstage.Items.FirstOrDefault(
                i => string.Equals(i.Id, itemId, StringComparison.OrdinalIgnoreCase));
            if (match is not null && match.IsPage)
            {
                Backstage.SelectedItem = match;
            }
        }
        else
        {
            Backstage.EnsureSelection();
        }

        RefreshAll();
        Backstage.FocusSelectedItem();
    }

    public void RefreshAll()
    {
        SyncCommands();
        RefreshInfo();
        RefreshRecentShows();
        PrintPage.RefreshPreview();
    }

    private void AttachToDataContext()
    {
        if (_viewModel is not null)
        {
            return;
        }

        var workspace = DataContext as WorkspaceViewModel ?? App.Workspace;
        if (workspace is null)
        {
            return;
        }

        _viewModel = workspace;
        SettingsPage.DataContext = workspace;
        PrintPage.DataContext = workspace;
        _viewModel.PropertyChanged += OnWorkspacePropertyChanged;
        _viewModel.RecentShows.PropertyChanged += OnRecentChanged;
        _viewModel.RecentShowEntries.CollectionChanged += OnRecentCollectionChanged;
        SyncCommands();
    }

    private void DetachFromDataContext()
    {
        if (_viewModel is null)
        {
            return;
        }

        _viewModel.PropertyChanged -= OnWorkspacePropertyChanged;
        _viewModel.RecentShows.PropertyChanged -= OnRecentChanged;
        _viewModel.RecentShowEntries.CollectionChanged -= OnRecentCollectionChanged;
        _viewModel = null;

        NewItem.Command = null;
        SaveItem.Command = null;
        SaveAsItem.Command = null;
        InfoSaveButton.Command = null;
        InfoSaveAsButton.Command = null;
        BrowseShowButton.Command = null;
    }

    private void SyncCommands()
    {
        var workspace = _viewModel;
        NewItem.Command = workspace?.NewCommand;
        SaveItem.Command = workspace?.SaveCommand;
        SaveAsItem.Command = workspace?.SaveAsCommand;
        InfoSaveButton.Command = workspace?.SaveCommand;
        InfoSaveAsButton.Command = workspace?.SaveAsCommand;
        BrowseShowButton.Command = workspace?.OpenCommand;

        var canSave = workspace is not null && !workspace.ShowsWelcome && !workspace.Snapshot.EngineFaulted;
        SaveItem.IsEnabled = canSave;
        SaveAsItem.IsEnabled = canSave;
        ImportAudioButton.IsEnabled = workspace is not null && !workspace.ShowMode;
    }

    private void OnWorkspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(WorkspaceViewModel.Title)
            or nameof(WorkspaceViewModel.IsDirty)
            or nameof(WorkspaceViewModel.Snapshot)
            or nameof(WorkspaceViewModel.ShowMode))
        {
            SyncCommands();
            RefreshInfo();
            if (ReferenceEquals(Backstage.SelectedItem, PrintItem))
            {
                PrintPage.RefreshPreview();
            }
        }
    }

    private void OnRecentChanged(object? sender, PropertyChangedEventArgs e) => RefreshRecentShows();

    private void OnRecentCollectionChanged(
        object? sender,
        System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => RefreshRecentShows();

    private void RefreshInfo()
    {
        var workspace = _viewModel;
        if (workspace is null)
        {
            return;
        }

        var snapshot = workspace.Snapshot;
        ShowTitleText.Text = string.IsNullOrWhiteSpace(workspace.Title) ? "Untitled Show" : workspace.Title;

        var filePath = snapshot?.FilePath;
        var hasPath = !string.IsNullOrWhiteSpace(filePath);
        ShowPathText.Text = hasPath ? filePath : "Not saved yet";
        RevealFolderButton.Visibility = hasPath ? Visibility.Visible : Visibility.Collapsed;

        var isDirty = workspace.IsDirty;
        SaveStatusText.Text = isDirty ? "Unsaved changes" : (hasPath ? "Saved" : "No unsaved changes");
        SaveStatusBadge.Background = ResolveBrush(isDirty ? "WarningSubtleBrush" : "SuccessSubtleBrush");
        SaveStatusText.Foreground = ResolveBrush(isDirty ? "WarningBrush" : "SuccessBrush");

        EngineFaultText.Visibility = snapshot?.EngineFaulted == true ? Visibility.Visible : Visibility.Collapsed;

        var totalCues = workspace.Cues.Count;
        var audioCues = workspace.Cues.Count(r => r.Cue.Kind == KindDto.Audio);
        var groupCues = workspace.Cues.Count(r => r.IsGroup);
        var warnings = workspace.Cues.Count(r => r.IsBroken || r.Cue.Warnings.Length > 0);

        CueCountText.Text = totalCues.ToString();
        AudioCountText.Text = audioCues.ToString();
        GroupCountText.Text = groupCues.ToString();
        WarningCountText.Text = warnings.ToString();
        WarningCountText.Foreground = ResolveBrush(warnings > 0 ? "WarningBrush" : "TextPrimaryBrush");

        WarningsSummaryText.Text = warnings switch
        {
            0 => "Every cue has the media, targets, and destinations it needs.",
            1 => "1 cue needs attention before showtime.",
            _ => $"{warnings} cues need attention before showtime.",
        };

        var inShowMode = workspace.ShowMode;
        ModeSummaryTitle.Text = inShowMode ? "Show Mode (read-only)" : "Edit Mode";
        ToggleShowModeButton.Content = inShowMode ? "Switch to Edit Mode" : "Switch to Show Mode";
    }

    private void RefreshRecentShows()
    {
        RecentShowsList.Children.Clear();
        var workspace = _viewModel;
        var entries = workspace?.RecentShowEntries;
        if (workspace is null || entries is null || entries.Count == 0)
        {
            NoRecentsText.Visibility = Visibility.Visible;
            ClearRecentButton.IsEnabled = false;
            return;
        }

        NoRecentsText.Visibility = Visibility.Collapsed;
        ClearRecentButton.IsEnabled = true;

        foreach (RecentShowEntry entry in entries)
        {
            var path = entry.Path;
            var contentGrid = new Grid { ColumnSpacing = 12 };
            contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var icon = new FontIcon
            {
                Glyph = "\uE8B7",
                FontSize = 16,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = ResolveBrush("TextSecondaryBrush"),
            };
            Grid.SetColumn(icon, 0);
            contentGrid.Children.Add(icon);

            var textStack = new StackPanel { Spacing = 1 };
            textStack.Children.Add(new TextBlock
            {
                Text = entry.DisplayName,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ResolveBrush("TextPrimaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            textStack.Children.Add(new TextBlock
            {
                Text = path,
                FontSize = 11,
                Foreground = ResolveBrush("TextSecondaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            Grid.SetColumn(textStack, 1);
            contentGrid.Children.Add(textStack);

            var button = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(12, 8, 12, 8),
                Background = ResolveBrush("CardBackgroundFillColorDefaultBrush"),
                BorderBrush = ResolveBrush("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Content = contentGrid,
            };
            button.Click += async (_, _) =>
            {
                if (await workspace.OpenRecentShowAsync(path))
                {
                    CloseRequested?.Invoke(this, EventArgs.Empty);
                }
            };

            RecentShowsList.Children.Add(button);
        }
    }

    private void OnBackstageCloseRequested(object? sender, EventArgs e) =>
        CloseRequested?.Invoke(this, EventArgs.Empty);

    private async void OnBackstageItemInvoked(object? sender, RibbonBackstageItem item)
    {
        if (ReferenceEquals(item, PrintItem))
        {
            PrintPage.RefreshPreview();
            return;
        }

        if (ReferenceEquals(item, InfoItem))
        {
            RefreshInfo();
            return;
        }

        if (ReferenceEquals(item, OpenItem))
        {
            RefreshRecentShows();
            return;
        }

        if (ReferenceEquals(item, CloseShowItem))
        {
            var workspace = _viewModel;
            if (workspace is null)
            {
                return;
            }

            if (await workspace.CloseShowAsync())
            {
                CloseRequested?.Invoke(this, EventArgs.Empty);
            }

            return;
        }

        if (ReferenceEquals(item, ExitItem))
        {
            ExitRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private async void OnImportAudioClick(object sender, RoutedEventArgs e)
    {
        var workspace = _viewModel;
        if (workspace is null)
        {
            return;
        }

        await workspace.ImportAudioFilesWithPickerAsync();
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnClearRecentClick(object sender, RoutedEventArgs e) =>
        _viewModel?.ClearRecentShows();

    private void OnToggleShowModeClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        _viewModel.ShowMode = !_viewModel.ShowMode;
        RefreshInfo();
    }

    private void OnViewWarningsClick(object sender, RoutedEventArgs e)
    {
        var workspace = _viewModel;
        if (workspace is null)
        {
            return;
        }

        CloseRequested?.Invoke(this, EventArgs.Empty);
        if (workspace.ShowWarningsCommand.CanExecute(null))
        {
            workspace.ShowWarningsCommand.Execute(null);
        }
    }

    private async void OnCheckUpdatesClick(object sender, RoutedEventArgs e)
    {
        CheckUpdatesButton.IsEnabled = false;
        try
        {
            await App.CheckForUpdatesNowAsync();
        }
        finally
        {
            CheckUpdatesButton.IsEnabled = true;
        }
    }

    private void OnRevealFolderClick(object sender, RoutedEventArgs e)
    {
        var filePath = _viewModel?.Snapshot?.FilePath;
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        try
        {
            var target = Directory.Exists(filePath) ? filePath : Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(target) && Directory.Exists(target))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{target}\"")
                {
                    UseShellExecute = true,
                });
            }
        }
        catch (Exception ex)
        {
            _viewModel?.ReportFailure("Couldn’t open the show folder: " + ex.Message, "INVALID_OPERATION");
        }
    }

    private static Brush? ResolveBrush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush
            ? brush
            : null;
}
