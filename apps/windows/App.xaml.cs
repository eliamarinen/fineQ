using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using FineQ.Windows.Platform;
using FineQ.Windows.Services;
using FineQ.Windows.ViewModels;
using FineQ.Windows.Views;
using uniffi.fineq_ffi;
using Velopack;
using Velopack.Sources;

namespace FineQ.Windows;

/// <summary>
/// Application composition root: builds the output sink, the live core, and the workspace
/// view model, then hands the model to the main window.
/// </summary>
public partial class App : Application
{
    /// <summary>Public repository that hosts the Velopack release feed for Windows.</summary>
    private const string UpdateRepositoryUrl = "https://github.com/eliamarinen/fineQ";

    private static readonly TimeSpan LaunchScreenMinimum = TimeSpan.FromMilliseconds(1300);

    /// <summary>
    /// A repeated identifier inside this window is almost always one fault firing from the
    /// same cue or device. The error window opens once per code in this interval instead of
    /// stacking a window per event.
    /// </summary>
    private static readonly TimeSpan ErrorWindowDedupe = TimeSpan.FromSeconds(30);

    private Core? _core;
    private WindowsOutputSink? _sink;
    private WorkspaceViewModel? _workspace;
    private LaunchScreen? _launchScreen;
    private ErrorWindow? _errorWindow;
    private CrashReportWindow? _crashReportWindow;

    private readonly Dictionary<string, DateTime> _errorWindowShownUtc = new(StringComparer.Ordinal);
    private readonly List<string> _pendingErrorCodes = new();
    private bool _shellReady;

    private bool _updateCheckStarted;
    private UpdateManager? _pendingUpdateManager;
    private VelopackAsset? _pendingUpdate;

    private bool _lastEngineFaulted;
    private string? _lastOutputErrorKey;
    private DateTime _lastOutputErrorReportUtc = DateTime.MinValue;
    private DateTime _lastOutputErrorHandledUtc = DateTime.MinValue;

    /// <summary>
    /// Custom entry point installed through &lt;StartupObject&gt;. Velopack must handle its
    /// own startup arguments (install, uninstall, update hooks) before any WPF type is
    /// touched. App.xaml is compiled as a Page so the SDK does not generate a second Main.
    /// </summary>
    [STAThread]
    private static void Main(string[] args)
    {
        App? app = null;
        try
        {
            // Velopack still runs before any WPF type is touched. It may exit the process
            // for its own install/update/uninstall arguments rather than throwing.
            VelopackApp.Build().Run();

            app = new App();

            // Install the process-wide guards before any XAML is parsed. A failure in
            // InitializeComponent() (or any merged dictionary) is thrown from Main,
            // before OnStartup and before WPF's dispatcher exists, so handlers first
            // registered in OnStartup cannot see it.
            app.DispatcherUnhandledException += app.OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += app.OnDomainUnhandledException;
            TaskScheduler.UnobservedTaskException += app.OnUnobservedTaskException;

            app.InitializeComponent();
            app.Run();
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

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // The launch screen is the only window for a moment. Keep WPF from treating its
        // close as the end of the app; the normal mode is restored once the main window is
        // visible.
        ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;

        // The process-wide handlers are installed in Main before InitializeComponent().
        // Registering them here again would double every notification.

        Stopwatch? launchStarted = null;
        try
        {
            _launchScreen = new LaunchScreen();
            _launchScreen.Show();
            await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Render);
            launchStarted = Stopwatch.StartNew();
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Could not show the launch screen: {error}");
            try
            {
                _launchScreen?.AllowClose();
            }
            catch (Exception)
            {
                // The launch screen was never shown; nothing else to close.
            }

            _launchScreen = null;
            launchStarted = null;
        }

        try
        {
            // Starts the local heartbeat and detects a previous run that never shut down.
            // This never uploads anything unless the operator has already opted in.
            CrashReporter.Current.Initialize();
            AppLog.Info("APP_START");

            // The sink is created first because the live core owns it for its lifetime.
            // It must queue output work and never call back into Core from Enqueue().
            _sink = new WindowsOutputSink();
            _sink.OutputError += OnOutputError;
            _core = CreateLiveCore(_sink);

            // Core only learns that an audio voice finished (and receives meter/device
            // reports) through the sink's Core reference. Attach it before the first cue
            // can start; this is also what makes a sink created with new WindowsOutputSink()
            // equivalent to WindowsOutputSink(Core).
            _sink.AttachCore(_core);

            // Seed the OSC loopback guard from the engine's saved listener settings, then
            // report the current devices. AttachCore() already reports devices once; this
            // explicit call keeps startup correct if that behavior ever changes. NOTE: the
            // view model must call ConfigureOscListener again when the operator changes OSC
            // settings, because App only seeds the startup state.
            var startupSnapshot = _core.Snapshot();
            _sink.ConfigureOscListener(startupSnapshot.OscEnabled, startupSnapshot.OscListenPort);
            _sink.ReportDevices();

            // Integration assumption: the workspace view model accepts the already-created
            // core and the platform sink so it can wire playback callbacks and device
            // reporting itself (see docs/windows-build.md).
            _workspace = new WorkspaceViewModel(_core, _sink);
            _workspace.PropertyChanged += OnWorkspacePropertyChanged;

            // The engine can already be faulted when a show is restored. Report that state
            // once rather than waiting for a transition that may never happen.
            _lastEngineFaulted = _workspace.Snapshot?.EngineFaulted == true;
            if (_lastEngineFaulted)
            {
                CrashReporter.Current.Report("ENGINE_FAULTED", CurrentCueKind());
                AppLog.Error("ENGINE_FAULTED", CurrentCueKind());
                ShowErrorWindow("ENGINE_FAULTED");
            }

            var window = new MainWindow
            {
                DataContext = _workspace,
            };

            // WelcomeView is hosted inside MainWindow. Start the shell in welcome mode so the
            // visible startup surface is Welcome (no cue list, no transport) until the
            // operator creates a show, opens/browses for one, or drops a show/audio file.
            _workspace.ShowsWelcome = true;

            // Keep a real main window assigned before the launch screen closes: under
            // ShutdownMode.OnMainWindowClose, closing the last window (the launch screen)
            // must not end the process before the main window appears.
            MainWindow = window;

            if (launchStarted is not null)
            {
                var remaining = LaunchScreenMinimum - launchStarted.Elapsed;
                if (remaining > TimeSpan.Zero)
                {
                    await Task.Delay(remaining);
                }
            }

            CloseLaunchScreen();
            window.Show();
            ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose;

            // The shell exists now, so deferred startup faults and the previous run's crash
            // report can open on top of a real main window instead of behind the launch
            // screen.
            _shellReady = true;
            DrainPendingErrors();
            ShowCrashReportIfAny();

            _workspace.StartPolling();

            // Check only after the window is visible and polling has started. The task is
            // deliberately not awaited: a slow or offline GitHub lookup must never delay
            // startup, and CheckForUpdatesAsync swallows its own failures.
            _ = CheckForUpdatesAsync();
        }
        catch (Exception error)
        {
            CloseLaunchScreen();
            ReportStartupFailure(error);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        CloseLaunchScreen();

        // A normal exit must delete the heartbeat before any cleanup can throw, otherwise the
        // next launch would report this run as an unexpected termination.
        CrashReporter.Current.Shutdown();
        AppLog.Info("APP_EXIT");

        try
        {
            if (_workspace is not null)
            {
                _workspace.PropertyChanged -= OnWorkspacePropertyChanged;
            }

            if (_sink is not null)
            {
                _sink.OutputError -= OnOutputError;
            }

            _workspace?.StopPolling();
            // Unsubscribes the view model from sink events before the sink goes away.
            _workspace?.Dispose();
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Failed to stop the workspace: {error}");
        }

        // Stop the output workers before freeing the core they call back into; the reverse
        // order can deliver AudioFinished into a disposed Core. Dispose() is idempotent in
        // both WindowsOutputSink and the generated bindings.
        _sink?.Dispose();
        _core?.Dispose();

        _core = null;
        _sink = null;
        _workspace = null;

        // A downloaded update that was deferred because cues were running is installed
        // now that audio has been stopped and the core is gone. The updater waits for
        // this process to exit, so launching it here is safe; a failure must not block
        // shutdown.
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

        DispatcherUnhandledException -= OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;

        base.OnExit(e);
    }

    /// <summary>
    /// Checks GitHub Releases for a newer Windows build. Runs unattended, so every failure
    /// is swallowed: not being installed by Velopack, an offline machine, a rate limit or
    /// a malformed feed must leave the running app untouched.
    ///
    /// The operator is asked before anything is downloaded or installed. When cues are
    /// running the update is only downloaded and queued for OnExit, because restarting
    /// under live audio would cut playback.
    /// </summary>
    private async Task CheckForUpdatesAsync()
    {
        if (_updateCheckStarted)
        {
            return;
        }

        _updateCheckStarted = true;

        try
        {
            var manager = new UpdateManager(new GithubSource(
                UpdateRepositoryUrl,
                accessToken: null,
                prerelease: false));

            // Running from bin/Debug or the raw publish folder is not a Velopack install;
            // checking would throw NotInstalledException.
            if (!manager.IsInstalled)
            {
                return;
            }

            var update = await manager.CheckForUpdatesAsync();
            if (update is null)
            {
                return;
            }

            // Never interrupt an operator mid-show with a modal prompt or a restart. If
            // audio is live now, the next launch can offer the same update.
            if (AudioMayBeLive)
            {
                Debug.WriteLine("Update available, but cues are running; deferring to the next launch.");
                return;
            }

            var version = update.TargetFullRelease.Version;
            var answer = MessageBox.Show(
                $"fineQ {version} is available.\n\nDownload it now and restart fineQ?\n\n" +
                "If cues are running, fineQ waits until it closes before installing.",
                "fineQ update",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);

            if (answer != MessageBoxResult.Yes)
            {
                return;
            }

            await manager.DownloadUpdatesAsync(update);

            if (AudioMayBeLive)
            {
                // Do not call WaitExitThenApplyUpdates yet: the updater only tolerates a
                // 60 second grace period and would kill a show that is still running.
                _pendingUpdateManager = manager;
                _pendingUpdate = update.TargetFullRelease;

                MessageBox.Show(
                    "The update has been downloaded and will be installed when fineQ closes.",
                    "fineQ update",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            manager.ApplyUpdatesAndRestart(update.TargetFullRelease);
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Update check failed: {error}");
        }
    }

    /// <summary>True while a cue is playing/paused or a panic fade may still be sounding.</summary>
    private bool AudioMayBeLive =>
        _workspace is { RunningCount: > 0 } || _workspace is { IsPanicking: true };

    /// <summary>
    /// Single composition seam for the live engine. The service layer is expected to take
    /// over core construction later; keeping it here means App depends only on the contract.
    /// </summary>
    private static Core CreateLiveCore(WindowsOutputSink sink) => Core.Live(sink);

    private void CloseLaunchScreen()
    {
        var splash = _launchScreen;
        _launchScreen = null;
        if (splash is null)
        {
            return;
        }

        try
        {
            splash.AllowClose();
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Could not close the launch screen: {error}");
        }
    }

    private void ReportStartupFailure(Exception error)
    {
        CloseLaunchScreen();
        CrashReporter.Current.CaptureException(error, "crash", "STARTUP_FAILED", "other");
        AppLog.Error("STARTUP_FAILED");
        ShowFatalError(ErrorNotice.For("STARTUP_FAILED", fatal: true));
    }

    /// <summary>
    /// Last-resort path for a failure before the App instance exists. Once App exists,
    /// Main uses ReportStartupFailure, which uses the same native fatal dialog.
    /// Nothing here may throw: the process is already terminating and there is no
    /// dispatcher or main window left to report to.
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
            ShowNativeFatalError(ErrorNotice.For("STARTUP_FAILED", fatal: true));
        }
        catch (Exception)
        {
            // No dialog can be presented; the shutdown below still runs.
        }
        finally
        {
            try
            {
                Application.Current?.Shutdown(1);
            }
            catch (Exception)
            {
                // Shutdown may already be in progress.
            }

            try
            {
                // There may be no Application at all when App construction failed.
                Environment.Exit(1);
            }
            catch (Exception)
            {
                // Nothing else can be done while the process is terminating.
            }
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        CloseLaunchScreen();

        CrashReporter.Current.CaptureException(e.Exception, "crash", "UNEXPECTED", CurrentCueKind());
        AppLog.Error("UNEXPECTED");
        ShowFatalError(ErrorNotice.For("UNEXPECTED", fatal: true));
    }

    /// <summary>
    /// Presents a fatal notice in a native Windows error dialog and ends the process once
    /// it is dismissed. A WPF ErrorWindow is deliberately not used here: a startup failure
    /// may have been caused by the same runtime or resources that window depends on. The
    /// dialog, the clipboard copy and the shutdown are all guarded so a broken UI cannot
    /// leave a half-dead process running.
    /// </summary>
    private static void ShowNativeFatalError(ErrorNotice notice)
    {
        var meta = "Version " + CrashReporter.AppVersion
                   + " (build " + CrashReporter.AppBuild + ")  \u00b7  "
                   + DateTime.Now.ToString("f", CultureInfo.CurrentCulture);
        var reporting = "Reporting: " + (CrashReporter.Current.ConsentEnabled ? "on" : "off");
        var events = AppLog.ReadExcerpt(10);

        var details = new StringBuilder();
        details.AppendLine("fineQ error");
        details.AppendLine("Code: " + notice.Code);
        details.AppendLine("Title: " + notice.Title);
        details.AppendLine("Detail: " + notice.Message);
        details.AppendLine(meta);
        details.AppendLine(reporting);
        details.AppendLine();
        details.AppendLine("Recent events (redacted):");
        details.AppendLine(events);

        try
        {
            Clipboard.SetText(details.ToString());
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Could not copy the error details: {error}");
        }

        var text = notice.Title + "\n\n"
                   + notice.Message + "\n\n"
                   + "Code: " + notice.Code + "\n"
                   + meta + "\n"
                   + reporting + "\n\n"
                   + events + "\n\n"
                   + "The details were copied to the clipboard. Press OK to quit fineQ.";

        try
        {
            MessageBox.Show(text, notice.Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Could not show the fatal error dialog: {error}");
        }
    }

    /// <summary>
    /// Shows a fatal notice and ends the process once it is dismissed.
    /// </summary>
    private void ShowFatalError(ErrorNotice notice)
    {
        try
        {
            _errorWindow?.Close();
            _errorWindow = null;
            ShowNativeFatalError(notice);
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Could not present the fatal error: {error}");
        }
        finally
        {
            try
            {
                Shutdown(1);
            }
            catch (Exception)
            {
                // Shutdown may already be in progress; nothing else to do.
            }
        }
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception exception)
        {
            CrashReporter.Current.CaptureException(exception, "crash", "UNEXPECTED", CurrentCueKind());
        }
        else
        {
            CrashReporter.Current.Report("UNEXPECTED", "other", "crash");
        }

        AppLog.Error("UNEXPECTED");
        Debug.WriteLine($"Unhandled exception: {e.ExceptionObject}");
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        CrashReporter.Current.CaptureException(e.Exception, "error", "UNEXPECTED", CurrentCueKind());
        AppLog.Warn("UNEXPECTED");
        e.SetObserved();
        Debug.WriteLine($"Unobserved task exception: {e.Exception}");
    }

    /// <summary>
    /// Forwards output/engine faults to the local reporter and the error window. The sink
    /// worker may call this from a background thread, so the cue lookup is marshalled to the
    /// dispatcher and the message itself is only inspected for a stable code, never stored or
    /// displayed.
    /// </summary>
    private void OnOutputError(string cueId, string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            try
            {
                Dispatcher.BeginInvoke(new Action(() => OnOutputError(cueId, message)));
            }
            catch (InvalidOperationException)
            {
                // The dispatcher is shutting down; the pending crash report is enough.
            }

            return;
        }

        var code = ClassifyOutputError(message);
        var cueKind = CueKindForCueId(cueId);

        // The view model mirrors this event into OutputError, whose banner text would
        // otherwise open a second window with a different code.
        _lastOutputErrorHandledUtc = DateTime.UtcNow;

        var key = code + "\n" + (cueId ?? string.Empty);
        var now = DateTime.UtcNow;
        if (string.Equals(key, _lastOutputErrorKey, StringComparison.Ordinal)
            && now - _lastOutputErrorReportUtc < TimeSpan.FromSeconds(10))
        {
            return;
        }

        _lastOutputErrorKey = key;
        _lastOutputErrorReportUtc = now;
        CrashReporter.Current.Report(code, cueKind);
        AppLog.Error(code, cueKind);
        ShowErrorWindow(code);
    }

    private void OnWorkspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(WorkspaceViewModel.OutputError))
        {
            var message = _workspace?.OutputError;
            if (string.IsNullOrWhiteSpace(message))
            {
                return;
            }

            // An output fault mirrors into the same banner right after OnOutputError has
            // already classified and shown it. Do not open a second window for that.
            if (DateTime.UtcNow - _lastOutputErrorHandledUtc < TimeSpan.FromSeconds(3))
            {
                return;
            }

            var code = ClassifyWorkspaceError(message);
            if (code.Length == 0)
            {
                // Validation prompts and file notices stay in the inline banner; only real
                // failures get a window.
                return;
            }

            AppLog.Error(code);
            if (ShowErrorWindow(code))
            {
                // Every presented error has a local report, so the window's Send report
                // button acts on the report the operator is reading.
                CrashReporter.Current.Report(code, "other");
            }

            return;
        }

        if (e.PropertyName is not nameof(WorkspaceViewModel.Snapshot))
        {
            return;
        }

        var faulted = _workspace?.Snapshot?.EngineFaulted == true;
        if (faulted && !_lastEngineFaulted)
        {
            CrashReporter.Current.Report("ENGINE_FAULTED", CurrentCueKind());
            AppLog.Error("ENGINE_FAULTED", CurrentCueKind());
            ShowErrorWindow("ENGINE_FAULTED");
        }

        _lastEngineFaulted = faulted;
    }

    /// <summary>
    /// Opens the native error window for a nonfatal failure and returns true when the notice
    /// was presented (or replaced the content of an open window). Only one window is kept,
    /// and the same code inside the dedupe interval is ignored so a failing device cannot
    /// stack windows. Before the shell is visible, codes are queued and shown after the main
    /// window appears; those calls return false because nothing was presented yet.
    /// </summary>
    private bool ShowErrorWindow(string? code)
    {
        var normalized = CrashReporter.NormalizeErrorCode(code);
        if (!_shellReady || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            if (!_pendingErrorCodes.Contains(normalized))
            {
                _pendingErrorCodes.Add(normalized);
            }

            return false;
        }

        if (!Dispatcher.CheckAccess())
        {
            try
            {
                Dispatcher.BeginInvoke(new Action(() => ShowErrorWindow(normalized)));
            }
            catch (InvalidOperationException)
            {
                // The dispatcher is shutting down.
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
            if (_errorWindow is { IsVisible: true } open)
            {
                open.Present(notice);
                open.Activate();
                return true;
            }

            var window = new ErrorWindow(notice)
            {
                Owner = MainWindow is { IsVisible: true } ? MainWindow : null,
            };

            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_errorWindow, window))
                {
                    _errorWindow = null;
                }
            };

            _errorWindow = window;
            window.Show();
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

    /// <summary>
    /// Shows the crash report window when the previous run left a crash report or a missed
    /// heartbeat. Taking the notice marks it as shown so later launches stay quiet.
    /// </summary>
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
            if (_crashReportWindow is { IsVisible: true } open)
            {
                open.Activate();
                return;
            }

            var window = new CrashReportWindow(notice)
            {
                Owner = MainWindow is { IsVisible: true } ? MainWindow : null,
            };

            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_crashReportWindow, window))
                {
                    _crashReportWindow = null;
                }
            };

            _crashReportWindow = window;
            window.Show();
            window.Activate();
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Could not show the crash report window: {error}");
        }
    }

    /// <summary>
    /// Maps an output fault message to a stable code. The message is inspected only for a
    /// coarse category; it is never displayed or logged.
    /// </summary>
    private static string ClassifyOutputError(string? message)
    {
        var text = message ?? string.Empty;
        if (text.Contains("device", StringComparison.OrdinalIgnoreCase)
            || text.Contains("offline", StringComparison.OrdinalIgnoreCase))
        {
            return "AUDIO_DEVICE_LOST";
        }

        if (text.Contains("engine", StringComparison.OrdinalIgnoreCase))
        {
            return "ENGINE_FAULTED";
        }

        return "AUDIO_OUTPUT_FAILED";
    }

    /// <summary>
    /// Maps the workspace banner text to an error code, or returns an empty string for the
    /// validation prompts and file notices that belong in the banner only. The show name in
    /// those sentences is never copied anywhere.
    /// </summary>
    private static string ClassifyWorkspaceError(string message)
    {
        // Only the "Couldn't ..." command failures deserve a window. Messages that start
        // with "Cue N:" come from the output sink and are already handled by
        // OnOutputError, and validation prompts must stay in the inline banner.
        var text = message.TrimStart();

        // Covers "Couldn't" and the typographic apostrophe the view model uses.
        if (!text.StartsWith("Couldn", StringComparison.OrdinalIgnoreCase))
        {
            return "";
        }

        if (text.Contains("save", StringComparison.OrdinalIgnoreCase))
        {
            return "SHOW_SAVE_FAILED";
        }

        if (text.Contains("open", StringComparison.OrdinalIgnoreCase)
            || text.Contains("refresh", StringComparison.OrdinalIgnoreCase)
            || text.Contains("create a new show", StringComparison.OrdinalIgnoreCase))
        {
            return "SHOW_LOAD_FAILED";
        }

        return "INVALID_OPERATION";
    }

    private string CurrentCueKind()
    {
        try
        {
            // The cue collection is UI-owned; do not enumerate it from a crash handler that
            // runs on another thread.
            if (!Dispatcher.CheckAccess())
            {
                return "other";
            }

            var cue = _workspace?.SelectedCue?.Cue;
            return cue is null ? "other" : CueKind(cue.Kind);
        }
        catch (Exception)
        {
            return "other";
        }
    }

    private string CueKindForCueId(string? cueId)
    {
        if (string.IsNullOrEmpty(cueId) || _workspace is null)
        {
            return "other";
        }

        foreach (var row in _workspace.Cues)
        {
            if (string.Equals(row.Cue.Id, cueId, StringComparison.Ordinal))
            {
                return CueKind(row.Cue.Kind);
            }
        }

        return "other";
    }

    private static string CueKind(KindDto kind) => kind switch
    {
        KindDto.Audio => "audio",
        KindDto.Fade => "fade",
        KindDto.Group => "group",
        KindDto.Wait => "wait",
        KindDto.Control => "control",
        KindDto.Network => "network",
        KindDto.Midi => "midi",
        KindDto.Memo => "memo",
        _ => "other",
    };
}
