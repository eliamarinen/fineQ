#nullable enable

using System;
using System.ComponentModel;
using FineQ.Windows.ViewModels;
using FineQ.Windows.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace FineQ.Windows.Controls;

/// <summary>
/// One Duration cell: a progress fill anchored to the leading edge plus the duration text.
///
/// The fill spans the full row height and is proportional to the running cue's progress
/// (0.0..1.0). The text lives here rather than in a sibling TextBlock so the slice covered by
/// the fill can switch to <see cref="CoveredTextBrush"/>: white on the row background and a
/// dark operator colour over the green fill. Paused cues use <see cref="PausedFill"/>, which is
/// dimmed, so the text stays in the normal foreground.
/// </summary>
/// <remarks>
/// <see cref="CueId"/>, <see cref="Progress"/> and <see cref="IsPaused"/> are plain CLR
/// properties with x:Bind-friendly setters; the list updates them from its duration timer. The
/// row's duration text follows the inherited DataContext, so the bar does not need a binding of
/// its own for that column.
/// </remarks>
public sealed partial class CueDurationBar : UserControl
{
    /// <summary>Left inset of the text inside the cell; the XAML margin must match.</summary>
    private const double TextLeftPadding = 8;

    private static readonly Brush DefaultFill = CreateBrush(0x2F, 0x9E, 0x6B);
    private static readonly Brush DefaultPausedFill = CreateBrush(0x41, 0x59, 0x4C);
    private static readonly Brush DefaultTextBrush = CreateBrush(0xF5, 0xF5, 0xF7);
    private static readonly Brush DefaultCoveredTextBrush = CreateBrush(0x07, 0x17, 0x0F);

    private CueRowViewModel? _row;
    private string _text = string.Empty;
    private double _progress;
    private bool _isPaused;
    private Brush _fill = DefaultFill;
    private Brush _pausedFill = DefaultPausedFill;
    private Brush _textBrush = DefaultTextBrush;
    private Brush _coveredTextBrush = DefaultCoveredTextBrush;

    public CueDurationBar()
    {
        InitializeComponent();

        CoveredTextBlock.Clip = new RectangleGeometry();
        DurationTextBlock.Foreground = _textBrush;
        CoveredTextBlock.Foreground = _coveredTextBrush;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += OnDataContextChanged;
    }

    /// <summary>The cue whose running progress this bar shows.</summary>
    public string CueId { get; set; } = string.Empty;

    /// <summary>The formatted duration text, including its unit.</summary>
    public string Text
    {
        get => _text;
        set
        {
            var next = value ?? string.Empty;
            if (string.Equals(_text, next, StringComparison.Ordinal))
            {
                return;
            }

            _text = next;
            ApplyText();
        }
    }

    /// <summary>0.0..1.0 running progress; values outside the range are clamped.</summary>
    public double Progress
    {
        get => _progress;
        set
        {
            var next = Normalize(value);
            if (Math.Abs(next - _progress) < 0.0001)
            {
                return;
            }

            _progress = next;
            UpdateFill();
        }
    }

    /// <summary>True while the running cue is held paused; uses the dimmed fill.</summary>
    public bool IsPaused
    {
        get => _isPaused;
        set
        {
            if (_isPaused == value)
            {
                return;
            }

            _isPaused = value;
            UpdateFill();
        }
    }

    /// <summary>Colour of the running progress fill.</summary>
    public Brush Fill
    {
        get => _fill;
        set
        {
            _fill = value ?? DefaultFill;
            UpdateFill();
        }
    }

    /// <summary>Dimmed colour used while the cue is paused.</summary>
    public Brush PausedFill
    {
        get => _pausedFill;
        set
        {
            _pausedFill = value ?? DefaultPausedFill;
            UpdateFill();
        }
    }

    /// <summary>Colour of the duration text outside the filled slice.</summary>
    public Brush TextBrush
    {
        get => _textBrush;
        set
        {
            _textBrush = value ?? DefaultTextBrush;
            DurationTextBlock.Foreground = _textBrush;
        }
    }

    /// <summary>Colour of the duration text where the fill covers it.</summary>
    public Brush CoveredTextBrush
    {
        get => _coveredTextBrush;
        set
        {
            _coveredTextBrush = value ?? DefaultCoveredTextBrush;
            CoveredTextBlock.Foreground = _coveredTextBrush;
        }
    }

    /// <summary>Applies one live tick; duplicates are ignored so idle rows do not repaint.</summary>
    public void SetProgress(double progress, bool paused)
    {
        var normalized = Normalize(progress);
        if (Math.Abs(normalized - _progress) < 0.0001 && paused == _isPaused)
        {
            return;
        }

        _progress = normalized;
        _isPaused = paused;
        UpdateFill();
    }

    private static double Normalize(double progress)
    {
        if (double.IsNaN(progress) || progress < 0)
        {
            return 0;
        }

        return Math.Min(progress, 1);
    }

    private void ApplyText()
    {
        DurationTextBlock.Text = _text;
        CoveredTextBlock.Text = _text;
        AutomationProperties.SetName(this, _text);
    }

    private void UpdateFill()
    {
        var width = BarRoot.ActualWidth;
        var height = BarRoot.ActualHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        FillRect.Fill = _isPaused ? _pausedFill : _fill;

        var progress = Normalize(_progress);
        if (progress <= 0)
        {
            FillRect.Width = 0;
            FillRect.Visibility = Visibility.Collapsed;
            CoveredTextBlock.Visibility = Visibility.Collapsed;
            return;
        }

        var covered = width * progress;
        FillRect.Width = covered;
        FillRect.Visibility = Visibility.Visible;

        // The dimmed paused fill keeps the normal foreground, so the overlay is running-only.
        if (_isPaused)
        {
            CoveredTextBlock.Visibility = Visibility.Collapsed;
            return;
        }

        // The overlay text block starts after the cell's left inset, so the fill slice is
        // shifted by that inset in the text block's own coordinate space.
        CoveredTextBlock.Clip = new RectangleGeometry
        {
            Rect = new Rect(-TextLeftPadding, 0, covered, height),
        };
        CoveredTextBlock.Visibility = Visibility.Visible;
    }

    private void OnBarRootSizeChanged(object sender, SizeChangedEventArgs e) => UpdateFill();

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachRow(DataContext as CueRowViewModel);
        FindHost()?.RegisterDurationBar(this);
        UpdateFill();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        DetachRow();
        FindHost()?.UnregisterDurationBar(this);
    }

    private void OnDataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        if (IsLoaded)
        {
            AttachRow(args.NewValue as CueRowViewModel);
        }
    }

    private void AttachRow(CueRowViewModel? row)
    {
        if (ReferenceEquals(_row, row))
        {
            UpdateRow();
            return;
        }

        DetachRow();
        _row = row;
        if (_row is not null)
        {
            _row.PropertyChanged += OnRowPropertyChanged;
        }

        UpdateRow();
    }

    private void DetachRow()
    {
        if (_row is not null)
        {
            _row.PropertyChanged -= OnRowPropertyChanged;
            _row = null;
        }
    }

    private void UpdateRow()
    {
        CueId = _row?.Cue.Id ?? string.Empty;
        Text = _row?.DurationText ?? string.Empty;
    }

    private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CueRowViewModel.DurationText))
        {
            Text = _row?.DurationText ?? string.Empty;
        }
        else if (e.PropertyName is nameof(CueRowViewModel.Cue))
        {
            UpdateRow();
        }
    }

    private CueListView? FindHost()
    {
        DependencyObject? parent = this;
        for (var depth = 0; depth < 256 && parent is not null; depth++)
        {
            if (parent is CueListView host)
            {
                return host;
            }

            parent = VisualTreeHelper.GetParent(parent);
        }

        return null;
    }

    private static Brush CreateBrush(byte red, byte green, byte blue)
        => new SolidColorBrush(global::Windows.UI.Color.FromArgb(0xFF, red, green, blue));
}
