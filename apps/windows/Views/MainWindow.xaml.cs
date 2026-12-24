using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using FineQ.Windows.Services;
using FineQ.Windows.ViewModels;

namespace FineQ.Windows.Views;

/// <summary>
/// Shell window: Fluent.Ribbon chrome, welcome/show content, and Cue Tools contextual tabs.
/// The DataContext is set by App to the shared <see cref="WorkspaceViewModel"/>; this window
/// never creates one.
/// </summary>
/// <remarks>
/// Operator keys are matched through <see cref="WorkspaceViewModel.Keyboard"/> and executed as
/// WorkspaceViewModel commands, so remapping in Keyboard Settings applies everywhere and no
/// shortcut is hard-coded here. Text entry controls and the shortcut recorder keep their keys.
/// The shell also hosts the Settings and Warnings auxiliary windows requested by the shared
/// view model; both bind back to the same workspace instance.
/// </remarks>
public partial class MainWindow : Fluent.RibbonWindow
{
    public static readonly DependencyProperty RememberTabAcrossCuesProperty = DependencyProperty.Register(
        nameof(RememberTabAcrossCues),
        typeof(bool),
        typeof(MainWindow),
        new PropertyMetadata(true, OnRememberTabAcrossCuesChanged));

    private readonly CueEditorView _cueEditor = new();
    private readonly RibbonPreferences _ribbonPreferences = new();
    private bool _closeConfirmed;
    private bool _firstLaunchPromptShown;
    private bool _applyingContextualTabs;
    private string? _lastCueId;
    private string? _lastContextualTabKey;
    private WorkspaceViewModel? _subscribedWorkspace;
    private Window? _settingsWindow;
    private Window? _warningsWindow;

    public MainWindow()
    {
        InitializeComponent();
        RememberTabAcrossCues = _ribbonPreferences.RememberTabAcrossCues;
        HostCueEditorTabs();
        _cueEditor.EditorTabsUpdated += OnEditorTabsUpdated;
        MainRibbon.SelectedTabChanged += OnRibbonTabChanged;
        Loaded += OnMainWindowLoaded;
        DataContextChanged += OnDataContextChanged;
    }

    public bool RememberTabAcrossCues
    {
        get => (bool)GetValue(RememberTabAcrossCuesProperty);
        set => SetValue(RememberTabAcrossCuesProperty, value);
    }

    private static void OnRememberTabAcrossCuesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is MainWindow window && e.NewValue is bool remember)
        {
            window._ribbonPreferences.RememberTabAcrossCues = remember;
            if (window._ribbonPreferences.HasCompletedFirstLaunchPrompt)
            {
                window._ribbonPreferences.Save();
            }
        }
    }

    private void HostCueEditorTabs()
    {
        BasicsHost.Content = _cueEditor.DetachTabContent("BasicsTab");
        TriggersHost.Content = _cueEditor.DetachTabContent("TriggersTab");
        AudioIoHost.Content = _cueEditor.DetachTabContent("AudioIoTab");
        AudioTimeHost.Content = _cueEditor.DetachTabContent("AudioTimeTab");
        AudioLevelsHost.Content = _cueEditor.DetachTabContent("AudioLevelsTab");
        FadeCurveHost.Content = _cueEditor.DetachTabContent("FadeCurveTab");
        FadeLevelsHost.Content = _cueEditor.DetachTabContent("FadeLevelsTab");
        GroupModeHost.Content = _cueEditor.DetachTabContent("GroupModeTab");
        GroupPlaylistHost.Content = _cueEditor.DetachTabContent("GroupPlaylistTab");
        GroupTimelineHost.Content = _cueEditor.DetachTabContent("GroupTimelineTab");
        SettingsHost.Content = _cueEditor.DetachTabContent("SettingsTab");
    }

    private void OnCloseBackstageClick(object sender, RoutedEventArgs e)
    {
        if (FileBackstage is not null)
        {
            FileBackstage.IsOpen = false;
        }
    }

    private void OnDuplicateCue(object sender, RoutedEventArgs e)
    {
        if (DataContext is WorkspaceViewModel workspace)
        {
            workspace.DuplicateCue();
        }
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        => AttachWorkspace(e.NewValue as WorkspaceViewModel);

    private void AttachWorkspace(WorkspaceViewModel? workspace)
    {
        if (ReferenceEquals(_subscribedWorkspace, workspace))
        {
            UpdateContextualCueTarget();
            return;
        }

        var previous = _subscribedWorkspace;
        if (previous is not null)
        {
            previous.ShowSettingsRequested -= OnShowSettingsRequested;
            previous.ShowWarningsRequested -= OnShowWarningsRequested;
            previous.PropertyChanged -= OnWorkspacePropertyChanged;
        }

        _subscribedWorkspace = workspace;
        if (workspace is not null)
        {
            workspace.ShowSettingsRequested += OnShowSettingsRequested;
            workspace.ShowWarningsRequested += OnShowWarningsRequested;
            workspace.PropertyChanged += OnWorkspacePropertyChanged;
        }

        _cueEditor.SetWorkspace(workspace);
        UpdateContextualCueTarget();

        // The warnings list is a snapshot; rebuild it for the new show on the next request.
        _warningsWindow?.Close();

        if (_settingsWindow is not null)
        {
            _settingsWindow.DataContext = workspace;

            if (_settingsWindow.Content is FrameworkElement settingsContent)
            {
                settingsContent.DataContext = workspace;
            }
        }
    }

    private void OnWorkspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        var name = e.PropertyName;
        if (string.IsNullOrEmpty(name)
            || name == nameof(WorkspaceViewModel.SelectedCue)
            || name == nameof(WorkspaceViewModel.EditingCue)
            || name == nameof(WorkspaceViewModel.Snapshot)
            || name == nameof(WorkspaceViewModel.ShowMode))
        {
            UpdateContextualCueTarget();
        }
    }

    private void OnMainWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (_firstLaunchPromptShown || _ribbonPreferences.HasCompletedFirstLaunchPrompt)
        {
            return;
        }

        _firstLaunchPromptShown = true;
        Dispatcher.BeginInvoke(new Action(ShowFirstLaunchRibbonPrompt));
    }

    private void ShowFirstLaunchRibbonPrompt()
    {
        var dialog = new Window
        {
            Title = "Ribbon Behavior",
            Owner = this,
            Width = 460,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };

        if (TryFindResource("FineQWindowStyle") is Style windowStyle)
        {
            dialog.Style = windowStyle;
        }

        var root = new StackPanel { Margin = new Thickness(22) };

        root.Children.Add(new TextBlock
        {
            Text = "Remember your ribbon tab when switching cues?",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        });

        root.Children.Add(new TextBlock
        {
            Text = "When you select a cue, its editor pages appear as contextual tabs under Cue Tools. " +
                   "Choose whether switching to another cue keeps the same tab open (for example, staying on Levels or Triggers) or returns to Home.",
            Margin = new Thickness(0, 10, 0, 14),
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.85,
        });

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        var resetButton = new Button
        {
            Content = "Reset to Home",
            MinWidth = 112,
            Margin = new Thickness(0, 0, 8, 0),
        };

        var rememberButton = new Button
        {
            Content = "Remember Tab",
            MinWidth = 118,
            IsDefault = true,
        };

        void ApplyChoice(bool remember)
        {
            _ribbonPreferences.RememberTabAcrossCues = remember;
            _ribbonPreferences.HasCompletedFirstLaunchPrompt = true;
            _ribbonPreferences.Save();
            RememberTabAcrossCues = remember;
            dialog.Close();
        }

        resetButton.Click += (_, _) => ApplyChoice(false);
        rememberButton.Click += (_, _) => ApplyChoice(true);

        actions.Children.Add(resetButton);
        actions.Children.Add(rememberButton);
        root.Children.Add(actions);

        root.Children.Add(new TextBlock
        {
            Text = "You can change this anytime under View → Remember Tab.",
            FontSize = 11,
            Opacity = 0.65,
            Margin = new Thickness(0, 12, 0, 0),
        });

        dialog.Content = root;
        dialog.ShowDialog();
    }

    private void OnRibbonTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_applyingContextualTabs)
        {
            return;
        }

        _lastContextualTabKey = GetContextualTabKey(MainRibbon.SelectedTabItem);
    }

    private string? GetContextualTabKey(Fluent.RibbonTabItem? tab)
    {
        if (ReferenceEquals(tab, BasicsRibbonTab)) return "Basics";
        if (ReferenceEquals(tab, TriggersRibbonTab)) return "Triggers";
        if (ReferenceEquals(tab, AudioIoRibbonTab)) return "I/O";
        if (ReferenceEquals(tab, AudioTimeRibbonTab)) return "Time & Loops";
        if (ReferenceEquals(tab, AudioLevelsRibbonTab)) return "Levels";
        if (ReferenceEquals(tab, FadeCurveRibbonTab)) return "Curve";
        if (ReferenceEquals(tab, FadeLevelsRibbonTab)) return "Levels";
        if (ReferenceEquals(tab, GroupModeRibbonTab)) return "Mode";
        if (ReferenceEquals(tab, GroupPlaylistRibbonTab)) return "Playlist";
        if (ReferenceEquals(tab, GroupTimelineRibbonTab)) return "Timeline";
        if (ReferenceEquals(tab, SettingsRibbonTab)) return "Settings";
        return null;
    }

    private Fluent.RibbonTabItem? FindVisibleContextualTab(string key) => key switch
    {
        "Basics" when BasicsRibbonTab.Visibility == Visibility.Visible => BasicsRibbonTab,
        "Triggers" when TriggersRibbonTab.Visibility == Visibility.Visible => TriggersRibbonTab,
        "I/O" when AudioIoRibbonTab.Visibility == Visibility.Visible => AudioIoRibbonTab,
        "Time & Loops" when AudioTimeRibbonTab.Visibility == Visibility.Visible => AudioTimeRibbonTab,
        "Levels" when AudioLevelsRibbonTab.Visibility == Visibility.Visible => AudioLevelsRibbonTab,
        "Levels" when FadeLevelsRibbonTab.Visibility == Visibility.Visible => FadeLevelsRibbonTab,
        "Curve" when FadeCurveRibbonTab.Visibility == Visibility.Visible => FadeCurveRibbonTab,
        "Mode" when GroupModeRibbonTab.Visibility == Visibility.Visible => GroupModeRibbonTab,
        "Playlist" when GroupPlaylistRibbonTab.Visibility == Visibility.Visible => GroupPlaylistRibbonTab,
        "Timeline" when GroupTimelineRibbonTab.Visibility == Visibility.Visible => GroupTimelineRibbonTab,
        "Settings" when SettingsRibbonTab.Visibility == Visibility.Visible => SettingsRibbonTab,
        _ => null,
    };

    private void UpdateContextualCueTarget()
    {
        var nextCue = _subscribedWorkspace is null
            ? null
            : _subscribedWorkspace.EditingCue ?? _subscribedWorkspace.SelectedCue?.Cue;
        var nextCueId = nextCue?.Id;
        var cueChanged = !string.Equals(nextCueId, _lastCueId, StringComparison.Ordinal);
        _lastCueId = nextCueId;

        _cueEditor.Cue = nextCue;
        _cueEditor.IsReadOnly = _subscribedWorkspace?.ShowMode ?? false;
        ApplyContextualTabState(cueChanged);
    }

    private void OnEditorTabsUpdated(object? sender, EventArgs e) => ApplyContextualTabState(cueChanged: false);

    private void ApplyContextualTabState(bool cueChanged)
    {
        var state = _cueEditor.GetTabState();
        var dataContext = _cueEditor.EditorDataContext;

        _applyingContextualTabs = true;
        try
        {
            BasicsHost.DataContext = dataContext;
            TriggersHost.DataContext = dataContext;
            AudioIoHost.DataContext = dataContext;
            AudioTimeHost.DataContext = dataContext;
            AudioLevelsHost.DataContext = dataContext;
            FadeCurveHost.DataContext = dataContext;
            FadeLevelsHost.DataContext = dataContext;
            GroupModeHost.DataContext = dataContext;
            GroupPlaylistHost.DataContext = dataContext;
            GroupTimelineHost.DataContext = dataContext;
            SettingsHost.DataContext = dataContext;

            CueToolsGroup.Visibility = state.HasCue ? Visibility.Visible : Visibility.Collapsed;
            BasicsRibbonTab.Visibility = state.Basics ? Visibility.Visible : Visibility.Collapsed;
            TriggersRibbonTab.Visibility = state.Triggers ? Visibility.Visible : Visibility.Collapsed;
            AudioIoRibbonTab.Visibility = state.AudioIo ? Visibility.Visible : Visibility.Collapsed;
            AudioTimeRibbonTab.Visibility = state.AudioTime ? Visibility.Visible : Visibility.Collapsed;
            AudioLevelsRibbonTab.Visibility = state.AudioLevels ? Visibility.Visible : Visibility.Collapsed;
            FadeCurveRibbonTab.Visibility = state.FadeCurve ? Visibility.Visible : Visibility.Collapsed;
            FadeLevelsRibbonTab.Visibility = state.FadeLevels ? Visibility.Visible : Visibility.Collapsed;
            GroupModeRibbonTab.Visibility = state.GroupMode ? Visibility.Visible : Visibility.Collapsed;
            GroupPlaylistRibbonTab.Visibility = state.GroupPlaylist ? Visibility.Visible : Visibility.Collapsed;
            GroupTimelineRibbonTab.Visibility = state.GroupTimeline ? Visibility.Visible : Visibility.Collapsed;
            GroupTimelineRibbonTab.Header = state.GroupTimelineHeader;
            SettingsRibbonTab.Visibility = state.Settings ? Visibility.Visible : Visibility.Collapsed;

            if (!state.HasCue)
            {
                if (GetContextualTabKey(MainRibbon.SelectedTabItem) is not null)
                {
                    MainRibbon.SelectedTabItem = HomeRibbonTab;
                }
            }
            else if (cueChanged)
            {
                if (RememberTabAcrossCues && _lastContextualTabKey is not null)
                {
                    MainRibbon.SelectedTabItem =
                        FindVisibleContextualTab(_lastContextualTabKey) ?? BasicsRibbonTab;
                }
                else if (!RememberTabAcrossCues && GetContextualTabKey(MainRibbon.SelectedTabItem) is not null)
                {
                    MainRibbon.SelectedTabItem = HomeRibbonTab;
                    _lastContextualTabKey = null;
                }
            }
            else if (MainRibbon.SelectedTabItem is Fluent.RibbonTabItem selected
                     && selected.Visibility != Visibility.Visible)
            {
                MainRibbon.SelectedTabItem =
                    RememberTabAcrossCues && _lastContextualTabKey is not null
                        ? FindVisibleContextualTab(_lastContextualTabKey) ?? BasicsRibbonTab
                        : HomeRibbonTab;
            }
        }
        finally
        {
            _applyingContextualTabs = false;
        }
    }

    private void OnShowSettingsRequested(object? sender, EventArgs e)
    {
        var workspace = _subscribedWorkspace ?? DataContext as WorkspaceViewModel;
        if (workspace is null)
        {
            return;
        }

        if (_settingsWindow is null)
        {
            var host = CreateToolWindow("Settings", 720, 660);
            host.DataContext = workspace;
            host.Content = new SettingsView { DataContext = workspace };
            host.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow = host;
        }

        if (_settingsWindow.WindowState == WindowState.Minimized)
        {
            _settingsWindow.WindowState = WindowState.Normal;
        }

        if (!_settingsWindow.IsVisible)
        {
            _settingsWindow.Show();
        }

        _settingsWindow.Activate();
    }

    private void OnShowWarningsRequested(object? sender, EventArgs e)
    {
        var workspace = _subscribedWorkspace ?? DataContext as WorkspaceViewModel;
        if (workspace is null)
        {
            return;
        }

        if (_warningsWindow is null)
        {
            var host = CreateToolWindow("Cue Warnings", 760, 480);
            host.Closed += (_, _) => _warningsWindow = null;
            _warningsWindow = host;
        }

        // Rebuild on every request so a fixed cue disappears without a separate refresh UI.
        _warningsWindow.DataContext = workspace;
        _warningsWindow.Content = BuildWarningsContent(workspace, _warningsWindow);

        if (_warningsWindow.WindowState == WindowState.Minimized)
        {
            _warningsWindow.WindowState = WindowState.Normal;
        }

        if (!_warningsWindow.IsVisible)
        {
            _warningsWindow.Show();
        }

        _warningsWindow.Activate();
    }

    private Window CreateToolWindow(string title, double width, double height)
    {
        var window = new Window
        {
            Title = title,
            Owner = this,
            Width = width,
            Height = height,
            MinWidth = 600,
            MinHeight = 420,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };

        if (TryFindResource("FineQWindowStyle") is Style style)
        {
            window.Style = style;
        }

        return window;
    }

    private FrameworkElement BuildWarningsContent(WorkspaceViewModel workspace, Window host)
    {
        var entries = workspace.Cues
            .Where(row => row.IsBroken || row.Cue.Warnings.Length > 0)
            .Select(row => new ShellWarningEntry(row))
            .ToList();

        var panel = new DockPanel
        {
            LastChildFill = true,
            Margin = new Thickness(16),
            DataContext = workspace,
        };

        var header = new StackPanel();
        var summary = new TextBlock
        {
            Text = entries.Count == 0
                ? "No broken cues or configuration warnings."
                : entries.Count == 1
                    ? "1 cue needs attention."
                    : $"{entries.Count} cues need attention.",
        };

        if (TryFindResource("SubheadTextStyle") is Style subheadStyle)
        {
            summary.Style = subheadStyle;
        }

        header.Children.Add(summary);

        if (entries.Count > 0)
        {
            var hint = new TextBlock
            {
                Text = "Double-click a row (or select it and choose Select Cue) to jump to the cue.",
                Margin = new Thickness(0, 4, 0, 0),
            };

            if (TryFindResource("CaptionTextStyle") is Style captionStyle)
            {
                hint.Style = captionStyle;
            }

            header.Children.Add(hint);
        }

        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0),
        };

        var selectButton = new Button
        {
            Content = "Select Cue",
            MinWidth = 96,
            Margin = new Thickness(0, 0, 8, 0),
            IsEnabled = false,
        };

        var closeButton = new Button
        {
            Content = "Close",
            MinWidth = 88,
        };

        closeButton.Click += (_, _) => host.Close();
        actions.Children.Add(selectButton);
        actions.Children.Add(closeButton);

        DockPanel.SetDock(actions, Dock.Bottom);
        panel.Children.Add(actions);

        if (entries.Count == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "Audio files, targets and device assignments are all present.",
                Margin = new Thickness(0, 16, 0, 0),
                TextWrapping = TextWrapping.Wrap,
            });

            return panel;
        }

        var grid = new DataGrid
        {
            ItemsSource = entries,
            IsReadOnly = true,
            AutoGenerateColumns = false,
            CanUserSortColumns = false,
            Margin = new Thickness(0, 12, 0, 0),
        };

        if (TryFindResource("CueDataGridStyle") is Style gridStyle)
        {
            grid.Style = gridStyle;
        }

        grid.Columns.Add(new DataGridTextColumn
        {
            Header = "Number",
            Binding = new Binding(nameof(ShellWarningEntry.Number)),
            Width = new DataGridLength(76),
        });

        grid.Columns.Add(new DataGridTextColumn
        {
            Header = "Cue",
            Binding = new Binding(nameof(ShellWarningEntry.Name)),
            Width = new DataGridLength(190),
        });

        grid.Columns.Add(new DataGridTextColumn
        {
            Header = "Issue",
            Binding = new Binding(nameof(ShellWarningEntry.Issue)),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star),
        });

        void SelectWarning()
        {
            if (grid.SelectedItem is ShellWarningEntry entry)
            {
                workspace.SelectCue(entry.CueId);
                host.Close();
            }
        }

        grid.SelectionChanged += (_, _) => selectButton.IsEnabled = grid.SelectedItem is ShellWarningEntry;
        grid.MouseDoubleClick += (_, _) => SelectWarning();
        selectButton.Click += (_, _) => SelectWarning();

        panel.Children.Add(grid);
        return panel;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);

        var workspace = DataContext as WorkspaceViewModel;
        if (e.Handled || workspace is null)
        {
            return;
        }

        // Never steal characters from an editable control or a shortcut recorder.
        if (Keyboard.FocusedElement is TextBoxBase or PasswordBox or ComboBox
            || IsInsideShortcutCapture(Keyboard.FocusedElement))
        {
            return;
        }

        var command = workspace.Keyboard.CommandFor(e);
        if (command is null)
        {
            return;
        }

        // GO and Panic must not auto-repeat while the operator holds the key.
        if (e.IsRepeat && command.Value is KeyboardCommand.Go or KeyboardCommand.Panic)
        {
            e.Handled = true;
            return;
        }

        e.Handled = ExecuteKeyboardCommand(workspace, command.Value);
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        base.OnPreviewKeyUp(e);

        var workspace = DataContext as WorkspaceViewModel;
        if (workspace is null)
        {
            return;
        }

        // QLab's key-up rule: releasing GO allows the next GO even while the key repeat guard
        // is armed. The chord comes from the binding store, never from a hard-coded key.
        var goBinding = workspace.Keyboard.BindingFor(KeyboardCommand.Go);
        var released = KeyChord.FromKeyEventArgs(e);
        if (goBinding is not null && released is not null && released == goBinding)
        {
            workspace.RearmGo();
        }
    }

    private static bool ExecuteKeyboardCommand(WorkspaceViewModel workspace, KeyboardCommand command)
    {
        switch (command)
        {
            case KeyboardCommand.Go:
                return Execute(workspace.GoCommand);
            case KeyboardCommand.Panic:
                return Execute(workspace.PanicCommand);
            case KeyboardCommand.StopAll:
                return Execute(workspace.StopAllCommand);
            case KeyboardCommand.PauseAll:
                return Execute(workspace.PauseAllCommand);
            case KeyboardCommand.ResumeAll:
                return Execute(workspace.ResumeAllCommand);
            case KeyboardCommand.ResetAll:
                return Execute(workspace.ResetAllCommand);
            case KeyboardCommand.Preview:
                return Execute(workspace.PreviewCommand);
            case KeyboardCommand.Audition:
                return Execute(workspace.AuditionCommand);
            case KeyboardCommand.Load:
                workspace.LoadSelectedCue();
                return true;
            case KeyboardCommand.PauseSelected:
            case KeyboardCommand.PauseCue:
                return Execute(workspace.PauseSelectedCommand);
            case KeyboardCommand.PanicSelected:
                if (workspace.SelectedCue is { } panicRow)
                {
                    workspace.PanicCue(panicRow.Cue.Id);
                }
                return true;
            case KeyboardCommand.StartCue:
                return Execute(workspace.StartSelectedCommand);
            case KeyboardCommand.StopCue:
                return Execute(workspace.StopSelectedCommand);
            case KeyboardCommand.EditName:
                return Execute(workspace.EditSelectedCommand);
            case KeyboardCommand.DuplicateCue:
                workspace.DuplicateCue();
                return true;
            case KeyboardCommand.MoveCueUp:
                return Execute(workspace.MoveCueUpCommand);
            case KeyboardCommand.MoveCueDown:
                return Execute(workspace.MoveCueDownCommand);
            case KeyboardCommand.SetStandby:
                return Execute(workspace.SetStandbyCommand);
            case KeyboardCommand.RevealStandby:
                if (workspace.Standby is { } standbyRow)
                {
                    workspace.SelectedCue = standbyRow;
                }
                return true;
            case KeyboardCommand.ShowWarnings:
                return Execute(workspace.ShowWarningsCommand);
            case KeyboardCommand.EnterShowMode:
                workspace.ShowMode = true;
                return true;
            case KeyboardCommand.ExitShowMode:
                workspace.ShowMode = false;
                return true;
            case KeyboardCommand.AddTransportCue1:
            case KeyboardCommand.AddTransportCue2:
            case KeyboardCommand.AddTransportCue3:
            case KeyboardCommand.AddTransportCue4:
            case KeyboardCommand.AddTransportCue5:
                return command.TransportAction() is { } action
                    && Execute(workspace.AddTransportCueCommand, action);

            // These bindings need view-model APIs that do not exist yet: cue flag, cycle
            // Continue, select/move to a cue number, sequence stepping and Show Inspector.
            // Keyboard Settings still lists them; report them as contract additions rather
            // than duplicating cue state in this window.
            default:
                return false;
        }
    }

    private static bool Execute(ICommand command)
    {
        if (!command.CanExecute(null))
        {
            return false;
        }

        command.Execute(null);
        return true;
    }

    private static bool Execute(ICommand command, object parameter)
    {
        if (!command.CanExecute(parameter))
        {
            return false;
        }

        command.Execute(parameter);
        return true;
    }

    private static bool IsInsideShortcutCapture(IInputElement? focused)
    {
        var element = focused as DependencyObject;
        while (element is not null)
        {
            if (element is KeyboardSettingsView)
            {
                return true;
            }

            element = element is Visual
                ? VisualTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);
        }

        return false;
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_closeConfirmed)
        {
            return;
        }

        var workspace = DataContext as WorkspaceViewModel;
        if (workspace is null || !workspace.IsDirty)
        {
            return;
        }

        var choice = MessageBox.Show(
            this,
            $"Save changes to \u201c{workspace.Title}\u201d?\n\n" +
            "Unsaved changes will be lost if you close without saving.",
            "fineQ",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Warning,
            MessageBoxResult.Yes);

        switch (choice)
        {
            case MessageBoxResult.Cancel:
                e.Cancel = true;
                return;

            case MessageBoxResult.Yes:
                if (workspace.SaveCommand.CanExecute(null))
                {
                    workspace.SaveCommand.Execute(null);
                }

                // A cancelled Save As (or a failed save) leaves the show dirty.
                if (workspace.IsDirty)
                {
                    e.Cancel = true;
                    return;
                }

                break;
        }

        _closeConfirmed = true;
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        AttachWorkspace(null);
        _cueEditor.EditorTabsUpdated -= OnEditorTabsUpdated;
        MainRibbon.SelectedTabChanged -= OnRibbonTabChanged;
        Loaded -= OnMainWindowLoaded;
        _settingsWindow?.Close();
        _warningsWindow?.Close();
        _settingsWindow = null;
        _warningsWindow = null;

        // Never leave audio running once the cue-list window is gone (the macOS app
        // hard-stops on terminate for the same reason).
        if (DataContext is WorkspaceViewModel workspace)
        {
            workspace.Core.HardStop();
        }
    }
}

/// <summary>
/// Snapshot row for the Warnings window. Only display strings and the cue id leave this
/// type, so the generated CueDto type is not exposed outside the shell.
/// </summary>
internal sealed class ShellWarningEntry
{
    internal ShellWarningEntry(CueRowViewModel row)
    {
        CueId = row.Cue.Id;
        Number = row.Number;
        Name = row.Name;
        Issue = Describe(row);
    }

    public string CueId { get; }

    public string Number { get; }

    public string Name { get; }

    public string Issue { get; }

    private static string Describe(CueRowViewModel row)
    {
        var parts = new List<string>();

        if (row.Cue.Broken)
        {
            parts.Add(row.Cue.IsGroup ? "A child cue is broken" : "Missing target or media");
        }

        foreach (string warning in row.Cue.Warnings)
        {
            if (!string.IsNullOrWhiteSpace(warning))
            {
                parts.Add(warning);
            }
        }

        return parts.Count == 0 ? "Warning" : string.Join(" \u00b7 ", parts);
    }
}

/// <summary>
/// Appends a dirty marker to the native title-bar text. Kept as a converter so
/// <see cref="Window.Title"/> stays a pure binding to the view model.
/// </summary>
public sealed class DirtyTitleConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var title = values.Length > 0 ? values[0] as string : null;
        var isDirty = values.Length > 1 && values[1] is true;

        if (string.IsNullOrWhiteSpace(title))
        {
            title = "fineQ";
        }

        return isDirty ? title + " *" : title;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
