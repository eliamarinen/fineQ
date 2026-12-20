using System;
using System.Collections.Generic;
using System.Diagnostics;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using uniffi.fineq_ffi;

namespace FineQ.Windows.Platform
{
    /// <summary>
    /// Windows audio output for <see cref="OutputEvent"/> audio, fades, pause, panic and stop.
    ///
    /// Backend choice: NAudio's <c>WaveOutEvent</c> (WinMM). It is the most compatible path
    /// (any PCM/float source, per-voice device selection, automatic <c>PlaybackStopped</c> at
    /// end of stream) and is adequate for cue playback. WASAPI exclusive/shared low latency is
    /// deliberately not used; see the fallback notes below.
    ///
    /// All engine events are queued onto one background thread. The Rust callback therefore
    /// never touches NAudio and never calls Core. A 10 ms worker tick advances fades and a
    /// 50 ms cadence publishes real peak meters (from a tap at the end of the signal chain).
    ///
    /// Documented fallbacks / limitations:
    /// * Preserve pitch is approximated by resampling to the requested rate and applying an
    ///   SMB pitch shift of 1/rate. It is pitch-correct but can sound "phasey" at extremes;
    ///   the straight rate path (pitch follows speed) is used when the flag is off.
    /// * Files with more than two channels are folded to stereo (first two channels plus half
    ///   of the remaining channels).
    /// * Trimmed loops on compressed formats seek the decoder on each pass; very short loops
    ///   can show a small gap. Uncompressed WAV loops are seamless.
    /// * Load-only opens and caches a decoder; it does not pre-roll samples to the device.
    /// </summary>
    internal sealed class AudioOutput : IDisposable
    {
        private const int TickMilliseconds = 10;
        private const int MeterIntervalMilliseconds = 50;
        private const double MinRate = 0.25;
        private const double MaxRate = 4.0;

        private readonly Dictionary<string, Voice> _voices = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Fade> _fades = new(StringComparer.Ordinal);
        private readonly Dictionary<string, LoadedFile> _loaded = new(StringComparer.Ordinal);
        private readonly SerialWorker _worker;

        private long _lastTickTimestamp;
        private long _lastMeterTimestamp;
        private bool _metersPublished;
        private volatile bool _disposed;

        internal AudioOutput()
        {
            _worker = new SerialWorker("FineQ audio output", Tick, TickMilliseconds);
            _worker.UnhandledException += exception =>
                Report(string.Empty, "AUDIO_OUTPUT_FAILED", "Audio output error: " + exception.Message);
            _lastTickTimestamp = Stopwatch.GetTimestamp();
            _lastMeterTimestamp = _lastTickTimestamp;
        }

        /// <summary>Cue id (empty for worker-level failures), stable error code and message.</summary>
        internal event Action<string, string, string>? Error;

        /// <summary>Raised when a voice reaches its natural end or is stopped by a fade.</summary>
        internal event Action<string, ulong>? Finished;

        /// <summary>Aggregated post-fade/post-pan peak levels; empty when idle.</summary>
        internal event Action<float[]>? Meters;

        internal void Enqueue(OutputEvent.Audio audio) => Post(() => Start(audio));

        internal void Enqueue(OutputEvent.Fade fade) => Post(() => ApplyFade(fade));

        internal void Enqueue(OutputEvent.Pause pause) => Post(() => SetPaused(pause.Id, pause.Paused));

        internal void Enqueue(OutputEvent.Stop stop) => Post(() => StopVoice(stop.Id));

        internal void Enqueue(OutputEvent.Devamp devamp) => Post(() => Devamp(devamp.Id));

        internal void Enqueue(OutputEvent.Panic panic) => Post(() => Panic(panic.Duration));

        internal void Enqueue(OutputEvent.StopAll _) => Post(StopAllInternal);

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            // Let the worker release devices/readers before its thread exits.
            _worker.Post(StopAllInternal);
            _disposed = true;
            _worker.Dispose();
        }

        private void Post(Action action)
        {
            if (!_disposed)
            {
                _worker.Post(action);
            }
        }

        private void Start(OutputEvent.Audio e)
        {
            if (_disposed)
            {
                return;
            }

            // Starting a cue again replaces the previous voice for that id.
            RemoveVoice(e.Id);

            if (string.IsNullOrWhiteSpace(e.Path))
            {
                Fail(e, "AUDIO_OUTPUT_FAILED", "Choose an audio file");
                return;
            }

            AudioFileReader? reader = null;
            if (_loaded.Remove(e.Id, out var cached))
            {
                if (string.Equals(cached.Path, e.Path, StringComparison.OrdinalIgnoreCase))
                {
                    reader = cached.Reader;
                }
                else
                {
                    cached.Dispose();
                }
            }

            if (e.LoadOnly)
            {
                try
                {
                    reader ??= new AudioFileReader(e.Path);
                    _loaded[e.Id] = new LoadedFile(e.Path, reader);
                }
                catch (Exception exception)
                {
                    reader?.Dispose();
                    Fail(
                        e,
                        "AUDIO_OUTPUT_FAILED",
                        "Couldn't load audio: " + exception.Message,
                        finish: false);
                }
                return;
            }

            if (!DeviceRegistry.TryResolveAudioDevice(e.Device, out var deviceNumber))
            {
                reader?.Dispose();
                Fail(
                    e,
                    "AUDIO_DEVICE_LOST",
                    "Audio output is offline. Choose a device in Settings.");
                return;
            }

            Voice? voice = null;
            try
            {
                reader ??= new AudioFileReader(e.Path);

                var rate = e.Rate;
                if (double.IsNaN(rate) || double.IsInfinity(rate) || rate <= 0)
                {
                    throw new ArgumentException("Check the playback rate.");
                }
                var clamped = Math.Clamp(rate, MinRate, MaxRate);
                if (Math.Abs(clamped - rate) > 0.0001)
                {
                    Report(
                        e.Id,
                        "AUDIO_OUTPUT_FAILED",
                        $"Playback rate {rate:0.##}\u00d7 is outside {MinRate:0.##}\u2013{MaxRate:0.##}\u00d7; using {clamped:0.##}\u00d7.");
                }
                rate = clamped;

                var range = new LoopingRangeSampleProvider(reader, e.Start, e.End, e.Looping, e.Repeats);

                ISampleProvider chain = range;
                if (chain.WaveFormat.Channels > 2)
                {
                    // The pitch shifter and pan stage are stereo; fold surround down first.
                    chain = new StereoDownmixSampleProvider(chain);
                }

                if (Math.Abs(rate - 1.0) > 0.0001)
                {
                    var sourceRate = chain.WaveFormat.SampleRate;
                    // Converting to a lower rate and playing it at the source rate makes the
                    // stream faster (and higher); a higher rate makes it slower (and lower).
                    var targetRate = Math.Clamp((int)Math.Round(sourceRate / rate), 3000, 192000);
                    // Resample to a different rate, then advertise the original rate so the
                    // output plays faster/slower with matching pitch change (tape effect).
                    chain = new FixedRateSampleProvider(
                        new WdlResamplingSampleProvider(chain, targetRate),
                        sourceRate);

                    if (e.PreservePitch)
                    {
                        // Approximate time-stretch: undo the tape pitch shift.
                        chain = new SmbPitchShiftingSampleProvider(chain, 2048, 8, (float)(1.0 / rate));
                    }
                }

                chain = new StereoPanSampleProvider(chain, e.Pan);
                var baseLevel = Gain(e.Level);
                var trimGain = float.IsNaN(e.TrimDb) || e.TrimDb <= -60f
                    ? 0f
                    : (float)Math.Pow(10.0, Math.Min(12f, e.TrimDb) / 20.0);
                IntegratedFadeEnvelope? envelope = e.IntegratedFade
                    ? new IntegratedFadeEnvelope(e.IntegratedFadeCurve, e.IntegratedFadeLocked, e.IntegratedFadePoints)
                    : null;
                var initialEnv = envelope is null
                    ? 1f
                    : (float)FadeCurveMath.EvaluateIntegratedFade(envelope.Points, envelope.Curve, 0);
                var gain = new GainSampleProvider(chain, Math.Min(1f, baseLevel * trimGain * initialEnv));
                var meter = new MeterSampleProvider(gain);

                var output = new WaveOutEvent
                {
                    DeviceNumber = deviceNumber,
                    DesiredLatency = 100,
                    NumberOfBuffers = 3
                };
                var fileDuration = reader.TotalTime.TotalSeconds;
                var endBound = e.End.HasValue && e.End.Value > e.Start
                    ? Math.Min(e.End.Value, fileDuration)
                    : fileDuration;
                voice = new Voice(
                    e.Id, e.Token, output, reader, range, gain, meter,
                    e.Start, endBound, fileDuration, baseLevel, trimGain, envelope);
                reader = null; // the voice owns the reader from here

                var captured = voice!;
                output.PlaybackStopped += (_, args) => OnPlaybackStopped(captured, args);
                output.Init(new SampleToWaveProvider16(meter));
                _voices[e.Id] = voice;
                output.Play();
            }
            catch (Exception exception)
            {
                if (voice != null)
                {
                    _voices.Remove(e.Id);
                    voice.StopRequested = true;
                    voice.Dispose();
                }
                reader?.Dispose();
                Fail(
                    e,
                    "AUDIO_OUTPUT_FAILED",
                    "Couldn't start audio output: " + exception.Message);
            }
        }

        private void ApplyFade(OutputEvent.Fade e)
        {
            if (!_voices.TryGetValue(e.Target, out var voice))
            {
                return;
            }

            // Fade cues act on LevelGain only so Trim remains immutable across fades.
            var from = e.FromDb.HasValue ? Gain(e.FromDb.Value) : voice.LevelGain;
            if (e.FromDb.HasValue)
            {
                voice.LevelGain = from;
                voice.Gain.Value = Math.Min(1f, from * voice.TrimGain);
            }

            var to = e.Relative
                ? (e.Db <= -60f ? 0f : Math.Min(1f, from * (float)Math.Pow(10, e.Db / 20.0)))
                : Gain(e.Db);

            _fades[e.Target] = new Fade
            {
                Id = e.Id,
                From = from,
                To = to,
                Duration = Math.Max(0, e.Duration),
                Curve = e.Curve,
                Spec = e.Spec,
                Stop = e.StopAtEnd
            };
        }

        private void SetPaused(string id, bool paused)
        {
            if (_voices.TryGetValue(id, out var voice))
            {
                voice.Paused = paused;
                try
                {
                    if (paused)
                    {
                        voice.Output.Pause();
                    }
                    else
                    {
                        voice.Output.Play();
                    }
                }
                catch (Exception exception)
                {
                    Report(
                        id,
                        "AUDIO_OUTPUT_FAILED",
                        (paused ? "Couldn't pause audio: " : "Couldn't resume audio: ") + exception.Message);
                }
            }

            // Target pauses freeze the voice (and its fades) in Tick. Only the owning Fade cue
            // toggles OwnerPaused, so pausing one does not overwrite the other's state.
            foreach (var fade in _fades.Values)
            {
                if (fade.Id == id)
                {
                    fade.OwnerPaused = paused;
                }
            }
        }

        private void Devamp(string id)
        {
            if (_voices.TryGetValue(id, out var voice))
            {
                voice.Range.DisableLooping();
            }
        }

        private void StopVoice(string id)
        {
            RemoveVoice(id);
            if (_loaded.Remove(id, out var loaded))
            {
                loaded.Dispose();
            }
            // Fades are keyed by target, but Stop names the cue being stopped; a Fade cue stop
            // must cancel fades it owns even though their keys are other target cue ids.
            foreach (var key in new List<string>(_fades.Keys))
            {
                if (key == id || (_fades.TryGetValue(key, out var fade) && fade.Id == id))
                {
                    _fades.Remove(key);
                }
            }
            PublishMetersIfIdle();
        }

        private void Panic(double duration)
        {
            _fades.Clear();

            var seconds = Math.Max(0, duration);
            foreach (var id in new List<string>(_voices.Keys))
            {
                if (!_voices.TryGetValue(id, out var voice))
                {
                    continue;
                }
                if (seconds <= 0)
                {
                    FinishVoice(id);
                    continue;
                }

                // Panic is an equal-power fade to silence that stops the voice when complete.
                _fades[id] = new Fade
                {
                    Id = "panic:" + id,
                    From = voice.Gain.Value,
                    To = 0f,
                    Duration = seconds,
                    Curve = CurveDto.EqualPower,
                    Stop = true
                };
            }
        }

        private void StopAllInternal()
        {
            foreach (var voice in _voices.Values)
            {
                voice.StopRequested = true;
                voice.Dispose();
            }
            _voices.Clear();

            foreach (var loaded in _loaded.Values)
            {
                loaded.Dispose();
            }
            _loaded.Clear();
            _fades.Clear();

            if (_metersPublished)
            {
                _metersPublished = false;
                RaiseMeters(Array.Empty<float>());
            }
        }

        private void Tick()
        {
            if (_disposed)
            {
                return;
            }

            var now = Stopwatch.GetTimestamp();
            var delta = (now - _lastTickTimestamp) / (double)Stopwatch.Frequency;
            _lastTickTimestamp = now;
            if (delta <= 0)
            {
                delta = TickMilliseconds / 1000.0;
            }

            foreach (var id in new List<string>(_voices.Keys))
            {
                if (!_voices.TryGetValue(id, out var voice) || voice.Paused)
                {
                    continue;
                }

                var hasFade = _fades.TryGetValue(id, out var fade) && !fade.OwnerPaused;
                if (hasFade && fade is not null)
                {
                    fade.Elapsed += delta;
                    if (fade.Elapsed >= fade.Duration || fade.Duration <= 0)
                    {
                        voice.LevelGain = fade.To;
                        _fades.Remove(id);
                        if (fade.Stop)
                        {
                            voice.Gain.Value = Math.Min(1f, voice.LevelGain * voice.TrimGain);
                            FinishVoice(id);
                            continue;
                        }
                    }
                    else
                    {
                        voice.LevelGain = fade.Value();
                    }
                }

                if (hasFade || voice.Envelope is not null)
                {
                    var envGain = 1f;
                    if (voice.Envelope is { } env)
                    {
                        var origin = env.Locked ? voice.Start : 0.0;
                        var endBound = env.Locked ? voice.End : voice.FileDuration;
                        var span = Math.Max(0.001, endBound - origin);
                        var t = Math.Clamp((voice.Reader.CurrentTime.TotalSeconds - origin) / span, 0.0, 1.0);
                        envGain = (float)FadeCurveMath.EvaluateIntegratedFade(env.Points, env.Curve, t);
                    }

                    voice.Gain.Value = Math.Min(1f, voice.LevelGain * voice.TrimGain * envGain);
                }
            }

            var meterAge = (now - _lastMeterTimestamp) * 1000.0 / Stopwatch.Frequency;
            if (meterAge >= MeterIntervalMilliseconds)
            {
                _lastMeterTimestamp = now;
                PublishMeters();
            }
        }

        private void PublishMeters()
        {
            float[]? levels = null;
            foreach (var voice in _voices.Values)
            {
                var peaks = voice.Meter.TakePeaks();
                if (peaks.Length == 0)
                {
                    continue;
                }
                if (levels == null || levels.Length < peaks.Length)
                {
                    var expanded = new float[peaks.Length];
                    if (levels != null)
                    {
                        Array.Copy(levels, expanded, levels.Length);
                    }
                    levels = expanded;
                }
                for (var channel = 0; channel < peaks.Length; channel++)
                {
                    levels[channel] = Math.Max(levels[channel], peaks[channel]);
                }
            }

            if (levels == null || levels.Length == 0)
            {
                if (_metersPublished)
                {
                    _metersPublished = false;
                    RaiseMeters(Array.Empty<float>());
                }
                return;
            }

            _metersPublished = true;
            RaiseMeters(levels);
        }

        private void PublishMetersIfIdle()
        {
            if (_voices.Count == 0 && _metersPublished)
            {
                _metersPublished = false;
                RaiseMeters(Array.Empty<float>());
            }
        }

        private void OnPlaybackStopped(Voice voice, StoppedEventArgs args)
        {
            var exception = args.Exception;
            // WaveOut raises this on its playback thread; hand state changes to our worker.
            _worker.Post(() =>
            {
                if (voice.StopRequested)
                {
                    return;
                }
                if (!_voices.TryGetValue(voice.Id, out var current) || !ReferenceEquals(current, voice))
                {
                    return;
                }
                FinishVoice(voice.Id);
                if (exception != null)
                {
                    Report(
                        voice.Id,
                        "AUDIO_OUTPUT_FAILED",
                        "Couldn't play audio: " + exception.Message);
                }
            });
        }

        private void FinishVoice(string id)
        {
            if (!_voices.Remove(id, out var voice))
            {
                return;
            }
            _fades.Remove(id);
            voice.StopRequested = true;
            voice.Dispose();
            try
            {
                Finished?.Invoke(voice.Id, voice.Token);
            }
            catch
            {
                // The sink's Core call is best-effort; never break the output thread.
            }
            PublishMetersIfIdle();
        }

        private void RemoveVoice(string id)
        {
            if (_voices.Remove(id, out var voice))
            {
                voice.StopRequested = true;
                voice.Dispose();
            }
            // A restarted cue must not inherit the previous voice's fade.
            _fades.Remove(id);
        }

        private void Fail(OutputEvent.Audio e, string code, string message, bool finish = true)
        {
            Report(e.Id, code, message);
            if (!finish)
            {
                return;
            }
            try
            {
                Finished?.Invoke(e.Id, e.Token);
            }
            catch
            {
                // See FinishVoice.
            }
        }

        private void Report(string id, string code, string message)
        {
            try
            {
                Error?.Invoke(id, code, message);
            }
            catch
            {
                // Error reporting must never take down an output thread.
            }
        }

        private void RaiseMeters(float[] levels)
        {
            try
            {
                Meters?.Invoke(levels);
            }
            catch
            {
                // See Report.
            }
        }

        /// <summary>0 dB = 1.0, -60 dB and below = silence, +dB is clamped to full scale.</summary>
        private static float Gain(float db) =>
            float.IsNaN(db) ? 0f : db <= -60f ? 0f : Math.Min(1f, (float)Math.Pow(10, db / 20.0));

        private sealed record IntegratedFadeEnvelope(
            CurveDto Curve,
            bool Locked,
            FadeCurvePointDto[] Points);

        private sealed class Voice : IDisposable
        {
            internal Voice(
                string id,
                ulong token,
                WaveOutEvent output,
                AudioFileReader reader,
                LoopingRangeSampleProvider range,
                GainSampleProvider gain,
                MeterSampleProvider meter,
                double start,
                double end,
                double fileDuration,
                float levelGain,
                float trimGain,
                IntegratedFadeEnvelope? envelope)
            {
                Id = id;
                Token = token;
                Output = output;
                Reader = reader;
                Range = range;
                Gain = gain;
                Meter = meter;
                Start = start;
                End = end;
                FileDuration = fileDuration;
                LevelGain = levelGain;
                TrimGain = trimGain;
                Envelope = envelope;
            }

            internal string Id { get; }
            internal ulong Token { get; }
            internal WaveOutEvent Output { get; }
            internal AudioFileReader Reader { get; }
            internal LoopingRangeSampleProvider Range { get; }
            internal GainSampleProvider Gain { get; }
            internal MeterSampleProvider Meter { get; }
            internal double Start { get; }
            internal double End { get; }
            internal double FileDuration { get; }
            internal float LevelGain { get; set; }
            internal float TrimGain { get; }
            internal IntegratedFadeEnvelope? Envelope { get; }
            internal bool Paused { get; set; }
            internal bool StopRequested { get; set; }

            public void Dispose()
            {
                try
                {
                    Output.Dispose();
                }
                catch
                {
                    // A device that was unplugged can throw while closing; the reader below
                    // still needs disposing.
                }
                Reader.Dispose();
            }
        }

        private sealed class Fade
        {
            internal string Id { get; init; } = string.Empty;
            internal float From { get; init; }
            internal float To { get; init; }
            internal double Duration { get; init; }
            internal CurveDto Curve { get; init; }
            internal FadeCurveSpecDto? Spec { get; init; }
            internal bool Stop { get; init; }
            internal bool OwnerPaused { get; set; }
            internal double Elapsed { get; set; }

            internal float Value()
            {
                var t = Duration > 0 ? Math.Min(1, Elapsed / Duration) : 1;
                if (Spec is not null)
                {
                    return FadeCurveMath.InterpolateGain(From, To, Spec, t);
                }

                double position;
                switch (Curve)
                {
                    case CurveDto.EqualPower:
                        position = From > To ? 1 - Math.Cos(t * Math.PI / 2) : Math.Sin(t * Math.PI / 2);
                        break;
                    case CurveDto.Logarithmic:
                        position = (Math.Exp(4 * t) - 1) / (Math.Exp(4) - 1);
                        break;
                    case CurveDto.SCurve:
                        position = 0.5 - 0.5 * Math.Cos(t * Math.PI);
                        break;
                    default:
                        position = t;
                        break;
                }
                return From + (To - From) * (float)position;
            }
        }

        private sealed class LoadedFile : IDisposable
        {
            internal LoadedFile(string path, AudioFileReader reader)
            {
                Path = path;
                Reader = reader;
            }

            internal string Path { get; }
            internal AudioFileReader Reader { get; }

            public void Dispose() => Reader.Dispose();
        }
    }

    /// <summary>
    /// Plays one slice <c>[start, end)</c> of a file, looping or repeating the slice while
    /// open. Returns 0 only when the final pass is exhausted so WaveOut stops naturally.
    /// </summary>
    internal sealed class LoopingRangeSampleProvider : ISampleProvider
    {
        private readonly AudioFileReader _source;
        private readonly double _startSeconds;
        private readonly long _passFrames;
        private readonly int _channels;
        private readonly WaveFormat _format;
        private volatile bool _looping;
        private int _repeats;
        private long _framesLeft;
        private long _framesIntoPass;

        internal LoopingRangeSampleProvider(
            AudioFileReader source,
            double start,
            double? end,
            bool looping,
            int repeats)
        {
            _source = source;
            _format = source.WaveFormat;
            _channels = Math.Max(1, _format.Channels);

            var duration = source.TotalTime.TotalSeconds;
            var endSeconds = Math.Min(end ?? duration, duration);
            if (double.IsNaN(start) || double.IsNaN(endSeconds) || start < 0 || endSeconds <= start)
            {
                throw new ArgumentException("Check start, end and playback rate.");
            }

            _startSeconds = start;
            _passFrames = (long)Math.Round((endSeconds - start) * _format.SampleRate);
            if (_passFrames <= 0)
            {
                throw new ArgumentException("Check start, end and playback rate.");
            }

            _looping = looping;
            _repeats = Math.Max(0, repeats);
            _framesLeft = _passFrames;
            _source.CurrentTime = TimeSpan.FromSeconds(start);
        }

        public WaveFormat WaveFormat => _format;

        /// <summary>Devamp: finish the current pass, then stop instead of looping.</summary>
        internal void DisableLooping()
        {
            _looping = false;
            System.Threading.Interlocked.Exchange(ref _repeats, 0);
        }

        public int Read(float[] buffer, int offset, int count)
        {
            var total = 0;
            while (count > 0)
            {
                if (_framesLeft <= 0)
                {
                    if (_looping)
                    {
                        Rewind();
                    }
                    else if (System.Threading.Volatile.Read(ref _repeats) > 0)
                    {
                        System.Threading.Interlocked.Decrement(ref _repeats);
                        Rewind();
                    }
                    else
                    {
                        break;
                    }
                }

                var framesWanted = (int)Math.Min(count / _channels, _framesLeft);
                if (framesWanted <= 0)
                {
                    break;
                }

                var read = _source.Read(buffer, offset, framesWanted * _channels);
                if (read <= 0)
                {
                    // A decoder can hit EOF slightly before the computed pass end (rounded
                    // TotalTime). Treat that as a pass boundary, but never loop forever on a
                    // pass that produces no audio at all.
                    if (_framesIntoPass > 0)
                    {
                        if (_looping)
                        {
                            Rewind();
                            continue;
                        }
                        if (System.Threading.Volatile.Read(ref _repeats) > 0)
                        {
                            System.Threading.Interlocked.Decrement(ref _repeats);
                            Rewind();
                            continue;
                        }
                    }
                    break;
                }

                var framesRead = read / _channels;
                total += read;
                offset += read;
                count -= read;
                _framesLeft -= framesRead;
                _framesIntoPass += framesRead;
            }
            return total;
        }

        private void Rewind()
        {
            _source.CurrentTime = TimeSpan.FromSeconds(_startSeconds);
            _framesLeft = _passFrames;
            _framesIntoPass = 0;
        }
    }

    /// <summary>
    /// Advertises a fixed WaveFormat while forwarding samples, so a resampled stream plays at
    /// the original device rate (speed + pitch change).
    /// </summary>
    internal sealed class FixedRateSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly WaveFormat _format;

        internal FixedRateSampleProvider(ISampleProvider source, int sampleRate)
        {
            _source = source;
            _format = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, source.WaveFormat.Channels);
        }

        public WaveFormat WaveFormat => _format;

        public int Read(float[] buffer, int offset, int count) => _source.Read(buffer, offset, count);
    }

    /// <summary>Folds &gt;2 channel sources down to stereo for the pitch/pan stages.</summary>
    internal sealed class StereoDownmixSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly WaveFormat _format;
        private readonly int _channels;
        private float[] _input = Array.Empty<float>();

        internal StereoDownmixSampleProvider(ISampleProvider source)
        {
            _source = source;
            _channels = source.WaveFormat.Channels;
            _format = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);
        }

        public WaveFormat WaveFormat => _format;

        public int Read(float[] buffer, int offset, int count)
        {
            var frames = count / 2;
            if (frames <= 0)
            {
                return 0;
            }

            var needed = frames * _channels;
            if (_input.Length < needed)
            {
                _input = new float[needed];
            }

            var read = _source.Read(_input, 0, needed);
            var framesRead = read / _channels;
            for (var frame = 0; frame < framesRead; frame++)
            {
                var sourceIndex = frame * _channels;
                var left = _input[sourceIndex];
                var right = _channels > 1 ? _input[sourceIndex + 1] : left;
                for (var channel = 2; channel < _channels; channel++)
                {
                    var extra = _input[sourceIndex + channel] * 0.5f;
                    left += extra;
                    right += extra;
                }
                buffer[offset + frame * 2] = left;
                buffer[offset + frame * 2 + 1] = right;
            }
            return framesRead * 2;
        }
    }

    /// <summary>Mono-to-stereo constant-power pan, or stereo balance, at a fixed pan value.</summary>
    internal sealed class StereoPanSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly WaveFormat _format;
        private readonly bool _mono;
        private readonly float _leftGain;
        private readonly float _rightGain;
        private float[] _monoBuffer = Array.Empty<float>();

        internal StereoPanSampleProvider(ISampleProvider source, float pan)
        {
            _source = source;
            _mono = source.WaveFormat.Channels == 1;
            _format = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);

            pan = Math.Clamp(float.IsNaN(pan) ? 0f : pan, -1f, 1f);
            if (_mono)
            {
                var angle = (pan + 1f) * 0.5f * (float)(Math.PI / 2);
                _leftGain = (float)Math.Cos(angle);
                _rightGain = (float)Math.Sin(angle);
            }
            else
            {
                _leftGain = pan <= 0 ? 1f : 1f - pan;
                _rightGain = pan >= 0 ? 1f : 1f + pan;
            }
        }

        public WaveFormat WaveFormat => _format;

        public int Read(float[] buffer, int offset, int count)
        {
            var frames = count / 2;
            if (frames <= 0)
            {
                return 0;
            }

            if (_mono)
            {
                if (_monoBuffer.Length < frames)
                {
                    _monoBuffer = new float[frames];
                }
                var read = _source.Read(_monoBuffer, 0, frames);
                for (var frame = 0; frame < read; frame++)
                {
                    var sample = _monoBuffer[frame];
                    buffer[offset + frame * 2] = sample * _leftGain;
                    buffer[offset + frame * 2 + 1] = sample * _rightGain;
                }
                return read * 2;
            }

            var readStereo = _source.Read(buffer, offset, frames * 2);
            for (var index = 0; index < readStereo; index += 2)
            {
                buffer[offset + index] *= _leftGain;
                buffer[offset + index + 1] *= _rightGain;
            }
            return readStereo;
        }
    }

    /// <summary>Linear gain stage; fades write <see cref="Value"/> from the worker thread.</summary>
    internal sealed class GainSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private volatile float _gain;

        internal GainSampleProvider(ISampleProvider source, float gain)
        {
            _source = source;
            _gain = gain;
        }

        public WaveFormat WaveFormat => _source.WaveFormat;

        internal float Value
        {
            get => _gain;
            set => _gain = value;
        }

        public int Read(float[] buffer, int offset, int count)
        {
            var read = _source.Read(buffer, offset, count);
            var gain = _gain;
            if (gain == 1f)
            {
                return read;
            }
            for (var index = 0; index < read; index++)
            {
                buffer[offset + index] *= gain;
            }
            return read;
        }
    }

    /// <summary>
    /// Peak tap at the very end of the chain (post fade and pan), i.e. the real signal that is
    /// handed to the device. No synthetic meter values.
    /// </summary>
    internal sealed class MeterSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly object _gate = new();
        private float[] _peaks;
        private float[] _published;

        internal MeterSampleProvider(ISampleProvider source)
        {
            _source = source;
            _peaks = new float[Math.Max(1, source.WaveFormat.Channels)];
            _published = new float[_peaks.Length];
        }

        public WaveFormat WaveFormat => _source.WaveFormat;

        public int Read(float[] buffer, int offset, int count)
        {
            var read = _source.Read(buffer, offset, count);
            if (read <= 0)
            {
                return read;
            }

            var channels = WaveFormat.Channels;
            lock (_gate)
            {
                if (_peaks.Length != channels)
                {
                    _peaks = new float[channels];
                    _published = new float[channels];
                }
                for (var index = 0; index < read; index++)
                {
                    var channel = index % channels;
                    var level = Math.Abs(buffer[offset + index]);
                    if (level > _peaks[channel])
                    {
                        _peaks[channel] = level;
                    }
                }
            }
            return read;
        }

        /// <summary>Returns peaks since the previous call and resets the accumulator.</summary>
        internal float[] TakePeaks()
        {
            lock (_gate)
            {
                var channels = _peaks.Length;
                for (var channel = 0; channel < channels; channel++)
                {
                    _published[channel] = Math.Min(1f, _peaks[channel]);
                    _peaks[channel] = 0;
                }
                return (float[])_published.Clone();
            }
        }
    }
}
