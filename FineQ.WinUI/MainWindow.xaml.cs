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
    private const int WelcomeWidth = 680;
    private const int WelcomeHeight = 420;
    private const int MinWelcomeWidth = 580;
    private const int MinWelcomeHeight = 380;
    private const int MaxDefaultWidth = 1280;
    private const int MaxDefaultHeight = 880;
    private const int MinDefaultWidth = 780;
    private const int MinDefaultHeight = 520;
    private const int WorkAreaInset = 64;

    private bool _initialSizeApplied;
    private bool _isWelcomeMode = true;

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

        try
        {
            AppWindow.SetIcon("Assets/AppIcon.ico");
        }
        catch (Exception)
        {
            // The window icon is cosmetic. A missing or unsupported .ico must
            // not stop the shell from opening.
        }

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
    internal void PrepareShell() => Page?.PrepareShell();

    /// <summary>
    /// Updates the native window and taskbar title. MainPage builds the text
    /// from the workspace title and its dirty marker.
    /// </summary>
    internal void SetTitle(string title)
    {
        Title = string.IsNullOrWhiteSpace(title) ? "fineQ" : title;
    }

    /// <summary>
    /// Switches the window between the compact welcome dimensions and the full
    /// show workspace dimensions.
    /// </summary>
    internal void SetWelcomeMode(bool isWelcome)
    {
        if (_isWelcomeMode == isWelcome)
        {
            return;
        }

        _isWelcomeMode = isWelcome;
        if (!_initialSizeApplied)
        {
            return;
        }

        ApplyWindowSizeForMode();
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
        double widthDip;
        double heightDip;
        if (_isWelcomeMode)
        {
            widthDip = Math.Min(workWidthDip, WelcomeWidth);
            heightDip = Math.Min(workHeightDip, WelcomeHeight);
        }
        else
        {
            // The macOS minimum is a design target, not a reason to overflow a small
            // or high-DPI display: clamp to the work area last.
            widthDip = Math.Min(workWidthDip,
                Math.Min(MaxDefaultWidth, Math.Max(MinDefaultWidth, workWidthDip - WorkAreaInset)));
            heightDip = Math.Min(workHeightDip,
                Math.Min(MaxDefaultHeight, Math.Max(MinDefaultHeight, workHeightDip - WorkAreaInset)));
        }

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
        var targetMinWidth = _isWelcomeMode ? MinWelcomeWidth : MinDefaultWidth;
        var targetMinHeight = _isWelcomeMode ? MinWelcomeHeight : MinDefaultHeight;
        var minWidthDip = Math.Min(targetMinWidth, (int)Math.Floor(work.Width / scale));
        var minHeightDip = Math.Min(targetMinHeight, (int)Math.Floor(work.Height / scale));

        presenter.PreferredMinimumWidth = (int)Math.Ceiling(Math.Max(1, minWidthDip) * scale);
        presenter.PreferredMinimumHeight = (int)Math.Ceiling(Math.Max(1, minHeightDip) * scale);
        // No maximum: like macOS, 1280 x 880 is only the initial default, not a cap.
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled || Page?.IsShellInteractive != true)
        {
            return;
        }

        var workspace = App.Workspace;
        if (workspace is null || IsTextEntryFocused())
        {
            return;
        }

        var modifiers = KeyChord.GetCurrentModifiers();
        var command = workspace.Keyboard.CommandFor(
            e.Key,
            KeyTypeMap.ToVirtualKeyModifiers(modifiers));
        if (command is not { } resolved)
        {
            return;
        }

        // GO and Panic must not auto-repeat while the operator holds the key.
        if (e.KeyStatus.RepeatCount > 1
            && resolved is KeyboardCommand.Go or KeyboardCommand.Panic)
        {
            e.Handled = true;
            return;
        }

        e.Handled = Execute(workspace, resolved);
    }

    private void OnKeyUp(object sender, KeyRoutedEventArgs e)
    {
        var workspace = App.Workspace;
        if (workspace is null || Page?.IsShellInteractive != true)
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

    private static bool Execute(WorkspaceViewModel workspace, KeyboardCommand command)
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

            // Flag, Continue, cue selection by number, playhead movement,
            // sequence stepping and Show Inspector are offered by Keyboard
            // Settings but have no shared workspace command yet. They stay
            // unhandled here rather than duplicating cue state in the window.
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
        // The shell owns tool windows and event subscriptions. Close them
        // before App stops polling and disposes the sink and the core.
        Page?.ShutdownShell();
        App.NotifyMainWindowClosed();
    }
}
