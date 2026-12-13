#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using NAudio.Wave;
using Windows.Foundation;

namespace FineQ.Windows.Controls;

/// <summary>
/// Compact waveform preview for a local audio file with draggable start and end trim
/// handles. Decoding runs off the UI thread through NAudio; the header shows duration,
/// format, sample rate and channel count. <see cref="StartSeconds"/> and
/// <see cref="EndSeconds"/> are dependency properties so the cue editor can bind them
/// straight to the edit adapter.
///
/// The WPF reference drew with <c>StreamGeometry</c> and <c>OnRender</c>; WinUI has no
/// render pass, so the control composes a <see cref="Canvas"/> with a <c>Path</c> that is
/// rebuilt whenever the peaks, the trim or the surface size changes, and it tracks the
/// pointer through <c>PointerPressed</c>/<c>PointerMoved</c>/<c>PointerReleased</c> with
/// pointer capture on the grabbed handle.
/// </summary>
public sealed partial class WaveformControl : UserControl
{
    private const int BucketCount = 512;
    private const int ReadWindowFrames = 4096;

    private float[]? _peaks;
    private double _duration;
    private int _sampleRate;
    private int _channels;
    private string _formatName = "";
    private string? _loadError;
    private int _generation;
    private bool _draggingStart;
    private bool _draggingEnd;

    public WaveformControl()
    {
        InitializeComponent();
        Loaded += (_, _) => Redraw();
        Surface.SizeChanged += (_, _) => Redraw();
    }

    #region Dependency properties

    public static readonly DependencyProperty FilePathProperty = DependencyProperty.Register(
        nameof(FilePath),
        typeof(string),
        typeof(WaveformControl),
        new PropertyMetadata(null, OnSourceChanged));

    public static readonly DependencyProperty StartSecondsProperty = DependencyProperty.Register(
        nameof(StartSeconds),
        typeof(double),
        typeof(WaveformControl),
        new PropertyMetadata(0.0, OnTrimChanged));

    public static readonly DependencyProperty EndSecondsProperty = DependencyProperty.Register(
        nameof(EndSeconds),
        typeof(double),
        typeof(WaveformControl),
        new PropertyMetadata(0.0, OnTrimChanged));

    public static readonly DependencyProperty IsReadOnlyProperty = DependencyProperty.Register(
        nameof(IsReadOnly),
        typeof(bool),
        typeof(WaveformControl),
        new PropertyMetadata(false, OnReadOnlyChanged));

    public string? FilePath
    {
        get => (string?)GetValue(FilePathProperty);
        set => SetValue(FilePathProperty, value);
    }

    /// <summary>Trim start in seconds. Zero means the beginning of the file.</summary>
    public double StartSeconds
    {
        get => (double)GetValue(StartSecondsProperty);
        set => SetValue(StartSecondsProperty, value);
    }

    /// <summary>Trim end in seconds. Zero means "to the end of the file".</summary>
    public double EndSeconds
    {
        get => (double)GetValue(EndSecondsProperty);
        set => SetValue(EndSecondsProperty, value);
    }

    public bool IsReadOnly
    {
        get => (bool)GetValue(IsReadOnlyProperty);
        set => SetValue(IsReadOnlyProperty, value);
    }

    private static void OnSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((WaveformControl)d).BeginLoad();

    private static void OnTrimChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((WaveformControl)d).Redraw();

    private static void OnReadOnlyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((WaveformControl)d).UpdateHandleAffordance();

    #endregion

    #region Loading

    private async void BeginLoad()
    {
        var generation = ++_generation;
        _peaks = null;
        _loadError = null;
        _duration = 0;
        _formatName = "";
        Redraw();

        var raw = FilePath;
        if (string.IsNullOrWhiteSpace(raw))
        {
            _loadError = "No audio file";
            Redraw();
            return;
        }

        string path;
        try
        {
            path = ExpandPath(raw);
        }
        catch
        {
            _loadError = "The audio file path is not valid.";
            Redraw();
            return;
        }

        if (!File.Exists(path))
        {
            _loadError = "The audio file can't be found.";
            Redraw();
            return;
        }

        try
        {
            var data = await Task.Run(() => Decode(path));
            if (generation != _generation)
            {
                return;
            }

            _peaks = data.Peaks;
            _duration = data.Duration;
            _sampleRate = data.SampleRate;
            _channels = data.Channels;
            _formatName = data.Format;
            _loadError = null;
        }
        catch (Exception)
        {
            if (generation != _generation)
            {
                return;
            }

            _peaks = null;
            _loadError = "The audio file can't be read as a waveform.";
        }

        Redraw();
    }

    private static WavePeaks Decode(string path)
    {
        using var reader = new AudioFileReader(path);
        var format = reader.WaveFormat;
        var duration = reader.TotalTime.TotalSeconds;
        var channels = Math.Max(1, format.Channels);
        var sampleRate = Math.Max(0, format.SampleRate);
        if (!(duration > 0.001) || sampleRate == 0)
        {
            throw new InvalidDataException("The audio file is empty.");
        }

        var peaks = new float[BucketCount];
        var buffer = new float[ReadWindowFrames * channels];

        for (var bucket = 0; bucket < BucketCount; bucket++)
        {
            var seconds = duration * bucket / BucketCount;
            try
            {
                reader.CurrentTime = TimeSpan.FromSeconds(seconds);
            }
            catch
            {
                // Some readers cannot seek. Fall back to the start of the file; the
                // resulting envelope is still useful for a rough preview.
                reader.CurrentTime = TimeSpan.Zero;
            }

            var read = reader.Read(buffer, 0, buffer.Length);
            if (read <= 0)
            {
                break;
            }

            var peak = 0f;
            for (var i = 0; i < read; i++)
            {
                peak = Math.Max(peak, Math.Abs(buffer[i]));
            }

            peaks[bucket] = peak;
        }

        var maximum = peaks.Max();
        if (maximum > 0)
        {
            for (var i = 0; i < peaks.Length; i++)
            {
                peaks[i] = MathF.Sqrt(Math.Min(1f, peaks[i] / maximum));
            }
        }

        var extension = Path.GetExtension(path).TrimStart('.');
        var formatName = string.IsNullOrEmpty(extension) ? "Audio" : extension.ToUpperInvariant();
        return new WavePeaks(peaks, duration, sampleRate, channels, formatName);
    }

    private static string ExpandPath(string path)
    {
        var trimmed = path.Trim();
        if (trimmed.StartsWith('~'))
        {
            trimmed = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                trimmed.TrimStart('~').TrimStart('/', '\\'));
        }

        return Path.GetFullPath(Environment.ExpandEnvironmentVariables(trimmed));
    }

    #endregion

    #region Drawing

    private void Redraw()
    {
        if (WavePath is null || Surface is null)
        {
            return;
        }

        // Waveform state is filled from a background decode, so make sure the redraw
        // itself always runs on the thread that owns the XAML tree.
        if (DispatcherQueue is not null && !DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(Redraw);
            return;
        }

        var width = Surface.ActualWidth;
        var height = Surface.ActualHeight;
        if (width < 2 || height < 2)
        {
            return;
        }

        StartHandle.Height = height;
        EndHandle.Height = height;
        UpdateHandleAffordance();

        if (_peaks is null || _duration <= 0)
        {
            WavePath.Data = null;
            ShadeLeft.Width = 0;
            ShadeRight.Width = 0;
            StartHandle.Visibility = Visibility.Collapsed;
            EndHandle.Visibility = Visibility.Collapsed;
            StatusText.Visibility = Visibility.Visible;
            StatusText.Text = _loadError
                ?? (string.IsNullOrWhiteSpace(FilePath)
                    ? "Choose an audio file to see its waveform."
                    : "Reading waveform\u2026");
            TitleText.Text = string.IsNullOrWhiteSpace(FilePath)
                ? "No audio file"
                : Path.GetFileName(FilePath) ?? "";
            SelectionText.Text = "";
            MetaText.Text = "";
            return;
        }

        StatusText.Visibility = Visibility.Collapsed;
        StartHandle.Visibility = Visibility.Visible;
        EndHandle.Visibility = Visibility.Visible;

        var geometry = new PathGeometry();
        var middle = height / 2;
        var maxAmplitude = Math.Max(1, middle - 1.5);
        var slot = width / _peaks.Length;
        for (var i = 0; i < _peaks.Length; i++)
        {
            var x = (i + 0.5) * slot;
            var half = Math.Max(0.6, _peaks[i] * maxAmplitude);
            var figure = new PathFigure
            {
                StartPoint = new Point(x, middle - half),
                IsFilled = false,
                IsClosed = false,
            };
            figure.Segments.Add(new LineSegment { Point = new Point(x, middle + half) });
            geometry.Figures.Add(figure);
        }

        WavePath.Data = geometry;
        WavePath.StrokeThickness = Math.Max(1, width / _peaks.Length * 0.7);

        var start = DisplayStart();
        var end = DisplayEnd();
        var startX = FractionToX(start, width);
        var endX = FractionToX(end, width);

        ShadeLeft.Width = Math.Max(0, startX);
        ShadeLeft.Height = height;
        Canvas.SetLeft(ShadeLeft, 0);
        Canvas.SetTop(ShadeLeft, 0);

        ShadeRight.Width = Math.Max(0, width - endX);
        ShadeRight.Height = height;
        Canvas.SetLeft(ShadeRight, endX);
        Canvas.SetTop(ShadeRight, 0);

        Canvas.SetLeft(StartHandle, Math.Clamp(startX - StartHandle.Width / 2, 0, Math.Max(0, width - StartHandle.Width)));
        Canvas.SetTop(StartHandle, 0);
        Canvas.SetLeft(EndHandle, Math.Clamp(endX - EndHandle.Width / 2, 0, Math.Max(0, width - EndHandle.Width)));
        Canvas.SetTop(EndHandle, 0);

        TitleText.Text = Path.GetFileName(FilePath) ?? "";
        SelectionText.Text = $"{FormatTime(start)} \u2013 {FormatTime(end)}";
        MetaText.Text = Describe();
    }

    private void UpdateHandleAffordance()
    {
        var interactive = !IsReadOnly;
        StartHandle.SetInteractive(interactive);
        EndHandle.SetInteractive(interactive);
        var opacity = IsReadOnly ? 0.55 : 1.0;
        StartHandle.Opacity = opacity;
        EndHandle.Opacity = opacity;
    }

    private string Describe()
    {
        var rate = (_sampleRate / 1000.0).ToString("0.#");
        var channelLabel = _channels switch
        {
            1 => "Mono",
            2 => "Stereo",
            _ => $"{_channels} ch",
        };
        return $"{_formatName} \u00B7 {rate} kHz \u00B7 {channelLabel} \u00B7 {FormatTime(_duration)}";
    }

    private double DisplayStart()
    {
        if (_duration <= 0)
        {
            return 0;
        }

        return Math.Clamp(StartSeconds, 0, _duration);
    }

    private double DisplayEnd()
    {
        if (_duration <= 0)
        {
            return 0;
        }

        var start = DisplayStart();
        if (EndSeconds <= 0 || EndSeconds <= start)
        {
            return _duration;
        }

        return Math.Clamp(EndSeconds, start, _duration);
    }

    private double FractionToX(double seconds, double width)
    {
        if (_duration <= 0)
        {
            return 0;
        }

        return Math.Clamp(seconds / _duration, 0, 1) * width;
    }

    private static string FormatTime(double seconds)
    {
        if (!double.IsFinite(seconds))
        {
            return "-";
        }

        var milliseconds = (long)Math.Round(Math.Max(0, seconds) * 1000);
        var minutes = milliseconds / 60_000;
        var remainder = (milliseconds % 60_000) / 1000.0;
        return $"{minutes}:{remainder:00.000}";
    }

    #endregion

    #region Trim dragging

    private void Handle_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (IsReadOnly || _peaks is null || _duration <= 0)
        {
            return;
        }

        _draggingStart = ReferenceEquals(sender, StartHandle);
        _draggingEnd = !_draggingStart;
        if (sender is UIElement element)
        {
            element.CapturePointer(e.Pointer);
        }

        e.Handled = true;
    }

    private void Root_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if ((!_draggingStart && !_draggingEnd) || IsReadOnly || _duration <= 0)
        {
            return;
        }

        var width = Surface.ActualWidth;
        if (width <= 0)
        {
            return;
        }

        var x = Math.Clamp(e.GetCurrentPoint(Surface).Position.X, 0, width);
        var seconds = x / width * _duration;

        if (_draggingStart)
        {
            var upper = Math.Max(0, DisplayEnd() - 0.001);
            StartSeconds = Math.Min(seconds, upper);
        }
        else
        {
            var lower = Math.Min(_duration, DisplayStart() + 0.001);
            EndSeconds = Math.Max(seconds, lower);
        }
    }

    private void Root_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_draggingStart && !_draggingEnd)
        {
            return;
        }

        EndDrag(e.Pointer);
        e.Handled = true;
    }

    private void Root_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        // Capture can be stolen (window deactivation, another element grabbing the pointer).
        // Stop the drag so a later pointer move cannot keep trimming the cue.
        _draggingStart = false;
        _draggingEnd = false;
    }

    private void EndDrag(Microsoft.UI.Xaml.Input.Pointer pointer)
    {
        _draggingStart = false;
        _draggingEnd = false;
        StartHandle.ReleasePointerCapture(pointer);
        EndHandle.ReleasePointerCapture(pointer);
    }

    #endregion

    private sealed record WavePeaks(
        float[] Peaks,
        double Duration,
        int SampleRate,
        int Channels,
        string Format);
}

/// <summary>
/// Trim handle for <see cref="WaveformControl"/>. The type exists so the resize cursor can
/// be applied through the protected <c>UIElement.ProtectedCursor</c> API, which WinUI only
/// exposes to derived element classes.
/// </summary>
public sealed class WaveformTrimHandle : Grid
{
    private static readonly InputCursor ResizeCursor =
        InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);

    private static readonly InputCursor ArrowCursor =
        InputSystemCursor.Create(InputSystemCursorShape.Arrow);

    public WaveformTrimHandle()
    {
        ProtectedCursor = ResizeCursor;
    }

    /// <summary>Shows the horizontal resize cursor while trimming is allowed.</summary>
    public void SetInteractive(bool interactive)
    {
        ProtectedCursor = interactive ? ResizeCursor : ArrowCursor;
    }
}
