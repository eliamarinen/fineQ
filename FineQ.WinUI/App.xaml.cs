using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FineQ.Windows.Platform;
using FineQ.Windows.Services;
using FineQ.Windows.ViewModels;
using FineQ.Windows.Views;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using uniffi.fineq_ffi;
using Velopack;
using Velopack.Sources;
using Windows.Graphics;

namespace FineQ_WinUI;

/// <summary>
/// Application composition root: builds the output sink, the live core and the
/// workspace view model, then hands the model to the shell.
/// </summary>
/// <remarks>
/// The entry point is custom (DISABLE_XAML_GENERATED_MAIN is defined) so
/// Velopack handles its own install/update arguments before any WinUI type is
/// touched.
/// </remarks>
public partial class App : Application
{
    private const string UpdateRepositoryUrl = "https://github.com/eliamarinen/fineQ";

    /// <summary>
    /// A repeated identifier is almost always one fault firing from the same
    /// cue or device. The error window opens once per code in this interval
    /// instead of stacking a window per event.
    /// </summary>
    private static readonly TimeSpan ErrorWindowDedupe = TimeSpan.FromSeconds(30);

    // Win32 MessageBox options used by the pre-UI fatal path.
    private const uint MbOk = 0x00000000;
    private const uint MbIconError = 0x00000010;
    private const uint MbSetForeground = 0x00010000;
    private const uint MbTopMost = 0x00040000;

    private const uint CfUnicodeText = 13;
    private const uint GmemMoveable = 0x0002;
    private const uint GmemZeroInit = 0x0040;

    private bool _shutdownStarted;
    private bool _shellReady;
    private bool _lastEngineFaulted;
    private bool _openingMainWindow;
    private bool _transitioningToMainWindow;
    private bool _transitioningToWelcome;
    private bool _updateCheckStarted;
    private UpdateManager? _pendingUpdateManager;
    private VelopackAsset? _pendingUpdate;
    private WelcomeWindow? _welcomeWindow;
    private MainWindow? _mainWindow;
    private Window? _settingsWindow;
    private Window? _crashReportWindow;
    private Window? _errorWindow;

    private readonly Dictionary<string, DateTime> _errorWindowShownUtc = new(StringComparer.Ordinal);
    private readonly List<string> _pendingErrorCodes = new();

    private string? _lastOutputErrorKey;
    private DateTime _lastOutputErrorReportUtc = DateTime.MinValue;

    // ---------------------------------------------------------------------
    // App-wide state used by the shell and by every view.
    // Window, WindowHandle and UIDispatcher are public because their types
    // are public WinUI / BCL types. The model, platform and service fields
    // are internal: Core, WindowsOutputSink and the service abstractions are
    // internal types in this assembly, and a public field of an internal type
    // is not legal C#. Views live in the same assembly, so internal access is
    // exactly what they need.
    // ---------------------------------------------------------------------

    /// <summary>The main application window.</summary>
    public static Window Window = null!;

    /// <summary>The main window's native handle, valid once OnLaunched runs.</summary>
    public static nint WindowHandle;

    /// <summary>The UI-thread dispatcher queue.</summary>
    public static Microsoft.UI.Dispatching.DispatcherQueue UIDispatcher = null!;

    internal static IDialogService Dialogs = null!;

    internal static IFilePickerService Pickers = null!;

    internal static IClipboardService Clipboard = null!;

    internal static WorkspaceViewModel Workspace = null!;

    internal static uniffi.fineq_ffi.Core Core = null!;

    internal static WindowsOutputSink Sink = null!;

    public App()
    {
        UIDispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();

        InitializeComponent();

        // The process-wide guards are installed before any page is created.
        UnhandledException += OnXamlUnhandledException;
    }

    /// <summary>
    /// Custom entry point. Velopack must see its own startup arguments before
    /// any WinUI type is touched; it may exit the process for install, update
    /// or uninstall hooks rather than throwing.
    /// </summary>
    [STAThread]
    private static void Main(string[] args)
    {
        App? app = null;

        try
        {
            VelopackApp.Build().Run();

            AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

            // WinRT needs the ComWrappers support before any projected type is
            // used. This mirrors the generated WinUI entry point exactly.
            WinRT.ComWrappersSupport.InitializeComWrappers();

            Application.Start(_ =>
            {
                var queue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                var context = new Microsoft.UI.Dispatching.DispatcherQueueSynchronizationContext(queue);
                SynchronizationContext.SetSynchronizationContext(context);

                try
                {
                    app = new App();
                }
                catch (Exception error)
                {
                    ReportPreAppStartupFailure(error);
                }
            });
        }
        catch (Exception error)
        {
            if (app is null)
            {
                ReportPreAppStartupFailure(error);
            }
            else
            {
                app.ReportStartupFailure(error);
            }
        }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        base.OnLaunched(args);

        try
        {
            UIDispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();

            // WinUIEx.SplashScreen shows LaunchSplashWindow, awaits OnLoading()
            // (which calls ComposeCoreAsync), closes itself, and then delivers
            // the constructed WelcomeWindow here.
            var splash = new LaunchSplashWindow();
            splash.Completed += OnSplashCompleted;
        }
        catch (Exception error)
        {
            ReportStartupFailure(error);
        }
    }

    private void OnSplashCompleted(object? sender, Window? initialWindow)
    {
        if (initialWindow is null)
        {
            ReportStartupFailure(new InvalidOperationException("Splash screen completed without creating the welcome window."));
            return;
        }

        try
        {
            Window = initialWindow;
            WindowHandle = WinRT.Interop.WindowNative.GetWindowHandle(initialWindow);
            UIDispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();

            if (initialWindow is WelcomeWindow welcomeWindow)
            {
                _welcomeWindow = welcomeWindow;
                welcomeWindow.Closed += OnWelcomeWindowClosed;
                welcomeWindow.PrepareWelcome();
            }
            else if (initialWindow is MainWindow shell)
            {
                _mainWindow = shell;
                shell.Closed += OnMainWindowClosed;
                shell.PrepareShell();
            }

            initialWindow.Activate();

            _shellReady = true;
            DrainPendingErrors();

            Workspace?.StartPolling();
            ShowCrashReportIfAny();
            _ = CheckForUpdatesAsync(userInitiated: false);
        }
        catch (Exception error)
        {
            ReportStartupFailure(error);
        }
    }

    private void RequestOpenMainWindow()
    {
        if (_shutdownStarted || _mainWindow is not null || _openingMainWindow)
        {
            return;
        }

        _openingMainWindow = true;
        if (UIDispatcher is not null && !UIDispatcher.TryEnqueue(OpenMainWindow))
        {
            OpenMainWindow();
        }
    }

    private void OpenMainWindow()
    {
        if (_shutdownStarted || _mainWindow is not null)
        {
            _openingMainWindow = false;
            return;
        }

        try
        {
            _transitioningToMainWindow = false;
            var mainWindow = new MainWindow();
            _mainWindow = mainWindow;
            Window = mainWindow;
            WindowHandle = WinRT.Interop.WindowNative.GetWindowHandle(mainWindow);

            mainWindow.Closed += OnMainWindowClosed;
            mainWindow.PrepareShell();
            mainWindow.Activate();

            if (_welcomeWindow is { } welcome)
            {
                _transitioningToMainWindow = true;
                welcome.Closed -= OnWelcomeWindowClosed;
                _welcomeWindow = null;
                welcome.Close();
            }
        }
        catch (Exception error)
        {
            _openingMainWindow = false;
            ReportStartupFailure(error);
        }
        finally
        {
            _openingMainWindow = false;
        }
    }

    private void OnWelcomeWindowClosed(object sender, WindowEventArgs args)
    {
        if (ReferenceEquals(_welcomeWindow, sender))
        {
            _welcomeWindow = null;
        }

        if (!_transitioningToMainWindow && _mainWindow is null)
        {
            Shutdown();
        }
    }

    private void RequestReturnToWelcome()
    {
        if (_shutdownStarted || _mainWindow is null || _transitioningToWelcome)
        {
            return;
        }

        if (UIDispatcher is not null && !UIDispatcher.HasThreadAccess)
        {
            UIDispatcher.TryEnqueue(RequestReturnToWelcome);
            return;
        }

        try
        {
            _transitioningToWelcome = true;
            var welcome = new WelcomeWindow();
            _welcomeWindow = welcome;
            Window = welcome;
            WindowHandle = WinRT.Interop.WindowNative.GetWindowHandle(welcome);

            welcome.Closed += OnWelcomeWindowClosed;
            welcome.PrepareWelcome();
            welcome.Activate();

            if (_mainWindow is { } main)
            {
                main.Closed -= OnMainWindowClosed;
                _mainWindow = null;
                main.CloseWithoutPrompt(suppressShutdown: true);
            }
        }
        catch (Exception error)
        {
            ReportStartupFailure(error);
        }
        finally
        {
            _transitioningToWelcome = false;
        }
    }

    private void OnShowSettingsRequested(object? sender, EventArgs e)
    {
        var workspace = Workspace;
        if (workspace is null || _shutdownStarted)
        {
            return;
        }

        if (_mainWindow is { } mainWindow)
        {
            mainWindow.OpenBackstage("settings");
            mainWindow.Activate();
            return;
        }

        if (_settingsWindow is null)
        {
            var view = new SettingsView { DataContext = workspace };
            var host = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            host.Children.Add(view);

            _settingsWindow = new Window
            {
                Title = "fineQ Settings",
                Content = host,
            };

            if (MicaController.IsSupported())
            {
                _settingsWindow.SystemBackdrop = new MicaBackdrop();
            }
            else if (Current.Resources.TryGetValue(
                         "ApplicationPageBackgroundThemeBrush",
                         out var pageBg)
                     && pageBg is Brush fallbackBrush)
            {
                host.Background = fallbackBrush;
            }

            WindowIconHelper.Apply(_settingsWindow);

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

    internal async Task ComposeCoreAsync(Action<string, double>? reportProgress = null)
    {
        if (_shutdownStarted)
        {
            return;
        }

        // Yield once so the splash window paints its first frame before
        // synchronous engine construction runs on the UI thread.
        await Task.Delay(30);

        reportProgress?.Invoke("Initializing diagnostics…", 15);
        // Starts the local heartbeat and detects a previous run that never shut
        // down. Nothing is uploaded unless the operator has already opted in.
        CrashReporter.Current.Initialize();
        BugSplatCrashService.TryInitialize();
        AppLog.Info("APP_START");

        reportProgress?.Invoke("Starting audio engine…", 40);
        // The sink is created first because the live core owns it for its
        // lifetime. It queues output work and never calls back into Core from
        // Enqueue().
        Sink = new WindowsOutputSink();
        Sink.OutputFailure += OnOutputError;
        Core = uniffi.fineq_ffi.Core.Live(Sink);

        // Core only learns that an audio voice finished, and receives meter and
        // device reports, through the sink's Core reference. Attach it before
        // the first cue can start.
        Sink.AttachCore(Core);

        reportProgress?.Invoke("Scanning devices…", 75);
        // Seed the OSC loopback guard from the engine's saved listener
        // settings, then report the current devices. AttachCore() already
        // reports devices once; the explicit call keeps startup correct if that
        // behavior changes. The view model re-syncs the listener whenever the
        // operator edits OSC settings.
        var startupSnapshot = Core.Snapshot();
        Sink.ConfigureOscListener(startupSnapshot.OscEnabled, startupSnapshot.OscListenPort);
        Sink.ReportDevices();

        reportProgress?.Invoke("Loading workspace…", 95);

        // The dialog, picker and clipboard services read App statics at call
        // time, so they need no arguments. The dispatcher wraps the UI queue.
        Dialogs = new DialogService();
        Pickers = new FilePickerService();
        Clipboard = new ClipboardService();
        var dispatcher = new UiDispatcher(UIDispatcher);

        Workspace = new WorkspaceViewModel(Core, Sink, dispatcher, Dialogs, Pickers, Clipboard);
        Workspace.PropertyChanged += OnWorkspacePropertyChanged;
        Workspace.FailureReported += OnWorkspaceFailure;
        Workspace.ShowSettingsRequested += OnShowSettingsRequested;

        // The visible startup surface is Welcome: no cue list, no transport,
        // until the operator creates a show, opens one or drops a file.
        Workspace.ShowsWelcome = true;

        // The engine can already be faulted when a show is restored. Record
        // that state once rather than waiting for a transition.
        _lastEngineFaulted = Workspace.Snapshot.EngineFaulted;
        if (_lastEngineFaulted)
        {
            try
            {
                CrashReporter.Current.Report("ENGINE_FAULTED", "other");
                AppLog.Error("ENGINE_FAULTED", "other");
            }
            catch (Exception error)
            {
                Debug.WriteLine($"Could not report the engine fault: {error}");
            }

            ShowErrorWindow("ENGINE_FAULTED");
        }
    }

    private void OnMainWindowClosed(object sender, WindowEventArgs args)
    {
        if (_transitioningToWelcome)
        {
            return;
        }

        Shutdown();
    }

    /// <summary>
    /// Stops polling, disposes the view model, the sink and the core in that
    /// order, deletes the heartbeat and ends the process.
    /// </summary>
    private void Shutdown()
    {
        if (_shutdownStarted)
        {
            return;
        }

        _shutdownStarted = true;

        try
        {
            _settingsWindow?.Close();
            _settingsWindow = null;
            if (_welcomeWindow is { } welcome)
            {
                welcome.Closed -= OnWelcomeWindowClosed;
                _welcomeWindow = null;
                welcome.Close();
            }
            _crashReportWindow?.Close();
            _errorWindow?.Close();
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Could not close the auxiliary windows: {error}");
        }

        try
        {
            if (Workspace is not null)
            {
                Workspace.PropertyChanged -= OnWorkspacePropertyChanged;
                Workspace.FailureReported -= OnWorkspaceFailure;
                Workspace.ShowSettingsRequested -= OnShowSettingsRequested;
            }
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Could not detach the workspace: {error}");
        }

        // Stop audio before the core that owns it is released.
        try
        {
            Core?.HardStop();
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Could not hard stop the core: {error}");
        }

        try
        {
            Workspace?.StopPolling();
            // Unsubscribes the view model from sink events before it goes away.
            Workspace?.Dispose();
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Failed to stop the workspace: {error}");
        }

        // Sink before core: the reverse order can deliver AudioFinished into a
        // disposed Core. Dispose() is idempotent in both types.
        try
        {
            Sink?.Dispose();
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Failed to dispose the output sink: {error}");
        }

        try
        {
            Core?.Dispose();
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Failed to dispose the core: {error}");
        }

        if (_pendingUpdateManager is not null && _pendingUpdate is not null)
        {
            try
            {
                _pendingUpdateManager.WaitExitThenApplyUpdates(
                    _pendingUpdate,
                    silent: true,
                    restart: true);
            }
            catch (Exception error)
            {
                Debug.WriteLine($"Failed to apply the pending update: {error}");
            }
        }

        _pendingUpdateManager = null;
        _pendingUpdate = null;

        // A normal exit must delete the heartbeat before anything else can
        // throw, otherwise the next launch reports this run as an unexpected
        // termination.
        try
        {
            CrashReporter.Current.Shutdown();
            AppLog.Info("APP_EXIT");
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Failed to finish diagnostics: {error}");
        }

        Workspace = null!;
        Core = null!;
        Sink = null!;
        Dialogs = null!;
        Pickers = null!;
        Clipboard = null!;

        try
        {
            Exit();
        }
        catch (Exception)
        {
            // Shutdown may already be in progress.
        }
    }

    internal static void NotifyMainWindowClosed()
    {
        if (Application.Current is App app)
        {
            app.Shutdown();
        }
    }

    internal static Task CheckForUpdatesNowAsync()
        => Application.Current is App app
            ? app.CheckForUpdatesAsync(userInitiated: true)
            : Task.CompletedTask;

    private bool AudioMayBeLive =>
        Workspace is { RunningCount: > 0 } || Workspace is { IsPanicking: true };

    private static bool IsRunningPrerelease()
    {
        var info = typeof(App).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;
        if (string.IsNullOrEmpty(info))
        {
            return false;
        }

        var plus = info.IndexOf('+');
        var semver = plus >= 0 ? info[..plus] : info;
        return semver.Contains('-', StringComparison.Ordinal);
    }

    /// <summary>
    /// Checks GitHub Releases via Velopack and prompts before downloading or restarting.
    /// Prerelease builds (alpha/beta) opt into prerelease feeds so beta users keep receiving updates.
    /// When cues are running or the show has unsaved changes, the downloaded update waits until exit.
    /// </summary>
    private async Task CheckForUpdatesAsync(bool userInitiated)
    {
        if (_shutdownStarted || (!userInitiated && _updateCheckStarted))
        {
            return;
        }

        _updateCheckStarted = true;

        try
        {
            if (!userInitiated)
            {
                await Task.Delay(TimeSpan.FromSeconds(2));
            }

            if (_shutdownStarted)
            {
                return;
            }

            var includePrerelease = IsRunningPrerelease();
            var manager = new UpdateManager(new GithubSource(
                UpdateRepositoryUrl,
                accessToken: null,
                prerelease: includePrerelease));

            if (!manager.IsInstalled)
            {
                if (userInitiated && Dialogs is not null)
                {
                    await Dialogs.ShowAsync(
                        "fineQ update",
                        "Automatic updates are only available in installed builds.",
                        DialogButtons.Ok);
                }

                return;
            }

            var update = await manager.CheckForUpdatesAsync();
            if (update is null)
            {
                if (userInitiated && Dialogs is not null)
                {
                    await Dialogs.ShowAsync(
                        "fineQ update",
                        "You’re up to date.",
                        DialogButtons.Ok);
                }

                return;
            }

            if (!userInitiated && AudioMayBeLive)
            {
                Debug.WriteLine("Update available, but cues are running; deferring to next launch.");
                return;
            }

            if (Dialogs is null || _shutdownStarted)
            {
                return;
            }

            var version = update.TargetFullRelease.Version;
            var answer = await Dialogs.ShowAsync(
                "fineQ update",
                $"fineQ {version} is available.\n\nDownload and restart fineQ?",
                DialogButtons.YesNo);

            if (answer != DialogResult.Yes)
            {
                return;
            }

            await manager.DownloadUpdatesAsync(update);

            if (AudioMayBeLive || Workspace?.IsDirty == true)
            {
                _pendingUpdateManager = manager;
                _pendingUpdate = update.TargetFullRelease;

                await Dialogs.ShowAsync(
                    "fineQ update",
                    "The update has been downloaded and will install when fineQ closes.",
                    DialogButtons.Ok);
                return;
            }

            manager.ApplyUpdatesAndRestart(update.TargetFullRelease);
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Update check failed: {error}");
            if (userInitiated && Dialogs is not null)
            {
                await Dialogs.ShowAsync(
                    "fineQ update",
                    "Couldn’t check for updates: " + error.Message,
                    DialogButtons.Ok);
            }
        }
    }

    private void ShowCrashReportIfAny()
    {
        try
        {
            var notice = CrashReporter.Current.TakeCrashReportNotice();
            if (notice is null)
            {
                return;
            }

            AppLog.Info("CRASH_REPORT_SHOWN");

            // Prefer the external Win32 TaskDialog; fall back to CrashReportWindow if unavailable.
            var hwnd = Window is not null
                ? WinRT.Interop.WindowNative.GetWindowHandle(Window)
                : IntPtr.Zero;
            if (NativeCrashDialog.TryShow(notice, hwnd))
            {
                Window?.Activate();
                return;
            }

            var report = new CrashReportWindow(notice);
            _crashReportWindow = report;
            report.Closed += (_, _) =>
            {
                if (ReferenceEquals(_crashReportWindow, report))
                {
                    _crashReportWindow = null;
                }
                Window?.Activate();
            };

            report.Activate();
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Could not show the crash report window: {error}");
        }
    }

    /// <summary>
    /// Forwards output/engine faults to the local reporter and the error window.
    /// The sink worker may call this from a background thread, so the platform's
    /// explicit error code is used and the window presentation is marshalled.
    /// </summary>
    private void OnOutputError(string cueId, string code, string message)
    {
        // The sink worker reports from a background thread. Marshal first so
        // the dedupe state and the error window stay on the UI thread.
        if (UIDispatcher is not null && !UIDispatcher.HasThreadAccess)
        {
            if (UIDispatcher.TryEnqueue(() => OnOutputError(cueId, code, message)))
            {
                return;
            }
        }

        var key = code + "\n" + (cueId ?? string.Empty);
        var now = DateTime.UtcNow;
        if (string.Equals(key, _lastOutputErrorKey, StringComparison.Ordinal)
            && now - _lastOutputErrorReportUtc < TimeSpan.FromSeconds(10))
        {
            return;
        }

        _lastOutputErrorKey = key;
        _lastOutputErrorReportUtc = now;

        try
        {
            CrashReporter.Current.Report(code, "other");
            AppLog.Error(code);
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Could not report the output error: {error}");
        }

        ShowErrorWindow(code);
    }

    private void OnWorkspaceFailure(string code, string cueKind)
    {
        var normalized = CrashReporter.NormalizeErrorCode(code);
        AppLog.Error(normalized);
        if (ShowErrorWindow(normalized))
        {
            // Every presented error has a local report, so the window's Send report
            // button acts on the report the operator is reading.
            CrashReporter.Current.Report(normalized, cueKind);
        }
    }

    private void OnWorkspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(WorkspaceViewModel.ShowsWelcome))
        {
            if (Workspace?.ShowsWelcome == false)
            {
                RequestOpenMainWindow();
            }
            else if (Workspace?.ShowsWelcome == true && _mainWindow is not null)
            {
                RequestReturnToWelcome();
            }

            return;
        }

        if (e.PropertyName is not nameof(WorkspaceViewModel.Snapshot))
        {
            return;
        }

        var faulted = Workspace?.Snapshot.EngineFaulted == true;
        if (faulted && !_lastEngineFaulted)
        {
            CrashReporter.Current.Report("ENGINE_FAULTED", "other");
            AppLog.Error("ENGINE_FAULTED", "other");
            ShowErrorWindow("ENGINE_FAULTED");
        }

        _lastEngineFaulted = faulted;
    }

    /// <summary>
    /// Opens the native error window for a nonfatal failure and returns true
    /// when the notice was presented (or replaced the content of an open
    /// window). Only one window is kept, and the same code inside the dedupe
    /// interval is ignored so a failing device cannot stack windows. Before the
    /// shell is visible, codes are queued; those calls return false because
    /// nothing was presented yet.
    /// </summary>
    private bool ShowErrorWindow(string? code)
    {
        if (_shutdownStarted)
        {
            return false;
        }

        var normalized = CrashReporter.NormalizeErrorCode(code);

        if (!_shellReady || UIDispatcher is null)
        {
            if (!_pendingErrorCodes.Contains(normalized))
            {
                _pendingErrorCodes.Add(normalized);
            }

            return false;
        }

        if (!UIDispatcher.HasThreadAccess)
        {
            if (UIDispatcher.TryEnqueue(() => ShowErrorWindow(normalized)))
            {
                return false;
            }

            if (!_pendingErrorCodes.Contains(normalized))
            {
                _pendingErrorCodes.Add(normalized);
            }

            return false;
        }

        var now = DateTime.UtcNow;
        if (_errorWindowShownUtc.TryGetValue(normalized, out var shownUtc)
            && now - shownUtc < ErrorWindowDedupe)
        {
            return false;
        }

        _errorWindowShownUtc[normalized] = now;
        PruneErrorDedupe(now);

        var notice = ErrorNotice.For(normalized);
        try
        {
            if (_errorWindow is ErrorWindow open)
            {
                open.Present(notice);
                open.Activate();
                return true;
            }

            var window = new ErrorWindow(notice);
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_errorWindow, window))
                {
                    _errorWindow = null;
                }
            };

            _errorWindow = window;
            window.Activate();
            return true;
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Could not show the error window: {error}");
            return false;
        }
    }

    private void DrainPendingErrors()
    {
        if (_pendingErrorCodes.Count == 0)
        {
            return;
        }

        var codes = _pendingErrorCodes.ToArray();
        _pendingErrorCodes.Clear();
        foreach (var code in codes)
        {
            ShowErrorWindow(code);
        }
    }

    private void PruneErrorDedupe(DateTime nowUtc)
    {
        if (_errorWindowShownUtc.Count < 16)
        {
            return;
        }

        foreach (var code in _errorWindowShownUtc
                     .Where(entry => nowUtc - entry.Value > TimeSpan.FromMinutes(5))
                     .Select(entry => entry.Key)
                     .ToArray())
        {
            _errorWindowShownUtc.Remove(code);
        }
    }

    private void OnXamlUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        e.Handled = true;

        try
        {
            CrashReporter.Current.CaptureException(e.Exception, "crash", "UNEXPECTED", "other");
            BugSplatCrashService.CaptureException(e.Exception);
            AppLog.Error("UNEXPECTED");
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Could not record the unhandled exception: {error}");
        }

        try
        {
            ShowNativeFatalError(
                "UNEXPECTED",
                "fineQ has to close",
                "fineQ hit an unexpected error and has to close. Open fineQ again to continue.");
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Could not show the fatal error dialog: {error}");
        }

        Environment.Exit(1);
    }

    private static void OnDomainUnhandledException(object sender, System.UnhandledExceptionEventArgs e)
    {
        try
        {
            if (e.ExceptionObject is Exception exception)
            {
                CrashReporter.Current.CaptureException(exception, "crash", "UNEXPECTED", "other");
                BugSplatCrashService.CaptureException(exception);
            }
            else
            {
                CrashReporter.Current.Report("UNEXPECTED", "other", "crash");
            }

            AppLog.Error("UNEXPECTED");
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Could not record the domain exception: {error}");
        }

        Debug.WriteLine($"Unhandled exception: {e.ExceptionObject}");
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        try
        {
            CrashReporter.Current.CaptureException(e.Exception, "error", "UNEXPECTED", "other");
            AppLog.Warn("UNEXPECTED");
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Could not record the task exception: {error}");
        }

        e.SetObserved();
        Debug.WriteLine($"Unobserved task exception: {e.Exception}");
    }

    internal void ReportStartupFailure(Exception error)
    {
        try
        {
            var dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "fineQ");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.WriteAllText(
                System.IO.Path.Combine(dir, "last-startup-error.txt"),
                $"{DateTime.UtcNow:O}{Environment.NewLine}{error}{Environment.NewLine}");
        }
        catch (Exception)
        {
        }

        try
        {
            CrashReporter.Current.CaptureException(error, "crash", "STARTUP_FAILED", "other");
            AppLog.Error("STARTUP_FAILED");
        }
        catch (Exception diagnosticsError)
        {
            Debug.WriteLine($"Could not record the startup failure: {diagnosticsError}");
        }

        try
        {
            ShowNativeFatalError(
                "STARTUP_FAILED",
                "fineQ could not start",
                "fineQ hit an unexpected error while starting. Open fineQ again to continue.");
        }
        catch (Exception)
        {
            // No dialog can be presented; the exit below still runs.
        }
        finally
        {
            Environment.Exit(1);
        }
    }

    /// <summary>
    /// Last-resort path for a failure before the App instance exists. Nothing
    /// here may throw: the process is already terminating and there is no
    /// dispatcher, window or XAML runtime to report to.
    /// </summary>
    private static void ReportPreAppStartupFailure(Exception error)
    {
        try
        {
            CrashReporter.Current.CaptureException(error, "crash", "STARTUP_FAILED", "other");
            AppLog.Error("STARTUP_FAILED");
        }
        catch (Exception)
        {
            // Diagnostics must never hide the failure they were meant to record.
        }

        try
        {
            ShowNativeFatalError(
                "STARTUP_FAILED",
                "fineQ could not start",
                "fineQ hit an unexpected error while starting. Open fineQ again to continue.");
        }
        catch (Exception)
        {
            // No dialog can be presented; the exit below still runs.
        }
        finally
        {
            Environment.Exit(1);
        }
    }

    /// <summary>
    /// Presents a fatal notice with a native Win32 message box. WinUI types are
    /// deliberately not used here: the startup failure may have been caused by
    /// the very runtime or resources a XAML window needs. The dialog, the
    /// clipboard copy and the version strings are all guarded so a broken UI
    /// cannot leave a half-dead process running.
    /// </summary>
    private static void ShowNativeFatalError(string code, string title, string message)
    {
        var safeCode = CrashReporter.NormalizeErrorCode(code);

        var meta = "Version " + CrashReporter.AppVersion
                   + " (build " + CrashReporter.AppBuild + ")  -  "
                   + DateTime.Now.ToString("f", CultureInfo.CurrentCulture);
        var reporting = "Reporting: " + (CrashReporter.Current.ConsentEnabled ? "on" : "off");

        string events;
        try
        {
            events = AppLog.ReadExcerpt(10);
        }
        catch (Exception)
        {
            events = string.Empty;
        }

        var details = new StringBuilder();
        details.AppendLine("fineQ error");
        details.AppendLine("Code: " + safeCode);
        details.AppendLine("Title: " + title);
        details.AppendLine("Detail: " + message);
        details.AppendLine(meta);
        details.AppendLine(reporting);
        details.AppendLine();
        details.AppendLine("Recent events (redacted):");
        details.AppendLine(events);

        TryCopyToClipboard(details.ToString());

        var text = title + "\n\n"
                   + message + "\n\n"
                   + "Code: " + safeCode + "\n"
                   + meta + "\n"
                   + reporting + "\n\n"
                   + events + "\n\n"
                   + "The details were copied to the clipboard. Press OK to quit fineQ.";

        MessageBoxNative(WindowHandle, text, title, MbOk | MbIconError | MbSetForeground | MbTopMost);
    }

    /// <summary>
    /// Copies text with the Win32 clipboard. This is the fallback before the
    /// WinUI clipboard service exists, and it must not throw.
    /// </summary>
    private static void TryCopyToClipboard(string text)
    {
        nint memory = 0;
        var opened = false;

        try
        {
            for (var attempt = 0; attempt < 5 && !opened; attempt++)
            {
                opened = OpenClipboard(nint.Zero);
                if (!opened)
                {
                    Thread.Sleep(20);
                }
            }

            if (!opened)
            {
                return;
            }

            if (!EmptyClipboard())
            {
                return;
            }

            var bytes = Encoding.Unicode.GetBytes(text + "\0");
            memory = GlobalAlloc(GmemMoveable | GmemZeroInit, (nuint)bytes.Length);
            if (memory == 0)
            {
                return;
            }

            var target = GlobalLock(memory);
            if (target == 0)
            {
                return;
            }

            Marshal.Copy(bytes, 0, target, bytes.Length);
            GlobalUnlock(memory);

            if (SetClipboardData(CfUnicodeText, memory) == 0)
            {
                return;
            }

            // Ownership of the block moved to the clipboard.
            memory = 0;
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Could not copy the error details: {error}");
        }
        finally
        {
            if (memory != 0)
            {
                GlobalFree(memory);
            }

            if (opened)
            {
                CloseClipboard();
            }
        }
    }

    // ---------------------------------------------------------------------
    // Native interop
    // ---------------------------------------------------------------------

    /// <summary>
    /// user32!MessageBoxW. hWnd is the main window when one exists, otherwise
    /// 0 for an ownerless topmost box.
    /// </summary>
    [DllImport("user32.dll", EntryPoint = "MessageBoxW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int MessageBoxNative(nint hWnd, string lpText, string lpCaption, uint uType);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(nint hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetClipboardData(uint uFormat, nint hMem);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalAlloc(uint uFlags, nuint dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalLock(nint hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(nint hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalFree(nint hMem);
}
