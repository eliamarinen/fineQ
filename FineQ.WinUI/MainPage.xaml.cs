using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using FineQ.Windows.ViewModels;
using FineQ.Windows.Views;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace FineQ_WinUI;

/// <summary>
/// A grid that shows the vertical resize cursor while hovering the inspector
/// splitter. WinUI 3 exposes ProtectedCursor only to derived elements, and it
/// must be assigned after the element is loaded.
/// </summary>
public sealed class SplitterBorder : Grid
{
    public SplitterBorder()
    {
        Loaded += (_, _) =>
            ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeNorthSouth);
    }
}

/// <summary>
/// The shell: transport, notices, cue toolbox, welcome/show content and the
/// inspector. The page binds to the shared <see cref="WorkspaceViewModel"/> that App composes;
/// it never creates a workspace or a core.
/// </summary>
/// <remarks>
/// The child views are created by <see cref="PrepareShell"/> after App has
/// assigned <see cref="App.Workspace"/>. That ordering keeps every view from
/// seeing a null workspace while its x:Bind fields initialize, and it lets the
/// launch surface paint before the engine starts.
/// </remarks>
public sealed partial class MainPage : Page, INotifyPropertyChanged
{
    private const double MinCueListHeight = 96;
    private const double MinInspectorHeight = 200;
    private const double SplitterHeight = 8;

    private bool _shellPrepared;
    private bool _warningsOpen;
    private Window? _settingsWindow;
    private bool _inspectorDragging;
    private double _inspectorDragStartY;
    private double _inspectorDragStartHeight;

    public MainPage()
    {
        InitializeComponent();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>x:Bind source for the shell. App owns the instance.</summary>
    internal WorkspaceViewModel Workspace => App.Workspace;

    /// <summary>True while the cue list and inspector should be on screen.</summary>
    public bool IsShowVisible => App.Workspace is { ShowsWelcome: false };

    /// <summary>True while the core has stopped after an internal fault.</summary>
    public bool HasEngineFault => App.Workspace?.Snapshot?.EngineFaulted == true;

    /// <summary>The recovery banner text, or an empty string when there is none.</summary>
    public string RecoveryText => App.Workspace?.Snapshot?.RecoveryNotice ?? string.Empty;

    /// <summary>True while the recovery banner should be shown.</summary>
    public bool HasRecoveryNotice => RecoveryText.Length > 0;

    /// <summary>
    /// True once the shell views exist. Operator shortcuts are ignored until then.
    /// </summary>
    internal bool IsShellInteractive => _shellPrepared;

    /// <summary>
    /// Builds the shell views. Called once by App, after the core, the output
    /// sink and the workspace exist and before the launch surface is dismissed.
    /// </summary>
    internal void PrepareShell()
    {
        if (_shellPrepared)
        {
            return;
        }

        var workspace = App.Workspace;
        if (workspace is null)
        {
            return;
        }

        // Views inherit the workspace through DataContext, mirroring the WPF
        // shell. x:Bind-based views read App.Workspace directly.
        ShellRoot.DataContext = workspace;

        WelcomeHost.Content = new WelcomeView { DataContext = workspace };
        TransportHost.Content = new TransportBar { DataContext = workspace };
        CueToolsHost.Content = new CueToolsBar { DataContext = workspace };
        CueListHost.Content = new CueListView { DataContext = workspace };
        InspectorHost.Content = new InspectorView { DataContext = workspace };

        workspace.PropertyChanged += OnWorkspacePropertyChanged;
        workspace.ShowSettingsRequested += OnShowSettingsRequested;
        workspace.ShowWarningsRequested += OnShowWarningsRequested;
        workspace.ToggleInspectorRequested += OnToggleInspectorRequested;
        workspace.SelectCuePromptRequested += OnSelectCuePromptRequested;
        workspace.MovePlayheadPromptRequested += OnMovePlayheadPromptRequested;

        _shellPrepared = true;
        ShellRoot.Visibility = Visibility.Visible;

        UpdateChrome();
        UpdateWindowTitle();
        RefreshNotices();
    }

    /// <summary>
    /// Stops the shell before the window goes away: event subscriptions are
    /// removed and the Settings window is closed. App disposes the core and the
    /// sink afterwards.
    /// </summary>
    internal void ShutdownShell()
    {
        var workspace = App.Workspace;
        if (workspace is not null)
        {
            workspace.PropertyChanged -= OnWorkspacePropertyChanged;
            workspace.ShowSettingsRequested -= OnShowSettingsRequested;
            workspace.ShowWarningsRequested -= OnShowWarningsRequested;
            workspace.ToggleInspectorRequested -= OnToggleInspectorRequested;
            workspace.SelectCuePromptRequested -= OnSelectCuePromptRequested;
            workspace.MovePlayheadPromptRequested -= OnMovePlayheadPromptRequested;
        }

        _settingsWindow?.Close();
        _settingsWindow = null;
        _shellPrepared = false;
    }

    private void OnWorkspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(WorkspaceViewModel.ShowsWelcome):
                Notify(nameof(IsShowVisible));
                UpdateChrome();
                break;

            case nameof(WorkspaceViewModel.IsDirty):
                // The dirty marker lives in the window title now; the old
                // status-strip text is gone.
                UpdateWindowTitle();
                break;

            case nameof(WorkspaceViewModel.Snapshot):
                RefreshNotices();
                break;

            case nameof(WorkspaceViewModel.Title):
                UpdateWindowTitle();
                break;
        }
    }

    /// <summary>
    /// Pushes the inline engine-fault and recovery notices. Bindings.Update
    /// refreshes the remaining x:Bind values on the shell.
    /// </summary>
    private void RefreshNotices()
    {
        Notify(nameof(HasEngineFault));
        Notify(nameof(RecoveryText));
        Notify(nameof(HasRecoveryNotice));
        Bindings.Update();
    }

    private void OnDismissRecovery(object sender, RoutedEventArgs e)
    {
        var workspace = App.Workspace;
        if (workspace is null)
        {
            return;
        }

        try
        {
            workspace.Core.ClearRecoveryNotice();
            workspace.Refresh();
        }
        catch (Exception exception)
        {
            workspace.ReportFailure(
                "Couldn’t dismiss the recovery notice: " + exception.Message,
                "INVALID_OPERATION");
        }
    }

    /// <summary>
    /// The welcome surface is pre-show: no transport until a show exists, which
    /// matches the frozen WPF shell.
    /// </summary>
    private void UpdateChrome()
    {
        var welcome = App.Workspace?.ShowsWelcome ?? true;
        TransportHost.Visibility = welcome ? Visibility.Collapsed : Visibility.Visible;
        if (App.Window is MainWindow window)
        {
            window.SetWelcomeMode(welcome);
        }
    }

    private void UpdateWindowTitle()
    {
        if (App.Window is not MainWindow window)
        {
            return;
        }

        var workspace = App.Workspace;
        var title = string.IsNullOrWhiteSpace(workspace?.Title) ? "fineQ" : workspace.Title;
        if (workspace?.IsDirty == true)
        {
            title += " *";
        }

        window.SetTitle(title);
    }

    private void OnShowSettingsRequested(object? sender, EventArgs e)
    {
        var workspace = App.Workspace;
        if (workspace is null)
        {
            return;
        }

        if (_settingsWindow is null)
        {
            var view = new SettingsView { DataContext = workspace };

            // SettingsView is a bare panel. Give the secondary window the same
            // window background the shell uses.
            var host = new Grid
            {
                Background = Application.Current.Resources["WindowBackgroundBrush"] as Brush,
            };
            host.Children.Add(view);

            _settingsWindow = new Window
            {
                Title = "fineQ Settings",
                Content = host,
            };

            FineQ.Windows.Services.WindowIconHelper.Apply(_settingsWindow);

            try
            {
                _settingsWindow.AppWindow.Resize(new SizeInt32(760, 700));
            }
            catch (Exception)
            {
                // A resize failure must not stop Settings from opening.
            }

            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        }

        _settingsWindow.Activate();
    }

    /// <summary>
    /// Cue Warnings is a snapshot built on every request, so a fixed cue
    /// disappears without a separate refresh control.
    /// </summary>
    private async void OnShowWarningsRequested(object? sender, EventArgs e)
    {
        if (_warningsOpen || XamlRoot is null)
        {
            return;
        }

        var workspace = App.Workspace;
        if (workspace is null)
        {
            return;
        }

        var entries = new List<string>();
        foreach (var row in workspace.Cues)
        {
            if (!row.Cue.Broken && row.Cue.Warnings.Length == 0)
            {
                continue;
            }

            var issue = row.Cue.Broken
                ? "Missing target or media"
                : string.Join("; ", row.Cue.Warnings.Where(warning => !string.IsNullOrWhiteSpace(warning)));

            entries.Add(row.Number + "  " + row.Name + "  " + issue);
        }

        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock
        {
            Text = entries.Count switch
            {
                0 => "No broken cues or configuration warnings.",
                1 => "1 cue needs attention.",
                _ => entries.Count + " cues need attention.",
            },
            Style = (Style)Application.Current.Resources["SubheadTextStyle"],
            TextWrapping = TextWrapping.Wrap,
        });

        if (entries.Count > 0)
        {
            panel.Children.Add(new ListView
            {
                ItemsSource = entries,
                MaxHeight = 360,
                SelectionMode = ListViewSelectionMode.None,
            });
        }

        var dialog = new ContentDialog
        {
            Title = "Cue Warnings",
            Content = new ScrollViewer { Content = panel },
            CloseButtonText = "Close",
            XamlRoot = XamlRoot,
        };

        _warningsOpen = true;
        try
        {
            await dialog.ShowAsync();
        }
        catch (Exception)
        {
            // A closing page or a second dialog can abort presentation. The
            // warning list is informational; never surface a nested failure.
        }
        finally
        {
            _warningsOpen = false;
        }
    }

    private bool _inspectorVisible = true;
    private GridLength _savedInspectorHeight = new(1, GridUnitType.Star);
    private bool _cuePromptOpen;

    private void OnToggleInspectorRequested(object? sender, EventArgs e)
    {
        if (ShowRoot.RowDefinitions.Count < 3)
        {
            return;
        }

        _inspectorVisible = !_inspectorVisible;
        if (_inspectorVisible)
        {
            InspectorSplitter.Visibility = Visibility.Visible;
            InspectorHost.Visibility = Visibility.Visible;
            ShowRoot.RowDefinitions[1].Height = new GridLength(SplitterHeight, GridUnitType.Pixel);
            ShowRoot.RowDefinitions[2].Height = _savedInspectorHeight.Value > 0
                ? _savedInspectorHeight
                : new GridLength(1, GridUnitType.Star);
        }
        else
        {
            _savedInspectorHeight = ShowRoot.RowDefinitions[2].Height;
            InspectorSplitter.Visibility = Visibility.Collapsed;
            InspectorHost.Visibility = Visibility.Collapsed;
            ShowRoot.RowDefinitions[1].Height = new GridLength(0, GridUnitType.Pixel);
            ShowRoot.RowDefinitions[2].Height = new GridLength(0, GridUnitType.Pixel);
        }
    }

    private async void OnSelectCuePromptRequested(object? sender, EventArgs e)
    {
        var number = await PromptForCueNumberAsync("Select cue by number", "Enter the cue number.");
        if (!string.IsNullOrWhiteSpace(number))
        {
            App.Workspace?.SelectCueByNumber(number);
        }
    }

    private async void OnMovePlayheadPromptRequested(object? sender, EventArgs e)
    {
        var number = await PromptForCueNumberAsync("Move the playhead to cue number", "Enter the cue number.");
        if (!string.IsNullOrWhiteSpace(number))
        {
            App.Workspace?.MovePlayheadToNumber(number);
        }
    }

    private async System.Threading.Tasks.Task<string?> PromptForCueNumberAsync(string title, string message)
    {
        if (_cuePromptOpen || XamlRoot is null)
        {
            return null;
        }

        var input = new TextBox { PlaceholderText = "Cue number" };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(input);

        var dialog = new ContentDialog
        {
            Title = title,
            Content = panel,
            PrimaryButtonText = "Go",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };

        _cuePromptOpen = true;
        try
        {
            var result = await dialog.ShowAsync();
            return result == ContentDialogResult.Primary
                ? input.Text.Trim()
                : null;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            _cuePromptOpen = false;
        }
    }

    private void OnInspectorSplitterPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (ShowRoot.ActualHeight <= 0)
        {
            return;
        }

        _inspectorDragStartY = e.GetCurrentPoint(ShowRoot).Position.Y;
        _inspectorDragStartHeight = ShowRoot.RowDefinitions[0].ActualHeight;
        _inspectorDragging = InspectorSplitter.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnInspectorSplitterPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_inspectorDragging || ShowRoot.ActualHeight <= 0)
        {
            return;
        }

        var currentY = e.GetCurrentPoint(ShowRoot).Position.Y;
        var delta = currentY - _inspectorDragStartY;

        // Keep the cue list at least 96px and leave room for the inspector's
        // minimum plus the 8px splitter. Never let the upper bound fall
        // below the lower bound, which would make Math.Clamp throw.
        var maxHeight = Math.Max(MinCueListHeight, ShowRoot.ActualHeight - MinInspectorHeight - SplitterHeight);
        var newHeight = Math.Clamp(_inspectorDragStartHeight + delta, MinCueListHeight, maxHeight);

        ShowRoot.RowDefinitions[0].Height = new GridLength(newHeight, GridUnitType.Pixel);
        e.Handled = true;
    }

    private void OnInspectorSplitterPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        EndInspectorDrag();
    }

    private void OnInspectorSplitterPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        EndInspectorDrag();
    }

    private void EndInspectorDrag()
    {
        if (!_inspectorDragging)
        {
            return;
        }

        _inspectorDragging = false;
        InspectorSplitter.ReleasePointerCaptures();
    }

    private void OnInspectorSplitterDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        ShowRoot.RowDefinitions[0].Height = new GridLength(2, GridUnitType.Star);
        e.Handled = true;
    }

    private void Notify([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
