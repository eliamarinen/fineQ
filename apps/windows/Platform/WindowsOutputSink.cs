using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using uniffi.fineq_ffi;

namespace FineQ.Windows.Platform
{
    /// <summary>
    /// The Windows <c>OutputSink</c> passed to <c>Core.Live</c>.
    ///
    /// <see cref="Enqueue"/> only pattern-matches the event and posts it to the per-output
    /// background queues. It never calls Core and never touches NAudio, so the Rust engine
    /// lock is held for microseconds. Core is called back later, from the output threads, for
    /// <c>AudioFinished</c>, meters and device reports.
    ///
    /// Integration: construct with <c>new WindowsOutputSink()</c> (the shape used by
    /// App.xaml.cs), then call <see cref="AttachCore"/> with the Core returned by
    /// <c>Core.Live(sink)</c> once it exists. Without a Core the outputs still play, but the
    /// engine cannot be told that a voice finished, so its running state would not clear.
    /// The <c>WindowsOutputSink(Core)</c> constructor is available when the Core already
    /// exists.
    /// </summary>
    internal sealed class WindowsOutputSink : OutputSink, IDisposable
    {
        private readonly AudioOutput _audio = new();
        private readonly MidiOutput _midi = new();
        private readonly OscOutput _osc = new();
        private readonly OscInput _oscInput;
        private volatile Core? _core;
        private volatile bool _disposed;
        private int _missingCoreWarned;

        internal WindowsOutputSink()
        {
            _oscInput = new OscInput(() => _core);
            _audio.Error += Report;
            _audio.Finished += OnAudioFinished;
            _audio.Meters += OnMeters;
            _midi.Error += Report;
            _osc.Error += Report;
            _oscInput.Error += Report;
        }

        internal WindowsOutputSink(Core core) : this()
        {
            AttachCore(core);
        }

        /// <summary>
        /// Cue id and message. The id may be empty for worker/device-level failures. The view
        /// model can turn this into "Cue N: message" using its snapshot.
        /// </summary>
        internal event Action<string, string>? OutputError;

        /// <summary>
        /// Cue id, stable error code and message for diagnostics. The id may be empty for
        /// worker/device-level failures.
        /// </summary>
        internal event Action<string, string, string>? OutputFailure;

        /// <summary>The live core, or null until <see cref="AttachCore"/> is called.</summary>
        internal Core? Core => _core;

        internal AudioOutput Audio => _audio;

        internal MidiOutput Midi => _midi;

        internal OscOutput Osc => _osc;

        /// <summary>Audio outputs for the Settings device picker (System Default first).</summary>
        internal IReadOnlyList<AudioDeviceInfo> AudioDevices => DeviceRegistry.AudioDevices();

        /// <summary>MIDI outputs for the Settings device picker.</summary>
        internal IReadOnlyList<MidiDestinationInfo> MidiDestinations => DeviceRegistry.MidiDestinations();

        /// <summary>
        /// Connects the sink to the live core so voice completions, meters and device lists can
        /// be reported. Safe to call again after a new show/core is created.
        /// </summary>
        internal void AttachCore(Core core)
        {
            _core = core;
            ReportDevices();
        }

        /// <summary>
        /// Re-enumerates audio and MIDI endpoints and reports them so broken cues can be
        /// flagged. Call after a device is plugged in/removed, and on show open.
        /// </summary>
        internal void ReportDevices()
        {
            var core = _core;
            if (core == null)
            {
                return;
            }

            try
            {
                var audio = new List<string>();
                foreach (var device in DeviceRegistry.AudioDevices())
                {
                    if (device.Id.Length > 0 && !audio.Contains(device.Id))
                    {
                        audio.Add(device.Id);
                    }
                    // Older shows/patches store the plain friendly name, so report both forms.
                    if (!audio.Contains(device.Name))
                    {
                        audio.Add(device.Name);
                    }
                }

                var midi = new List<string>();
                foreach (var destination in DeviceRegistry.MidiDestinations())
                {
                    midi.Add(destination.Name);
                }

                core.ReportOutputDevices(audio.ToArray(), midi.ToArray());
            }
            catch (Exception exception)
            {
                Report(
                    string.Empty,
                    "AUDIO_DEVICE_LOST",
                    "Couldn't report output devices: " + exception.Message);
            }
        }

        /// <summary>
        /// One call for the show's OSC settings: starts/stops the inbound control listener on
        /// 127.0.0.1 and updates the outbound loopback guard. Idempotent for an unchanged
        /// enabled/port pair. Returns true when the inbound listener is bound and running.
        /// </summary>
        internal bool ConfigureOscListener(bool enabled, ushort listenPort)
        {
            var listening = _oscInput.Configure(enabled, listenPort);
            // Only guard outbound OSC when our own listener is actually bound.
            _osc.ListenEnabled = listening;
            _osc.ListenPort = listenPort;
            return listening;
        }

        /// <summary>True while the inbound OSC control listener is bound on 127.0.0.1.</summary>
        internal bool OscListening => _oscInput.IsListening;

        /// <summary>Port the inbound OSC listener is bound to, or 0 when stopped.</summary>
        internal ushort OscListenPort => _oscInput.Port;

        public void Enqueue(OutputEvent @event)
        {
            if (_disposed || @event == null)
            {
                return;
            }

            try
            {
                switch (@event)
                {
                    case OutputEvent.Devamp devamp:
                        _audio.Enqueue(devamp);
                        break;
                    case OutputEvent.Audio audio:
                        WarnIfUnattached();
                        _audio.Enqueue(audio);
                        break;
                    case OutputEvent.Fade fade:
                        _audio.Enqueue(fade);
                        break;
                    case OutputEvent.Pause pause:
                        _audio.Enqueue(pause);
                        break;
                    case OutputEvent.Stop stop:
                        _audio.Enqueue(stop);
                        break;
                    case OutputEvent.Panic panic:
                        _audio.Enqueue(panic);
                        break;
                    case OutputEvent.StopAll:
                        _audio.Enqueue((OutputEvent.StopAll)@event);
                        break;
                    case OutputEvent.Osc osc:
                        _osc.Enqueue(osc);
                        break;
                    case OutputEvent.Midi midi:
                        _midi.Enqueue(midi);
                        break;
                }
            }
            catch (Exception exception)
            {
                // A dispatch bug must not cross back into Rust as a callback exception, and
                // error handlers must not run under the engine lock.
                ThreadPool.QueueUserWorkItem(_ =>
                    Report(
                        string.Empty,
                        "AUDIO_OUTPUT_FAILED",
                        "Output dispatch failed: " + exception.Message));
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _oscInput.Dispose();
            _audio.Dispose();
            _midi.Dispose();
            _osc.Dispose();
        }

        private void OnAudioFinished(string id, ulong token)
        {
            var core = _core;
            if (core == null)
            {
                return;
            }
            try
            {
                core.AudioFinished(id, token);
            }
            catch (Exception exception)
            {
                Report(
                    id,
                    "ENGINE_FAULTED",
                    "Engine rejected audio completion: " + exception.Message);
            }
        }

        private void OnMeters(float[] levels)
        {
            var core = _core;
            if (core == null)
            {
                return;
            }
            try
            {
                core.ReportOutputLevels(levels);
            }
            catch
            {
                // Meters are advisory; never break the audio thread over them.
            }
        }

        private void Report(string id, string code, string message)
        {
            try
            {
                OutputError?.Invoke(id, message);
            }
            catch
            {
                // The view model's handler is best-effort.
            }

            try
            {
                OutputFailure?.Invoke(id, code, message);
            }
            catch
            {
                // Diagnostics handlers are best-effort too.
            }
        }

        private void WarnIfUnattached()
        {
            if (_core != null || Interlocked.Exchange(ref _missingCoreWarned, 1) != 0)
            {
                return;
            }
            Debug.WriteLine(
                "WindowsOutputSink: AttachCore(Core.Live(sink)) was not called; audio voices " +
                "cannot report completion, so running audio cues will not clear.");
        }
    }

    /// <summary>
    /// Single background thread with a serial command queue and an optional periodic tick.
    ///
    /// Device APIs (WinMM/WASAPI/MIDI) are not called from the engine callback; commands are
    /// drained in order on this thread. <see cref="Dispose"/> stops ticking, drains commands
    /// queued before shutdown (so devices/readers are released), then joins.
    /// </summary>
    internal sealed class SerialWorker : IDisposable
    {
        private readonly ConcurrentQueue<Action> _queue = new();
        private readonly AutoResetEvent _wake = new(false);
        private readonly Thread _thread;
        private readonly Action? _tick;
        private readonly int _tickMilliseconds;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private volatile bool _disposed;

        internal SerialWorker(string name, Action? tick = null, int tickMilliseconds = 10)
        {
            _tick = tick;
            _tickMilliseconds = Math.Max(1, tickMilliseconds);
            _thread = new Thread(Run)
            {
                IsBackground = true,
                Name = name
            };
            _thread.Start();
        }

        internal event Action<Exception>? UnhandledException;

        internal void Post(Action action)
        {
            if (action == null || _disposed)
            {
                return;
            }
            _queue.Enqueue(action);
            _wake.Set();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _wake.Set();

            var self = ReferenceEquals(Thread.CurrentThread, _thread);
            var joined = !self && _thread.Join(2000);
            if (joined)
            {
                _wake.Dispose();
            }
        }

        private void Run()
        {
            var nextTick = 0L;
            while (true)
            {
                while (_queue.TryDequeue(out var action))
                {
                    Invoke(action);
                }

                if (_disposed)
                {
                    break;
                }

                if (_tick != null)
                {
                    var now = _clock.ElapsedMilliseconds;
                    if (now >= nextTick)
                    {
                        nextTick = now + _tickMilliseconds;
                        Invoke(_tick);
                    }
                }

                if (_queue.IsEmpty)
                {
                    _wake.WaitOne(_tickMilliseconds);
                }
            }
        }

        private void Invoke(Action action)
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                try
                {
                    UnhandledException?.Invoke(exception);
                }
                catch
                {
                    // Reporting a worker failure must not kill the worker.
                }
            }
        }
    }
}
