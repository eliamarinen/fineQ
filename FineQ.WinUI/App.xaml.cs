using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FineQ.Windows.Platform;
using FineQ.Windows.Services;
using FineQ.Windows.ViewModels;
using FineQ.Windows.Views;
using Microsoft.UI.Xaml;
using uniffi.fineq_ffi;
using Velopack;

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
    private static readonly TimeSpan LaunchScreenMinimum = TimeSpan.FromMilliseconds(1300);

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
    private Window? _crashReportWindow;
    private Window? _errorWindow;

    private readonly Dictionary<string, DateTime> _errorWindowShownUtc = new(StringComparer.Ordinal);
    private readonly List<string> _pendingErrorCodes = new();

    private string? _lastOutputErrorKey;
    private DateTime _lastOutputErrorReportUtc = DateTime.MinValue;
    private DateTime _lastOutputErrorHandledUtc = DateTime.MinValue;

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

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        base.OnLaunched(args);

        try
        {
            // The launch surface is part of MainPage, so the window comes up
            // before the engine starts. App hands the window its shell only
            // after the workspace exists.
            var window = new MainWindow();
            Window = window;
            WindowHandle = WinRT.Interop.WindowNative.GetWindowHandle(window);
            UIDispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();

            window.Closed += OnMainWindowClosed;
            window.Activate();

            var launchStarted = Stopwatch.StartNew();

            // Give the launch surface a frame to paint before the synchronous
            // engine construction occupies the UI thread. The dwell is measured
            // from Activate(), so this delay does not extend it.
            await Task.Delay(60);

            await ComposeAsync(window, launchStarted);
        }
        catch (Exception error)
        {
            ReportStartupFailure(error);
        }
    }

    private async Task ComposeAsync(MainWindow window, Stopwatch launchStarted)
    {
        if (_shutdownStarted)
        {
            return;
        }

        // Starts the local heartbeat and detects a previous run that never shut
        // down. Nothing is uploaded unless the operator has already opted in.
        CrashReporter.Current.Initialize();
        AppLog.Info("APP_START");

        // The sink is created first because the live core owns it for its
        // lifetime. It queues output work and never calls back into Core from
        // Enqueue().
        Sink = new WindowsOutputSink();
        Sink.OutputError += OnOutputError;
        Core = uniffi.fineq_ffi.Core.Live(Sink);

        // Core only learns that an audio voice finished, and receives meter and
        // device reports, through the sink's Core reference. Attach it before
        // the first cue can start.
        Sink.AttachCore(Core);

        // Seed the OSC loopback guard from the engine's saved listener
        // settings, then report the current devices. AttachCore() already
        // reports devices once; the explicit call keeps startup correct if that
        // behavior changes. The view model re-syncs the listener whenever the
        // operator edits OSC settings.
        var startupSnapshot = Core.Snapshot();
        Sink.ConfigureOscListener(startupSnapshot.OscEnabled, startupSnapshot.OscListenPort);
        Sink.ReportDevices();

        // The dialog, picker and clipboard services read App statics at call
        // time, so they need no arguments. The dispatcher wraps the UI queue.
        Dialogs = new DialogService();
        Pickers = new FilePickerService();
        Clipboard = new ClipboardService();
        var dispatcher = new UiDispatcher(UIDispatcher);

        Workspace = new WorkspaceViewModel(Core, Sink, dispatcher, Dialogs, Pickers, Clipboard);
        Workspace.PropertyChanged += OnWorkspacePropertyChanged;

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

        // Build the shell views now that Workspace exists, then keep the launch
        // surface up for the remainder of its minimum dwell.
        window.PrepareShell();

        var remaining = LaunchScreenMinimum - launchStarted.Elapsed;
        if (remaining > TimeSpan.Zero)
        {
            await Task.Delay(remaining);
        }

        window.FinishLaunch();

        // Let the launch surface finish its short fade before a deferred error
        // or crash report window opens on top of the shell.
        await Task.Delay(220);

        // Deferred startup faults can open on top of a real shell now.
        _shellReady = true;
        DrainPendingErrors();

        Workspace.StartPolling();
        ShowCrashReportIfAny();
    }

    private void OnMainWindowClosed(object sender, WindowEventArgs args)
    {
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
            _crashReportWindow?.Close();
            _errorWindow?.Close();
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Could not close the report windows: {error}");
        }

        try
        {
            if (Workspace is not null)
            {
                Workspace.PropertyChanged -= OnWorkspacePropertyChanged;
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
    /// The sink worker may call this from a background thread, so only stable
    /// codes leave this method and the window presentation is marshalled.
    /// </summary>
    private void OnOutputError(string cueId, string message)
    {
        // The sink worker reports from a background thread. Marshal first so
        // the dedupe state and the error window stay on the UI thread.
        if (UIDispatcher is not null && !UIDispatcher.HasThreadAccess)
        {
            if (UIDispatcher.TryEnqueue(() => OnOutputError(cueId, message)))
            {
                return;
            }
        }

        var code = ClassifyOutputError(message);

        // The view model mirrors this event into OutputError, whose banner text
        // would otherwise open a second window with a different code.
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

    private void OnWorkspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(WorkspaceViewModel.OutputError))
        {
            var message = Workspace?.OutputError;
            if (string.IsNullOrWhiteSpace(message))
            {
                return;
            }

            // An output fault mirrors into the same banner right after
            // OnOutputError has already classified and shown it.
            if (DateTime.UtcNow - _lastOutputErrorHandledUtc < TimeSpan.FromSeconds(3))
            {
                return;
            }

            var code = ClassifyWorkspaceError(message);
            if (code.Length == 0)
            {
                // Validation prompts and file notices stay in the inline banner.
                return;
            }

            AppLog.Error(code);
            if (ShowErrorWindow(code))
            {
                CrashReporter.Current.Report(code, "other");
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

    /// <summary>
    /// Maps the workspace banner text to an error code, or returns an empty
    /// string for validation prompts and file notices that belong in the banner
    /// only. The show name in those sentences is never copied anywhere.
    /// </summary>
    private static string ClassifyWorkspaceError(string message)
    {
        var text = message.TrimStart();

        // Covers "Couldn't" and the typographic apostrophe the view model uses.
        if (!text.StartsWith("Couldn", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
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

    private void OnXamlUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        e.Handled = true;

        try
        {
            CrashReporter.Current.CaptureException(e.Exception, "crash", "UNEXPECTED", "other");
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

    private void ReportStartupFailure(Exception error)
    {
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
