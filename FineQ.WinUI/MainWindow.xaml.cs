using System;
using System.Windows.Input;
using FineQ.Windows.Services;
using FineQ.Windows.ViewModels;
using FineQ.Windows.Views;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;

namespace FineQ_WinUI;

/// <summary>
/// The application window. It uses the native window frame, hosts the root
/// frame, and forwards shell lifecycle calls from <see cref="App"/> to
/// <see cref="MainPage"/>. It never creates the workspace or the core.
/// </summary>
/// <remarks>
/// Operator keys are matched through <see cref="WorkspaceViewModel.Keyboard"/>
/// and executed as workspace commands, so remapping in Keyboard Settings
/// applies everywhere. Text entry controls and the shortcut recorder keep
/// their keys.
/// </remarks>
public sealed partial class MainWindow : Window
{
    private const int MaxDefaultWidth = 1280;
    private const int MaxDefaultHeight = 880;
    private const int MinDefaultWidth = 780;
    private const int MinDefaultHeight = 520;
    private const int WorkAreaInset = 64;

    private bool _initialSizeApplied;
    private bool _allowClose;
    private bool _closePromptOpen;
    private bool _suppressShutdownOnClose;
    private long _lastPanicSelectedTick;

    public MainWindow()
    {
        InitializeComponent();

        Title = "fineQ";
        if (MicaController.IsSupported())
        {
            SystemBackdrop = new MicaBackdrop();
        }
        else if (Application.Current.Resources.TryGetValue(
                     "ApplicationPageBackgroundThemeBrush",
                     out var pageBackground)
                 && pageBackground is Brush brush)
        {
            // Windows 10 has no Mica; use the OS theme page background so the
            // shell stays opaque instead of showing a transparent client area.
            WindowRoot.Background = brush;
        }
        // Sizing happens once Loaded supplies a XamlRoot with the real DPI;
        // sizing here too would jump from an unscaled 1.0 size on high-DPI screens.

        WindowIconHelper.Apply(this);
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        Activated += OnWindowActivated;
        AppWindow.Closing += OnAppWindowClosing;

        RootFrame.Navigate(typeof(MainPage));

        // Size once the content has a XamlRoot so the macOS-style default (work
        // area inset by 64 DIP, clamped to 780 x 520..1280 x 880 DIP and to the
        // work area) stays correct on high-DPI displays.
        WindowRoot.Loaded += (_, _) => ApplyInitialSize();

        // Preview (tunneling) so operator shortcuts reach the window before a
        // focused button can consume Space, and so text entry can opt out.
        WindowRoot.AddHandler(
            UIElement.PreviewKeyDownEvent,
            new KeyEventHandler(OnPreviewKeyDown),
            handledEventsToo: false);
        WindowRoot.AddHandler(
            UIElement.KeyUpEvent,
            new KeyEventHandler(OnKeyUp),
            handledEventsToo: true);

        Closed += OnWindowClosed;
    }

    /// <summary>The page currently hosted by the root frame.</summary>
    internal MainPage? Page => RootFrame.Content as MainPage;

    /// <summary>
    /// Builds the shell views. Called by App after the core and the workspace
    /// exist, so the views never see a null workspace while they initialize.
    /// </summary>
    internal void PrepareShell()
    {
        Page?.PrepareShell();
        BackstageHost.DataContext = App.Workspace;
    }

    internal bool IsBackstageOpen => BackstageHost.Visibility == Visibility.Visible;

    internal void OpenBackstage(string? itemId = null)
    {
        if (App.Workspace is null)
        {
            return;
        }

        BackstageHost.DataContext = App.Workspace;
        BackstageHost.Visibility = Visibility.Visible;
        FileMenuButton.IsChecked = true;
        BackstageHost.OpenTo(itemId);
    }

    internal void CloseBackstage()
    {
        BackstageHost.Visibility = Visibility.Collapsed;
        FileMenuButton.IsChecked = false;
    }

    internal void ToggleBackstage()
    {
        if (IsBackstageOpen)
        {
            CloseBackstage();
        }
        else
        {
            OpenBackstage();
        }
    }

    /// <summary>Closes this window bypassing the unsaved-changes guard (used after confirmation).</summary>
    internal void CloseWithoutPrompt(bool suppressShutdown = false)
    {
        _allowClose = true;
        _suppressShutdownOnClose = suppressShutdown;
        Close();
    }

    /// <summary>
    /// Updates the native window, taskbar, and extended title bar text. MainPage
    /// builds the text from the workspace title and its dirty marker.
    /// </summary>
    internal void SetTitle(string title)
    {
        var resolved = string.IsNullOrWhiteSpace(title) ? "fineQ" : title;
        Title = resolved;
        TitleBarText.Text = resolved;
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        var key = args.WindowActivationState == WindowActivationState.Deactivated
            ? "TextFillColorTertiaryBrush"
            : "TextFillColorPrimaryBrush";
        if (Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush)
        {
            TitleBarText.Foreground = brush;
            FileMenuButton.Foreground = brush;
        }
    }

    private void OnFileMenuButtonClick(object sender, RoutedEventArgs e)
    {
        if (FileMenuButton.IsChecked == true)
        {
            OpenBackstage();
        }
        else
        {
            CloseBackstage();
        }
    }

    private void OnBackstageCloseRequested(object? sender, EventArgs e) => CloseBackstage();

    private void OnBackstageExitRequested(object? sender, EventArgs e) => Close();

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_allowClose)
        {
            return;
        }

        var workspace = App.Workspace;
        if (workspace is null)
        {
            return;
        }

        workspace.Refresh();
        if (!workspace.IsDirty)
        {
            return;
        }

        args.Cancel = true;
        if (!_closePromptOpen)
        {
            _ = ConfirmCloseAsync(workspace);
        }
    }

    private async System.Threading.Tasks.Task ConfirmCloseAsync(WorkspaceViewModel workspace)
    {
        _closePromptOpen = true;
        try
        {
            if (await workspace.CanReplaceShowAsync())
            {
                _allowClose = true;
                Close();
            }
        }
        finally
        {
            _closePromptOpen = false;
        }
    }

    private void CenterOnPrimaryDisplay()
    {
        var scale = WindowRoot.XamlRoot?.RasterizationScale ?? 1.0;
        if (scale <= 0)
        {
            scale = 1.0;
        }

        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var work = area.WorkArea;

        var workWidthDip = work.Width / scale;
        var workHeightDip = work.Height / scale;
        // The macOS minimum is a design target, not a reason to overflow a small
        // or high-DPI display: clamp to the work area last.
        var widthDip = Math.Min(workWidthDip,
            Math.Min(MaxDefaultWidth, Math.Max(MinDefaultWidth, workWidthDip - WorkAreaInset)));
        var heightDip = Math.Min(workHeightDip,
            Math.Min(MaxDefaultHeight, Math.Max(MinDefaultHeight, workHeightDip - WorkAreaInset)));

        var width = (int)Math.Round(widthDip * scale);
        var height = (int)Math.Round(heightDip * scale);

        var x = work.X + Math.Max(0, (work.Width - width) / 2);
        var y = work.Y + Math.Max(0, (work.Height - height) / 2);

        AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
    }

    private void ApplyInitialSize()
    {
        if (_initialSizeApplied)
        {
            return;
        }

        _initialSizeApplied = true;
        ApplyWindowSizeForMode();
    }

    private void ApplyWindowSizeForMode()
    {
        try
        {
            ApplySizeConstraints();
        }
        catch (Exception)
        {
            // Resize limits are defensive; a presenter/API failure must not stop the shell.
        }

        try
        {
            CenterOnPrimaryDisplay();
        }
        catch (Exception)
        {
            // A size failure must not stop the shell from opening.
        }
    }

    private void ApplySizeConstraints()
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter)
        {
            return;
        }

        // OverlappedPresenter limits are in physical pixels, not DIPs. Clamp
        // the minimum to the work area so a small display can still launch.
        var scale = WindowRoot.XamlRoot?.RasterizationScale ?? 1.0;
        if (scale <= 0)
        {
            scale = 1.0;
        }

        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var work = area.WorkArea;
        var minWidthDip = Math.Min(MinDefaultWidth, (int)Math.Floor(work.Width / scale));
        var minHeightDip = Math.Min(MinDefaultHeight, (int)Math.Floor(work.Height / scale));

        presenter.PreferredMinimumWidth = (int)Math.Ceiling(Math.Max(1, minWidthDip) * scale);
        presenter.PreferredMinimumHeight = (int)Math.Ceiling(Math.Max(1, minHeightDip) * scale);
        // No maximum: like macOS, 1280 x 880 is only the initial default, not a cap.
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled || Page?.IsShellInteractive != true
            || WindowRoot.XamlRoot is { } root && VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Count > 0)
        {
            return;
        }

        var workspace = App.Workspace;
        if (workspace is null)
        {
            return;
        }

        var modifiers = KeyChord.GetCurrentModifiers();

        // While the backstage is open, block live operator shortcuts (like Space = GO)
        // and let RibbonBackstage handle Esc / arrow navigation and text inputs keep their keys.
        if (IsBackstageOpen)
        {
            if (modifiers == KeyModifiers.Control && e.Key == VirtualKey.P && e.KeyStatus.RepeatCount <= 1)
            {
                OpenBackstage("print");
                e.Handled = true;
            }
            else if (modifiers == KeyModifiers.Control && e.Key == (VirtualKey)0xBC && e.KeyStatus.RepeatCount <= 1)
            {
                OpenBackstage("settings");
                e.Handled = true;
            }

            return;
        }

        if (IsTextEntryFocused())
        {
            return;
        }

        if (modifiers == KeyModifiers.Control && e.Key == VirtualKey.P)
        {
            if (e.KeyStatus.RepeatCount <= 1)
            {
                OpenBackstage("print");
            }

            e.Handled = true;
            return;
        }

        // Standard Windows + QLab 5 non-remappable shortcuts.
        if (TryHandleStandardShortcut(workspace, e.Key, modifiers, e.KeyStatus.RepeatCount > 1))
        {
            e.Handled = true;
            return;
        }

        var command = workspace.Keyboard.CommandFor(
            e.Key,
            KeyTypeMap.ToVirtualKeyModifiers(modifiers));
        if (command is not { } resolved)
        {
            return;
        }

        // GO and Panic must not auto-repeat while the operator holds the key.
        if (e.KeyStatus.RepeatCount > 1
            && resolved is KeyboardCommand.Go or KeyboardCommand.Panic or KeyboardCommand.PanicSelected)
        {
            e.Handled = true;
            return;
        }

        e.Handled = Execute(workspace, resolved);
    }

    private static bool TryHandleStandardShortcut(
        WorkspaceViewModel workspace,
        VirtualKey key,
        KeyModifiers modifiers,
        bool isRepeat)
    {
        if (modifiers == (KeyModifiers.Control | KeyModifiers.Shift) && key == VirtualKey.S)
        {
            return !isRepeat && Execute(workspace.SaveAsCommand);
        }

        if (modifiers == KeyModifiers.Control)
        {
            switch (key)
            {
                case VirtualKey.N:
                    return !isRepeat && Execute(workspace.NewCommand);
                case VirtualKey.O:
                    return !isRepeat && Execute(workspace.OpenCommand);
                case VirtualKey.S:
                    return !isRepeat && Execute(workspace.SaveCommand);
                case VirtualKey.Z:
                    workspace.Undo();
                    return true;
                case VirtualKey.Y:
                    workspace.Redo();
                    return true;
                case (VirtualKey)0xBC: // Ctrl+, (Settings)
                    return !isRepeat && Execute(workspace.ShowSettingsCommand);
                case VirtualKey.Back:
                    return !isRepeat && Execute(workspace.DeleteSelectedCommand);
                case VirtualKey.Up:
                    workspace.SelectCueStep(-1);
                    return true;
                case VirtualKey.Down:
                    workspace.SelectCueStep(1);
                    return true;
                case VirtualKey.Left:
                    workspace.RequestSwitchInspectorTab(-1);
                    return true;
                case VirtualKey.Right:
                    workspace.RequestSwitchInspectorTab(1);
                    return true;
                case VirtualKey.Number0: // QLab ⌘0: Group (wraps selection)
                    if (isRepeat) return true;
                    workspace.GroupSelectedCues();
                    return true;
                case VirtualKey.Number1: // QLab ⌘1: Audio
                    if (isRepeat) return true;
                    workspace.AddCue(uniffi.fineq_ffi.KindDto.Audio);
                    return true;
                case VirtualKey.Number7: // QLab ⌘7: Fade
                    if (isRepeat) return true;
                    workspace.AddCue(uniffi.fineq_ffi.KindDto.Fade);
                    return true;
                case VirtualKey.Number8: // QLab ⌘8: Network
                    if (isRepeat) return true;
                    workspace.AddCue(uniffi.fineq_ffi.KindDto.Network);
                    return true;
                case VirtualKey.Number9: // QLab ⌘9: MIDI
                    if (isRepeat) return true;
                    workspace.AddCue(uniffi.fineq_ffi.KindDto.Midi);
                    return true;
            }
        }
        else if (modifiers == (KeyModifiers.Control | KeyModifiers.Shift))
        {
            switch (key)
            {
                case VirtualKey.Z:
                    workspace.Redo();
                    return true;
                case VirtualKey.Up:
                    workspace.MovePlayheadStep(forward: false);
                    return true;
                case VirtualKey.Down:
                    workspace.MovePlayheadStep(forward: true);
                    return true;
            }
        }
        else if (modifiers == KeyModifiers.None && key == VirtualKey.Delete)
        {
            return !isRepeat && Execute(workspace.DeleteSelectedCommand);
        }

        return false;
    }

    private void OnKeyUp(object sender, KeyRoutedEventArgs e)
    {
        var workspace = App.Workspace;
        if (workspace is null || Page?.IsShellInteractive != true || IsBackstageOpen)
        {
            return;
        }

        // Releasing GO allows the next GO even while the core's key-repeat
        // guard is armed. The chord comes from the binding store, never from a
        // hard-coded key.
        var goBinding = workspace.Keyboard.BindingFor(KeyboardCommand.Go);
        if (goBinding is null)
        {
            return;
        }

        var released = KeyChord.FromVirtualKey(
            e.Key,
            KeyTypeMap.ToVirtualKeyModifiers(KeyChord.GetCurrentModifiers()));
        if (released is not null && released == goBinding)
        {
            workspace.RearmGo();
        }
    }

    private bool Execute(WorkspaceViewModel workspace, KeyboardCommand command)
    {
        switch (command)
        {
            case KeyboardCommand.Go:
                if (workspace.StandbyCue is not { } standby)
                {
                    return false;
                }

                workspace.KeyGo(standby.Id);
                return true;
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
            case KeyboardCommand.AuditionGo:
                if (workspace.Standby is { } standbyAudition)
                {
                    workspace.Core.AuditionCue(standbyAudition.Cue.Id);
                    workspace.Refresh();
                    return true;
                }

                return false;
            case KeyboardCommand.Load:
                workspace.LoadSelectedCue();
                return true;
            case KeyboardCommand.PauseSelected:
            case KeyboardCommand.PauseCue:
                return Execute(workspace.PauseSelectedCommand);
            case KeyboardCommand.FlagSelected:
                workspace.ToggleFlag();
                return true;
            case KeyboardCommand.ContinueSelected:
                workspace.CycleContinueMode();
                workspace.Refresh();
                return true;
            case KeyboardCommand.PanicSelected:
                if (workspace.SelectedCue is { } panicRow)
                {
                    var now = Environment.TickCount64;
                    var doubleTap = _lastPanicSelectedTick != 0 && now - _lastPanicSelectedTick <= 600;
                    _lastPanicSelectedTick = now;
                    if (doubleTap)
                    {
                        workspace.Core.StopCue(panicRow.Cue.Id);
                        workspace.Refresh();
                    }
                    else
                    {
                        workspace.PanicCue(panicRow.Cue.Id);
                    }
                }

                return true;
            case KeyboardCommand.StartCue:
                return Execute(workspace.StartSelectedCommand);
            case KeyboardCommand.StopCue:
                return Execute(workspace.StopSelectedCommand);
            case KeyboardCommand.EditNumber:
                workspace.RequestEditField(CueEditorField.Number);
                return true;
            case KeyboardCommand.EditName:
                return Execute(workspace.EditSelectedCommand);
            case KeyboardCommand.EditNotes:
                workspace.RequestEditField(CueEditorField.Notes);
                return true;
            case KeyboardCommand.EditTarget:
                workspace.RequestEditField(CueEditorField.Target);
                return true;
            case KeyboardCommand.EditPreWait:
                workspace.RequestEditField(CueEditorField.PreWait);
                return true;
            case KeyboardCommand.EditDuration:
                workspace.RequestEditField(CueEditorField.Duration);
                return true;
            case KeyboardCommand.EditPostWait:
                workspace.RequestEditField(CueEditorField.PostWait);
                return true;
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
            case KeyboardCommand.SelectCue:
                workspace.RequestSelectCuePrompt();
                return true;
            case KeyboardCommand.MovePlayhead:
                workspace.RequestMovePlayheadPrompt();
                return true;
            case KeyboardCommand.NextSequence:
                workspace.MovePlayheadSequence(forward: true);
                return true;
            case KeyboardCommand.PreviousSequence:
                workspace.MovePlayheadSequence(forward: false);
                return true;
            case KeyboardCommand.ExpandAllGroups:
                workspace.ExpandAllGroups();
                return true;
            case KeyboardCommand.CollapseAllGroups:
                workspace.CollapseAllGroups();
                return true;
            case KeyboardCommand.ShowWarnings:
                return Execute(workspace.ShowWarningsCommand);
            case KeyboardCommand.EnterShowMode:
                workspace.ShowMode = true;
                return true;
            case KeyboardCommand.ExitShowMode:
                workspace.ShowMode = false;
                return true;
            case KeyboardCommand.ShowInspector:
                workspace.RequestToggleInspector();
                return true;
            case KeyboardCommand.AddTransportCue1:
            case KeyboardCommand.AddTransportCue2:
            case KeyboardCommand.AddTransportCue3:
            case KeyboardCommand.AddTransportCue4:
            case KeyboardCommand.AddTransportCue5:
                return command.TransportAction() is { } action
                       && Execute(workspace.AddTransportCueCommand, action);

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

    /// <summary>
    /// Never steal characters from an editable control or the shortcut
    /// recorder. The recorder accepts any chord, so the shell must not match it.
    /// </summary>
    private static bool IsTextEntryFocused()
    {
        var element = FocusManager.GetFocusedElement() as DependencyObject;
        while (element is not null)
        {
            if (element is TextBox or PasswordBox or RichEditBox or ComboBox or AutoSuggestBox
                || element is KeyboardSettingsView)
            {
                return true;
            }

            element = VisualTreeHelper.GetParent(element);
        }

        return false;
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        AppWindow.Closing -= OnAppWindowClosing;
        // The shell owns tool windows and event subscriptions. Close them
        // before App stops polling and disposes the sink and the core.
        Page?.ShutdownShell();
        if (!_suppressShutdownOnClose)
        {
            App.NotifyMainWindowClosed();
        }
    }
}
