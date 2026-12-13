using System;
using System.ComponentModel;
using System.Diagnostics;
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

    private Core? _core;
    private WindowsOutputSink? _sink;
    private WorkspaceViewModel? _workspace;
    private LaunchScreen? _launchScreen;

    private bool _updateCheckStarted;
    private UpdateManager? _pendingUpdateManager;
    private VelopackAsset? _pendingUpdate;

    private bool _lastEngineFaulted;
    private string? _lastOutputErrorKey;
    private DateTime _lastOutputErrorReportUtc = DateTime.MinValue;

    /// <summary>
    /// Custom entry point installed through &lt;StartupObject&gt;. Velopack must handle its
    /// own startup arguments (install, uninstall, update hooks) before any WPF type is
    /// touched. App.xaml is compiled as a Page so the SDK does not generate a second Main.
    /// </summary>
    [STAThread]
    private static void Main(string[] args)
    {
        VelopackApp.Build().Run();

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // The launch screen is the only window for a moment. Keep WPF from treating its
        // close as the end of the app; the normal mode is restored once the main window is
        // visible.
        ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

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
        CrashReporter.Current.CaptureException(error, "crash", "UNEXPECTED", "other");

        MessageBox.Show(
            $"fineQ could not start.\n\n{error.Message}",
            "fineQ",
            MessageBoxButton.OK,
            MessageBoxImage.Error);

        Shutdown(1);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        CloseLaunchScreen();

        CrashReporter.Current.CaptureException(e.Exception, "crash", "UNEXPECTED", CurrentCueKind());

        MessageBox.Show(
            $"fineQ encountered an unexpected error and will close.\n\n{e.Exception.Message}",
            "fineQ",
            MessageBoxButton.OK,
            MessageBoxImage.Error);

        Shutdown(1);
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

        Debug.WriteLine($"Unhandled exception: {e.ExceptionObject}");
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        CrashReporter.Current.CaptureException(e.Exception, "error", "UNEXPECTED", CurrentCueKind());
        e.SetObserved();
        Debug.WriteLine($"Unobserved task exception: {e.Exception}");
    }

    /// <summary>
    /// Forwards output/engine faults to the local reporter. The sink worker may call this
    /// from a background thread, so the cue lookup is marshalled to the dispatcher and the
    /// message itself is only inspected for a stable code, never stored.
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

        var text = message ?? string.Empty;
        var code = text.IndexOf("device", StringComparison.OrdinalIgnoreCase) >= 0
                   || text.IndexOf("offline", StringComparison.OrdinalIgnoreCase) >= 0
                   || text.IndexOf("audio output", StringComparison.OrdinalIgnoreCase) >= 0
            ? "AUDIO_DEVICE_LOST"
            : text.IndexOf("engine", StringComparison.OrdinalIgnoreCase) >= 0
                ? "ENGINE_FAULTED"
                : "UNEXPECTED";

        var key = code + "\n" + (cueId ?? string.Empty);
        var now = DateTime.UtcNow;
        if (string.Equals(key, _lastOutputErrorKey, StringComparison.Ordinal)
            && now - _lastOutputErrorReportUtc < TimeSpan.FromSeconds(10))
        {
            return;
        }

        _lastOutputErrorKey = key;
        _lastOutputErrorReportUtc = now;
        CrashReporter.Current.Report(code, CueKindForCueId(cueId));
    }

    private void OnWorkspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not nameof(WorkspaceViewModel.Snapshot))
        {
            return;
        }

        var faulted = _workspace?.Snapshot?.EngineFaulted == true;
        if (faulted && !_lastEngineFaulted)
        {
            CrashReporter.Current.Report("ENGINE_FAULTED", CurrentCueKind());
        }

        _lastEngineFaulted = faulted;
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
