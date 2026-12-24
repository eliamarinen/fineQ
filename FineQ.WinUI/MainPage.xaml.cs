using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using FineQ.Windows.Services;
using FineQ.Windows.ViewModels;
using FineQ.Windows.Views;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using uniffi.fineq_ffi;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.System;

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
    private bool _inspectorDragging;
    private double _inspectorDragStartY;
    private double _inspectorDragStartHeight;
    private int _onboardingStep = -1;
    private int _pendingOnboardingStep = -1;
    private bool _onboardingActive;
    private bool _onboardingTransitioning;

    public MainPage()
    {
        InitializeComponent();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>x:Bind source for the shell. App owns the instance.</summary>
    internal WorkspaceViewModel Workspace => App.Workspace;

    /// <summary>True while the cue list and inspector should be on screen.</summary>
    public bool IsShowVisible => true;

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

        TransportHost.Content = new TransportBar { DataContext = workspace };
        CueToolsHost.Content = new CueToolsBar { DataContext = workspace };
        CueListHost.Content = new CueListView { DataContext = workspace };
        InspectorHost.Content = new InspectorView { DataContext = workspace };

        workspace.PropertyChanged += OnWorkspacePropertyChanged;
        workspace.ShowWarningsRequested += OnShowWarningsRequested;
        workspace.ToggleInspectorRequested += OnToggleInspectorRequested;
        workspace.NavigateToIssueRequested += OnNavigateToIssueRequested;
        workspace.SelectCuePromptRequested += OnSelectCuePromptRequested;
        workspace.MovePlayheadPromptRequested += OnMovePlayheadPromptRequested;

        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        OnboardingService.ReplayRequested += OnReplayOnboardingRequested;

        _shellPrepared = true;
        ShellRoot.Visibility = Visibility.Visible;

        ApplyLocalizedStrings();
        UpdateWindowTitle();
        RefreshNotices();
        MaybeStartOnboarding();
    }

    /// <summary>
    /// Stops the shell before the window goes away: event subscriptions are
    /// removed. App owns the Settings window and disposes the core and the
    /// sink afterwards.
    /// </summary>
    internal void ShutdownShell()
    {
        var workspace = App.Workspace;
        if (workspace is not null)
        {
            workspace.PropertyChanged -= OnWorkspacePropertyChanged;
            workspace.ShowWarningsRequested -= OnShowWarningsRequested;
            workspace.ToggleInspectorRequested -= OnToggleInspectorRequested;
            workspace.NavigateToIssueRequested -= OnNavigateToIssueRequested;
            workspace.SelectCuePromptRequested -= OnSelectCuePromptRequested;
            workspace.MovePlayheadPromptRequested -= OnMovePlayheadPromptRequested;
        }

        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        OnboardingService.ReplayRequested -= OnReplayOnboardingRequested;

        _shellPrepared = false;
    }

    private void OnWorkspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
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

    private sealed record WarningCardInfo(
        CueRowViewModel Row,
        bool IsBroken,
        IReadOnlyList<string> Reasons,
        string ActionLabel,
        CueIssueTarget Target);

    private static Brush? ResolveThemeBrush(string key)
        => Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush
            ? brush
            : null;

    private static WarningCardInfo BuildWarningCard(CueRowViewModel row, WorkspaceViewModel workspace)
    {
        var cue = row.Cue;
        var reasons = new List<string>();
        var target = CueIssueTarget.None;
        var actionLabel = "Inspect Cue";

        switch (cue.Kind)
        {
            case KindDto.Audio:
                if (string.IsNullOrWhiteSpace(cue.FilePath))
                {
                    reasons.Add("No audio source file is selected (choose one in the I/O tab).");
                    target = CueIssueTarget.AudioFile;
                    actionLabel = "Open I/O";
                }
                else if (cue.Broken)
                {
                    reasons.Add("The audio file is missing or cannot be read.");
                    target = CueIssueTarget.AudioFile;
                    actionLabel = "Open I/O";
                }
                if (cue.AudioPatchId is not null
                    && !workspace.Snapshot.AudioPatches.Any(p => p.Id == cue.AudioPatchId))
                {
                    reasons.Add("The assigned audio output patch is missing.");
                    if (target == CueIssueTarget.None)
                    {
                        target = CueIssueTarget.AudioPatch;
                        actionLabel = "Open I/O";
                    }
                }
                if (cue.StartSecs < 0 || (cue.EndSecs is double end && end <= cue.StartSecs))
                {
                    reasons.Add("Check the start and end time range in Time & Loops.");
                    if (target == CueIssueTarget.None)
                    {
                        target = CueIssueTarget.AudioTiming;
                        actionLabel = "Open Time & Loops";
                    }
                }
                if (cue.Rate <= 0)
                {
                    reasons.Add("Playback rate must be greater than zero.");
                    if (target == CueIssueTarget.None)
                    {
                        target = CueIssueTarget.AudioRate;
                        actionLabel = "Open Time & Loops";
                    }
                }
                break;

            case KindDto.Fade:
                if (string.IsNullOrWhiteSpace(cue.TargetCueId))
                {
                    reasons.Add("Choose a target cue to fade.");
                    target = CueIssueTarget.CueTarget;
                    actionLabel = "Set Target";
                }
                if (!cue.FadeLevelEnabled)
                {
                    reasons.Add("No fade parameters are enabled.");
                    if (target == CueIssueTarget.None)
                    {
                        target = CueIssueTarget.FadeLevels;
                        actionLabel = "Open Levels";
                    }
                }
                break;

            case KindDto.Control:
                if (string.IsNullOrWhiteSpace(cue.TargetCueId))
                {
                    reasons.Add("Choose a target cue to control.");
                    target = CueIssueTarget.CueTarget;
                    actionLabel = "Set Target";
                }
                break;

            case KindDto.Network:
                if (string.IsNullOrWhiteSpace(cue.OscAddress) || !cue.OscAddress.StartsWith("/", StringComparison.Ordinal))
                {
                    reasons.Add("The OSC address must begin with \"/\".");
                    target = CueIssueTarget.OscAddress;
                    actionLabel = "Open Settings";
                }
                if (string.IsNullOrWhiteSpace(cue.OscHost) || cue.OscPort == 0)
                {
                    reasons.Add("Choose a destination host and port.");
                    if (target == CueIssueTarget.None)
                    {
                        target = CueIssueTarget.OscDestination;
                        actionLabel = "Open Settings";
                    }
                }
                break;

            case KindDto.Midi:
                if (string.IsNullOrWhiteSpace(cue.MidiDestination))
                {
                    reasons.Add("Choose a MIDI output destination.");
                    target = CueIssueTarget.MidiDestination;
                    actionLabel = "Open Settings";
                }
                break;

            case KindDto.Group:
                if (cue.Broken)
                {
                    reasons.Add("This group contains a cue that needs attention.");
                    target = CueIssueTarget.GroupChildren;
                    actionLabel = "Open Group";
                }
                break;
        }

        foreach (var warning in cue.Warnings)
        {
            if (!string.IsNullOrWhiteSpace(warning) && !reasons.Contains(warning))
            {
                reasons.Add(warning);
            }
        }

        if (reasons.Count == 0 && cue.Broken)
        {
            reasons.Add("Missing target or media. Check this cue's settings.");
        }

        return new WarningCardInfo(row, cue.Broken, reasons, actionLabel, target);
    }

    private static string KindDisplayLabel(KindDto kind) => kind switch
    {
        KindDto.Audio => "Audio",
        KindDto.Fade => "Fade",
        KindDto.Group => "Group",
        KindDto.Wait => "Wait",
        KindDto.Control => "Control",
        KindDto.Network => "Network",
        KindDto.Midi => "MIDI",
        KindDto.Memo => "Memo",
        _ => kind.ToString(),
    };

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

        var focusedCueId = workspace.FocusedWarningCueId;
        workspace.FocusedWarningCueId = null;

        var cards = new List<WarningCardInfo>();
        foreach (var row in workspace.Cues)
        {
            if (!row.Cue.Broken && row.Cue.Warnings.Length == 0)
            {
                continue;
            }

            cards.Add(BuildWarningCard(row, workspace));
        }

        var brokenCount = cards.Count(c => c.IsBroken);
        var warningOnlyCount = cards.Count - brokenCount;
        var root = new StackPanel { Spacing = 12, MinWidth = 460 };

        // Summary header row
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var headerGlyph = new TextBlock
        {
            FontFamily = Application.Current.Resources["GlyphFontFamily"] as FontFamily ?? new FontFamily("Segoe Fluent Icons"),
            FontSize = 20,
            VerticalAlignment = VerticalAlignment.Center,
            Text = cards.Count == 0 ? "\uE73E" : "\uE7BA",
            Foreground = cards.Count == 0
                ? ResolveThemeBrush("SuccessBrush")
                : ResolveThemeBrush("WarningBrush"),
        };
        var headerText = new StackPanel { Spacing = 1 };
        headerText.Children.Add(new TextBlock
        {
            Text = cards.Count == 0 ? "No cue warnings" : cards.Count == 1 ? "1 cue needs attention" : $"{cards.Count} cues need attention",
            FontWeight = FontWeights.SemiBold,
            FontSize = 14,
        });
        var summaryParts = new List<string>();
        if (brokenCount > 0) summaryParts.Add(brokenCount == 1 ? "1 broken" : $"{brokenCount} broken");
        if (warningOnlyCount > 0) summaryParts.Add(warningOnlyCount == 1 ? "1 warning" : $"{warningOnlyCount} warnings");
        headerText.Children.Add(new TextBlock
        {
            Text = cards.Count == 0
                ? "Every cue has the media, targets, and destinations it needs."
                : string.Join(" · ", summaryParts),
            FontSize = 12,
            Foreground = ResolveThemeBrush("TextFillColorSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap,
        });
        header.Children.Add(headerGlyph);
        header.Children.Add(headerText);
        root.Children.Add(header);

        var dialog = new ContentDialog
        {
            Title = "Cue Warnings",
            CloseButtonText = "Done",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };

        if (cards.Count == 0)
        {
            root.Children.Add(new Border
            {
                Padding = new Thickness(20),
                CornerRadius = new CornerRadius(8),
                Background = ResolveThemeBrush("CardBackgroundFillColorDefaultBrush"),
                BorderBrush = ResolveThemeBrush("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = "Cues with missing audio files, targets, patches, or destinations will appear here.",
                    Foreground = ResolveThemeBrush("TextFillColorSecondaryBrush"),
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                },
            });
        }
        else
        {
            var listPanel = new StackPanel { Spacing = 8 };
            foreach (var card in cards)
            {
                var isFocused = !string.IsNullOrEmpty(focusedCueId)
                    && string.Equals(card.Row.Cue.Id, focusedCueId, StringComparison.Ordinal);

                var cardGrid = new Grid { ColumnSpacing = 12 };
                cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var icon = new TextBlock
                {
                    FontFamily = Application.Current.Resources["GlyphFontFamily"] as FontFamily ?? new FontFamily("Segoe Fluent Icons"),
                    FontSize = 16,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 2, 0, 0),
                    Text = card.IsBroken ? "\uE7BA" : "\uE946",
                    Foreground = card.IsBroken
                        ? ResolveThemeBrush("WarningBrush")
                        : ResolveThemeBrush("InfoBrush"),
                };
                Grid.SetColumn(icon, 0);
                cardGrid.Children.Add(icon);

                var body = new StackPanel { Spacing = 6 };
                var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                if (!string.IsNullOrWhiteSpace(card.Row.Number))
                {
                    titleRow.Children.Add(new Border
                    {
                        Padding = new Thickness(6, 1, 6, 1),
                        CornerRadius = new CornerRadius(4),
                        Background = ResolveThemeBrush("SubtleFillColorSecondaryBrush"),
                        Child = new TextBlock
                        {
                            Text = card.Row.Number,
                            FontFamily = Application.Current.Resources["MonoFontFamily"] as FontFamily ?? new FontFamily("Consolas"),
                            FontSize = 11,
                            Foreground = ResolveThemeBrush("TextFillColorSecondaryBrush"),
                        },
                    });
                }

                titleRow.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(card.Row.Name) ? $"Untitled {KindDisplayLabel(card.Row.Cue.Kind)}" : card.Row.Name,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 13,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });

                titleRow.Children.Add(new Border
                {
                    Padding = new Thickness(6, 1, 6, 1),
                    CornerRadius = new CornerRadius(4),
                    Background = card.IsBroken
                        ? ResolveThemeBrush("WarningSubtleBrush")
                        : ResolveThemeBrush("InfoSubtleBrush"),
                    Child = new TextBlock
                    {
                        Text = KindDisplayLabel(card.Row.Cue.Kind),
                        FontSize = 11,
                        Foreground = card.IsBroken
                            ? ResolveThemeBrush("WarningBrush")
                            : ResolveThemeBrush("InfoBrush"),
                    },
                });
                body.Children.Add(titleRow);

                foreach (var reason in card.Reasons)
                {
                    body.Children.Add(new TextBlock
                    {
                        Text = reason,
                        FontSize = 12,
                        Foreground = ResolveThemeBrush("TextFillColorSecondaryBrush"),
                        TextWrapping = TextWrapping.Wrap,
                    });
                }

                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 2, 0, 0) };
                var selectBtn = new Button
                {
                    Content = "Select Cue",
                    Padding = new Thickness(10, 4, 10, 4),
                    MinHeight = 28,
                };
                var capturedCueId = card.Row.Cue.Id;
                var capturedRow = card.Row;
                selectBtn.Click += (_, _) =>
                {
                    workspace.SelectedCue = capturedRow;
                    workspace.EditingCue = capturedRow.Cue;
                    dialog.Hide();
                };
                actions.Children.Add(selectBtn);

                var fixBtn = new Button
                {
                    Content = card.ActionLabel,
                    Padding = new Thickness(10, 4, 10, 4),
                    MinHeight = 28,
                    Style = Application.Current.Resources["AccentButtonStyle"] as Style,
                };
                var capturedTarget = card.Target;
                fixBtn.Click += (_, _) =>
                {
                    dialog.Hide();
                    workspace.RequestNavigateToIssue(capturedCueId, capturedTarget);
                };
                actions.Children.Add(fixBtn);
                body.Children.Add(actions);

                Grid.SetColumn(body, 1);
                cardGrid.Children.Add(body);

                listPanel.Children.Add(new Border
                {
                    Padding = new Thickness(12, 10, 12, 10),
                    CornerRadius = new CornerRadius(8),
                    Background = ResolveThemeBrush("CardBackgroundFillColorDefaultBrush"),
                    BorderBrush = isFocused
                        ? ResolveThemeBrush("WarningBrush")
                        : ResolveThemeBrush("CardStrokeColorDefaultBrush"),
                    BorderThickness = new Thickness(isFocused ? 1.5 : 1),
                    Child = cardGrid,
                });
            }

            root.Children.Add(new ScrollViewer
            {
                MaxHeight = 380,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = listPanel,
            });
        }

        dialog.Content = root;

        _warningsOpen = true;
        try
        {
            await dialog.ShowAsync();
        }
        catch (Exception)
        {
            // A closing page or a second dialog can abort presentation.
        }
        finally
        {
            _warningsOpen = false;
        }
    }

    private void OnNavigateToIssueRequested(object? sender, CueIssueNavigationRequest request)
    {
        if (!_inspectorVisible)
        {
            OnToggleInspectorRequested(sender, EventArgs.Empty);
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

    // MARK: - Localization

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        ApplyLocalizedStrings();
        if (_onboardingActive && _onboardingStep >= 0)
        {
            ShowOnboardingStep(_onboardingStep);
        }
    }

    private void ApplyLocalizedStrings()
    {
        FlowDirection = LocalizationService.Instance.IsRightToLeft
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;
        DropAudioOverlayText.Text = L.T("cuelist.drop_overlay");
    }

    // MARK: - Root window audio drag-and-drop

    private void OnRootDragOver(object sender, DragEventArgs e)
    {
        var workspace = App.Workspace;
        if (workspace is null || workspace.ShowMode || !e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }

        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = L.T("cuelist.drop_overlay");
        e.DragUIOverride.IsCaptionVisible = true;
        e.DragUIOverride.IsContentVisible = true;
        DropAudioOverlay.Visibility = Visibility.Visible;
    }

    private void OnRootDragLeave(object sender, DragEventArgs e)
    {
        DropAudioOverlay.Visibility = Visibility.Collapsed;
    }

    private async void OnRootDrop(object sender, DragEventArgs e)
    {
        DropAudioOverlay.Visibility = Visibility.Collapsed;
        var workspace = App.Workspace;
        if (workspace is null || workspace.ShowMode || !e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }

        e.Handled = true;
        IReadOnlyList<IStorageItem> items;
        try
        {
            items = await e.DataView.GetStorageItemsAsync();
        }
        catch (Exception)
        {
            return;
        }

        var paths = items
            .Select(item => item.Path)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path!)
            .ToArray();
        if (paths.Length > 0)
        {
            workspace.ImportFiles(paths);
        }
    }

    // MARK: - Windows-only onboarding popovers

    private const int OnboardingStepCount = 5;

    private void MaybeStartOnboarding()
    {
        if (!_shellPrepared || _onboardingActive || !IsShowVisible || OnboardingService.IsCompleted())
        {
            return;
        }

        if (!IsLoaded)
        {
            Loaded -= OnLoadedForOnboarding;
            Loaded += OnLoadedForOnboarding;
            return;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_onboardingActive && IsLoaded && XamlRoot is not null && IsShowVisible && !OnboardingService.IsCompleted())
            {
                StartOnboarding();
            }
        });
    }

    private void OnLoadedForOnboarding(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoadedForOnboarding;
        MaybeStartOnboarding();
    }

    private void OnReplayOnboardingRequested(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (IsLoaded && XamlRoot is not null)
            {
                StartOnboarding();
            }
        });
    }

    private void StartOnboarding()
    {
        if (!IsShowVisible || !IsLoaded || XamlRoot is null)
        {
            return;
        }

        _onboardingActive = true;
        _pendingOnboardingStep = -1;
        _onboardingStep = 0;
        ShowOnboardingStep(0);
    }

    private void ShowOnboardingStep(int step)
    {
        try
        {
            if (!IsLoaded || XamlRoot is null)
            {
                return;
            }

            _onboardingStep = step;
            _onboardingTransitioning = true;

            if (step < OnboardingStepCount)
            {
                var n = step + 1;
                OnboardingProgressText.Text = L.F("onboarding.step_progress", n, OnboardingStepCount);
                OnboardingProgressText.Visibility = Visibility.Visible;
                OnboardingTip.Title = L.T($"onboarding.step{n}_title");
                OnboardingBodyText.Text = L.T($"onboarding.step{n}_body");
                OnboardingTip.ActionButtonContent = L.T("common.next");
                OnboardingTip.CloseButtonContent = L.T("onboarding.skip");
                OnboardingBackButton.Content = L.T("common.back");
                OnboardingBackButton.Visibility = step > 0 ? Visibility.Visible : Visibility.Collapsed;

                switch (step)
                {
                    case 0:
                        // WinUI 3 Center placement is only valid on non-targeted TeachingTips.
                        OnboardingTip.Target = null;
                        OnboardingTip.PreferredPlacement = TeachingTipPlacementMode.Center;
                        break;
                    case 1:
                        OnboardingTip.Target = TransportOnboardingAnchor;
                        OnboardingTip.PreferredPlacement = TeachingTipPlacementMode.Bottom;
                        break;
                    case 2:
                        OnboardingTip.Target = CueToolsOnboardingAnchor;
                        OnboardingTip.PreferredPlacement = TeachingTipPlacementMode.Bottom;
                        break;
                    case 3:
                        OnboardingTip.Target = CueListOnboardingAnchor;
                        OnboardingTip.PreferredPlacement = TeachingTipPlacementMode.Bottom;
                        break;
                    default:
                        OnboardingTip.Target = InspectorOnboardingAnchor;
                        OnboardingTip.PreferredPlacement = TeachingTipPlacementMode.Top;
                        break;
                }
            }
            else
            {
                // Final choice popover: ask whether the user wants to learn more.
                OnboardingProgressText.Visibility = Visibility.Collapsed;
                OnboardingBackButton.Visibility = Visibility.Collapsed;
                OnboardingTip.Target = null;
                OnboardingTip.PreferredPlacement = TeachingTipPlacementMode.Center;
                OnboardingTip.Title = L.T("onboarding.done_title");
                OnboardingBodyText.Text = L.T("onboarding.done_body");
                OnboardingTip.ActionButtonContent = L.T("onboarding.done_learn_more");
                OnboardingTip.CloseButtonContent = L.T("onboarding.done_finish");
            }

            OnboardingTip.IsOpen = true;
        }
        catch (Exception error)
        {
            AppLog.Error("ONBOARDING_FAILED", error.ToString());
            _onboardingActive = false;
            _onboardingStep = -1;
        }
        finally
        {
            _onboardingTransitioning = false;
        }
    }

    private void QueueOnboardingStep(int next)
    {
        _onboardingTransitioning = true;
        _pendingOnboardingStep = next;
        OnboardingTip.IsOpen = false;
    }

    private async void OnOnboardingActionClick(TeachingTip sender, object args)
    {
        if (_onboardingStep < OnboardingStepCount)
        {
            QueueOnboardingStep(_onboardingStep + 1);
            return;
        }

        // User chose "Learn more" on the final popover.
        FinishOnboarding();
        try
        {
            await Launcher.LaunchUriAsync(new Uri(OnboardingService.DocsUrl));
        }
        catch (Exception)
        {
        }
    }

    private void OnOnboardingCloseClick(TeachingTip sender, object args)
    {
        FinishOnboarding();
    }

    private void OnOnboardingBackClick(object sender, RoutedEventArgs e)
    {
        if (_onboardingStep > 0)
        {
            QueueOnboardingStep(_onboardingStep - 1);
        }
    }

    private void OnOnboardingClosed(TeachingTip sender, TeachingTipClosedEventArgs args)
    {
        if (_pendingOnboardingStep >= 0)
        {
            var next = _pendingOnboardingStep;
            _pendingOnboardingStep = -1;
            DispatcherQueue.TryEnqueue(() => ShowOnboardingStep(next));
            return;
        }

        if (_onboardingTransitioning)
        {
            _onboardingTransitioning = false;
            return;
        }

        if (_onboardingActive && args.Reason == TeachingTipCloseReason.CloseButton)
        {
            FinishOnboarding();
        }
    }

    private void FinishOnboarding()
    {
        _onboardingActive = false;
        _onboardingStep = -1;
        _pendingOnboardingStep = -1;
        OnboardingTip.IsOpen = false;
        OnboardingService.MarkCompleted();
    }

    private void Notify([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
