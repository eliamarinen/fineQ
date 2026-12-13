using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using FineQ.Windows.Platform;
using FineQ.Windows.ViewModels;
using FineQ.Windows.Views;
using uniffi.fineq_ffi;

namespace FineQ.Windows;

/// <summary>
/// Application composition root: builds the output sink, the live core, and the workspace
/// view model, then hands the model to the main window.
/// </summary>
public partial class App : Application
{
    private Core? _core;
    private WindowsOutputSink? _sink;
    private WorkspaceViewModel? _workspace;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        try
        {
            // The sink is created first because the live core owns it for its lifetime.
            // It must queue output work and never call back into Core from Enqueue().
            _sink = new WindowsOutputSink();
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

            var window = new MainWindow
            {
                DataContext = _workspace,
            };

            MainWindow = window;
            window.Show();

            _workspace.StartPolling();
        }
        catch (Exception error)
        {
            ReportStartupFailure(error);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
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

        DispatcherUnhandledException -= OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;

        base.OnExit(e);
    }

    /// <summary>
    /// Single composition seam for the live engine. The service layer is expected to take
    /// over core construction later; keeping it here means App depends only on the contract.
    /// </summary>
    private static Core CreateLiveCore(WindowsOutputSink sink) => Core.Live(sink);

    private void ReportStartupFailure(Exception error)
    {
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

        MessageBox.Show(
            $"fineQ encountered an unexpected error and will close.\n\n{e.Exception.Message}",
            "fineQ",
            MessageBoxButton.OK,
            MessageBoxImage.Error);

        Shutdown(1);
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        Debug.WriteLine($"Unhandled exception: {e.ExceptionObject}");
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        e.SetObserved();
        Debug.WriteLine($"Unobserved task exception: {e.Exception}");
    }
}
