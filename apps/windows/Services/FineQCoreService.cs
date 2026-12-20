#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using FineQ.Windows.Platform;
using uniffi.fineq_ffi;

namespace FineQ.Windows.Services;

/// <summary>
/// Owns the live <see cref="uniffi.fineq_ffi.Core"/> and funnels every UI call through wrappers
/// that turn UniFFI failures into <see cref="LastError"/> instead of exceptions escaping a
/// command handler.
///
/// The live core is created once with the platform <see cref="WindowsOutputSink"/>. Nothing in
/// this service calls back into the core from the sink; the platform owns that dispatch queue.
/// </summary>
internal sealed class FineQCoreService : IDisposable
{
    private readonly Core _core;
    private readonly WindowsOutputSink? _windowsSink;
    private readonly bool _ownsCore;
    private readonly bool _ownsSink;
    private bool _disposed;

    /// <summary>Creates the live core with the platform output sink, and owns both.</summary>
    public FineQCoreService()
        : this(new WindowsOutputSink(), ownsSink: true)
    {
    }

    /// <summary>Creates the live core with an explicit sink (used by integration tests).</summary>
    public FineQCoreService(OutputSink sink)
        : this(sink, ownsSink: false)
    {
    }

    private FineQCoreService(OutputSink sink, bool ownsSink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        _core = uniffi.fineq_ffi.Core.Live(sink);
        _ownsCore = true;
        _ownsSink = ownsSink;
        _windowsSink = sink as WindowsOutputSink;

        // The sink needs the core to report voice completions, meters and devices. Core lives
        // for the sink's whole lifetime, so this is the one safe place to connect them.
        if (_windowsSink is not null)
        {
            _windowsSink.AttachCore(_core);
        }
    }

    /// <summary>
    /// Wraps a core that the app already created (App.xaml.cs constructs the sink and core in
    /// startup order). The caller keeps ownership, so this wrapper does not dispose it.
    /// </summary>
    public FineQCoreService(Core core)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _ownsCore = false;
        _ownsSink = false;
        _windowsSink = null;
    }

    public Core Core => _core;

    /// <summary>The platform sink when this service created or received one.</summary>
    public WindowsOutputSink? OutputSink => _windowsSink;

    /// <summary>
    /// Message from the most recent failed call. Cleared by the next successful call.
    /// </summary>
    public string? LastError { get; private set; }

    /// <summary>Cheap snapshot read. Null when the core rejected the call.</summary>
    public Snapshot? ReadSnapshot()
    {
        return TryRun(core => core.Snapshot(), out var snapshot) ? snapshot : null;
    }

    /// <summary>10 Hz-safe live-state read. Null when the core rejected the call.</summary>
    public LiveState? ReadLiveState()
    {
        return TryRun(core => core.LiveState(), out var live) ? live : null;
    }

    public bool Open(string path) => TryRun(core => core.Open(path));

    public bool Save(string path) => TryRun(core => core.Save(path));

    public bool SaveCurrent() => TryRun(core => core.SaveCurrent());

    public bool NewShow() => TryRun(core => core.NewShow());

    public MusicuePreviewDto? PreviewMusicue(string path)
    {
        try
        {
            var preview = FineqFfiMethods.PreviewMusicue(path);
            LastError = null;
            return preview;
        }
        catch (Exception exception)
        {
            LastError = Describe(exception);
            return null;
        }
    }

    public MusicueImportResultDto? ConvertMusicueToFineq(string sourcePath, string destinationPath)
    {
        try
        {
            var result = FineqFfiMethods.ConvertMusicueToFineq(sourcePath, destinationPath);
            LastError = null;
            return result;
        }
        catch (Exception exception)
        {
            LastError = Describe(exception);
            return null;
        }
    }

    public MusicueImportResultDto? ImportMusicue(string sourcePath, string destinationPath) =>
        TryRun(core => core.ImportMusicue(sourcePath, destinationPath), out var result)
            ? result
            : null;

    /// <summary>
    /// Adds one Audio cue per file in a single Rust edit (one undo step). Returns the first new
    /// cue id, or null when the batch was rejected.
    /// </summary>
    public string? ImportAudioFiles(
        IReadOnlyList<string> paths,
        string? parentId = null,
        string? afterId = null)
    {
        if (paths.Count == 0)
        {
            return null;
        }

        var audioPaths = paths as string[] ?? paths.ToArray();
        return TryRun(core => core.AddAudioCuesIn(parentId, audioPaths, afterId), out var firstId)
            ? firstId
            : null;
    }

    public bool TryUpdateCue(CueDto dto, out bool accepted)
    {
        accepted = false;
        if (!TryRun(core => core.UpdateCue(dto), out var result))
        {
            return false;
        }

        accepted = result;
        return true;
    }

    public bool ReportOutputDevices(
        IReadOnlyList<string> audioDeviceUids,
        IReadOnlyList<string> midiDestinations)
    {
        return TryRun(core => core.ReportOutputDevices(
            audioDeviceUids as string[] ?? audioDeviceUids.ToArray(),
            midiDestinations as string[] ?? midiDestinations.ToArray()));
    }

    public bool ReportOutputLevels(IReadOnlyList<float> levels)
    {
        return TryRun(core => core.ReportOutputLevels(levels as float[] ?? levels.ToArray()));
    }

    /// <summary>Re-enumerates Windows audio/MIDI endpoints and reports them to the core.</summary>
    public bool RefreshDevices()
    {
        var sink = _windowsSink;
        if (_disposed || sink is null)
        {
            return false;
        }

        sink.ReportDevices();
        return true;
    }

    /// <summary>
    /// Keeps the OSC sender aware of fineQ's own listener so a cue addressed to fineQ cannot
    /// feed back into its input triggers. Sink configuration is safe before AttachCore: the
    /// platform output simply stores the values.
    /// </summary>
    public bool ConfigureOscListener(bool enabled, ushort listenPort)
    {
        var sink = _windowsSink;
        if (_disposed || sink is null)
        {
            return false;
        }

        sink.ConfigureOscListener(enabled, listenPort);
        return true;
    }

    public bool AudioFinished(string cueId, ulong token)
    {
        return TryRun(core => core.AudioFinished(cueId, token));
    }

    public void ResetError() => LastError = null;

    /// <summary>Runs one core call and records its failure message instead of throwing.</summary>
    public bool TryRun(Action<Core> action)
    {
        if (_disposed)
        {
            LastError = "The audio engine has been shut down.";
            return false;
        }

        try
        {
            action(_core);
            LastError = null;
            return true;
        }
        catch (Exception exception)
        {
            LastError = Describe(exception);
            return false;
        }
    }

    /// <summary>Runs one core call and records its failure message instead of throwing.</summary>
    public bool TryRun<T>(Func<Core, T> action, out T result)
    {
        if (_disposed)
        {
            LastError = "The audio engine has been shut down.";
            result = default!;
            return false;
        }

        try
        {
            result = action(_core);
            LastError = null;
            return true;
        }
        catch (Exception exception)
        {
            LastError = Describe(exception);
            result = default!;
            return false;
        }
    }

    /// <summary>
    /// Operator-facing text for a UniFFI failure. <see cref="CoreException.Failed"/> carries the
    /// Rust message separately from the generated exception's property string.
    /// </summary>
    public static string Describe(Exception exception)
    {
        return exception switch
        {
            CoreException.Failed failed => failed.message,
            UniffiException uniffi => uniffi.Message,
            _ => exception.Message,
        };
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // The sink owns output worker threads and may still call Core from those threads.
        // Stop it before releasing the Rust core.
        if (_ownsSink && _windowsSink is not null)
        {
            _windowsSink.Dispose();
        }

        if (_ownsCore)
        {
            _core.Dispose();
        }
    }
}
