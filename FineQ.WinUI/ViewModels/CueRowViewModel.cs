#nullable enable

using System;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using uniffi.fineq_ffi;

namespace FineQ.Windows.ViewModels;

/// <summary>
/// One cue-list row projected from a <see cref="CueDto"/> plus display-only live state.
///
/// Rows are updated in place when the snapshot changes and receive a cheap
/// <see cref="SetLive"/> call at 10 Hz. Only the running/paused/audition bits are compared, so a
/// progress tick does not invalidate every cell in the list (the Windows equivalent of the macOS
/// per-row progress fix).
/// </summary>
internal sealed class CueRowViewModel : ObservableObject
{
    private readonly Func<CueDto, string> _targetResolver;
    private readonly Func<CueDto, double> _durationResolver;
    private readonly Func<CueDto, string>? _nameResolver;

    private CueDto _cue;
    private RunningDto? _running;
    private string? _playheadId;
    private string _target;
    private bool _isGroupExpanded = true;
    private int _groupChildCount;
    private string? _resolvedName;

    public CueRowViewModel(CueDto cue)
        : this(cue, static value => value.Summary, static value => value.ScheduledDurationSecs, null)
    {
    }

    public CueRowViewModel(
        CueDto cue,
        Func<CueDto, string> targetResolver,
        Func<CueDto, double> durationResolver,
        Func<CueDto, string>? nameResolver = null)
    {
        _cue = cue ?? throw new ArgumentNullException(nameof(cue));
        _targetResolver = targetResolver ?? throw new ArgumentNullException(nameof(targetResolver));
        _durationResolver = durationResolver ?? throw new ArgumentNullException(nameof(durationResolver));
        _nameResolver = nameResolver;
        _target = _targetResolver(cue);
        _resolvedName = _nameResolver?.Invoke(cue);
    }

    public CueDto Cue => _cue;

    public string Number => _cue.Number;

    public string Name => _resolvedName ?? (string.IsNullOrEmpty(_cue.Name) ? "Untitled cue" : _cue.Name);

    public string Target => _target;

    public string PreWaitText => FormatSeconds(_cue.PreWaitSecs);

    public string DurationText => FormatSeconds(_durationResolver(_cue));

    public string PostWaitText =>
        FormatSeconds(_cue.Kind == KindDto.Wait ? _cue.DurationSecs : _cue.PostWaitSecs);

    public string ContinueGlyph => _cue.ContinueMode switch
    {
        ContinueDto.AutoContinue => "\u21B3", // ↳ auto-continue
        ContinueDto.AutoFollow => "\u21D2",   // ⇒ auto-follow
        _ => "-",                             // plain dash: does not continue
    };

    public Brush ColorBrush => ColorBrushes.For(_cue.Color);

    public string StatusGlyph
    {
        get
        {
            if (IsPaused) return "\u23F8";       // ⏸
            if (IsAuditioning) return "\u25C9";  // ◉
            if (IsRunning) return "\u25B6";      // ▶
            if (IsBroken) return "\u26A0";       // ⚠
            if (IsLoaded) return "\u23FA";       // ⏺
            if (IsStandby) return "\u2192";      // →
            return string.Empty;
        }
    }

    public bool IsStandby =>
        !string.IsNullOrEmpty(_playheadId)
        && string.Equals(_cue.Id, _playheadId, StringComparison.Ordinal);

    public bool IsRunning => _running is not null;

    public bool IsPaused => _running?.Paused == true;

    public bool IsAuditioning => _running?.Audition == true;

    public bool IsBroken => _cue.Broken;

    public bool IsLoaded => _cue.Loaded;

    public bool IsGroup => _cue.IsGroup;

    public bool IsGroupExpanded => _isGroupExpanded;

    public int GroupChildCount => _groupChildCount;

    public FluentIcons.Common.Icon GroupDisclosureIcon =>
        _isGroupExpanded
            ? FluentIcons.Common.Icon.ChevronDown
            : FluentIcons.Common.Icon.ChevronRight;

    public string GroupDisclosureTooltip =>
        _isGroupExpanded ? "Collapse group" : "Expand group";

    public Visibility GroupDisclosureVisibility =>
        IsGroup ? Visibility.Visible : Visibility.Collapsed;

    public Visibility CollapsedChildCountVisibility =>
        IsGroup && !_isGroupExpanded && _groupChildCount > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public string CollapsedChildCountText => $"({_groupChildCount})";

    public Visibility StandbyVisibility => IsStandby ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Running-state glyph: audition, paused, then running.</summary>
    public string RunGlyph => IsAuditioning
        ? "\u25C9"   // ◉
        : IsPaused
            ? "\u23F8" // ⏸
            : IsRunning
                ? "\u25B6" // ▶
                : string.Empty;

    public Visibility RunVisibility => IsRunning ? Visibility.Visible : Visibility.Collapsed;

    public string RunTooltip => IsAuditioning
        ? "Auditioning on the audition output"
        : IsPaused
            ? "Paused"
            : IsRunning
                ? "Running"
                : string.Empty;

    public Visibility LoadedVisibility => IsLoaded ? Visibility.Visible : Visibility.Collapsed;

    public Visibility BrokenVisibility => IsBroken ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Segoe MDL2 Assets glyph for the cue kind, matching Icons.xaml.</summary>
    public string KindGlyph => _cue.Kind switch
    {
        KindDto.Audio => "\uE8D6",
        KindDto.Fade => "\uE9E9",
        KindDto.Group => "\uE8B7",
        KindDto.Wait => "\uE916",
        KindDto.Control => "\uE8AB",
        KindDto.Network => "\uE968",
        KindDto.Midi => "\uE90B",
        KindDto.Memo => "\uE77C",
        _ => string.Empty,
    };

    public string GroupModeLabel => _cue.GroupMode switch
    {
        GroupModeDto.Timeline => "T",
        GroupModeDto.StartFirstAndEnter => "E",
        GroupModeDto.StartFirstAndGoToNext => "G",
        GroupModeDto.Playlist => "P",
        GroupModeDto.Random => "R",
        _ => "T",
    };

    public string HotkeyLabel => FormatHotkey(_cue.Hotkey);

    public Visibility HotkeyVisibility =>
        string.IsNullOrEmpty(HotkeyLabel) ? Visibility.Collapsed : Visibility.Visible;

    private static string FormatHotkey(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value switch
        {
            " " => "Space",
            "\r" => "Return",
            "\t" => "Tab",
            "\u001b" => "Esc",
            "\uF700" => "\u2191",
            "\uF701" => "\u2193",
            "\uF702" => "\u2190",
            "\uF703" => "\u2192",
            _ => value.ToUpperInvariant(),
        };
    }

    public uint Depth => _cue.Depth;

    public string KindName => _cue.Kind switch
    {
        KindDto.Audio => "Audio",
        KindDto.Fade => "Fade",
        KindDto.Group => "Group",
        KindDto.Wait => "Wait",
        KindDto.Control => "Control",
        KindDto.Network => "Network",
        KindDto.Midi => "MIDI",
        KindDto.Memo => "Memo",
        _ => _cue.Kind.ToString(),
    };

    /// <summary>Updates group expand/collapse display state without rebuilding the row.</summary>
    public void SetGroupState(bool isExpanded, int childCount)
    {
        var changed = _isGroupExpanded != isExpanded || _groupChildCount != childCount;
        _isGroupExpanded = isExpanded;
        _groupChildCount = childCount;
        if (changed)
        {
            OnPropertyChanged(
                nameof(IsGroupExpanded),
                nameof(GroupChildCount),
                nameof(GroupDisclosureIcon),
                nameof(GroupDisclosureTooltip),
                nameof(GroupDisclosureVisibility),
                nameof(CollapsedChildCountVisibility),
                nameof(CollapsedChildCountText));
        }
    }

    /// <summary>
    /// Replaces the DTO and its derived display values after a snapshot refresh. The row object
    /// is reused so the list keeps focus, selection and scroll position.
    /// </summary>
    public void Update(
        CueDto cue,
        string? playheadId,
        RunningDto? running,
        string? target = null,
        string? resolvedName = null)
    {
        _cue = cue ?? throw new ArgumentNullException(nameof(cue));
        _playheadId = playheadId;
        _running = running;
        _target = target ?? _targetResolver(cue);
        _resolvedName = resolvedName ?? _nameResolver?.Invoke(cue);

        OnPropertyChanged(
            nameof(Cue),
            nameof(Number),
            nameof(Name),
            nameof(Target),
            nameof(PreWaitText),
            nameof(DurationText),
            nameof(PostWaitText),
            nameof(ContinueGlyph),
            nameof(ColorBrush),
            nameof(StatusGlyph),
            nameof(IsStandby),
            nameof(IsRunning),
            nameof(IsPaused),
            nameof(IsAuditioning),
            nameof(IsBroken),
            nameof(IsLoaded),
            nameof(IsGroup),
            nameof(Depth),
            nameof(KindName),
            nameof(StandbyVisibility),
            nameof(RunGlyph),
            nameof(RunVisibility),
            nameof(RunTooltip),
            nameof(LoadedVisibility),
            nameof(BrokenVisibility),
            nameof(KindGlyph),
            nameof(GroupModeLabel),
            nameof(GroupDisclosureVisibility),
            nameof(CollapsedChildCountVisibility),
            nameof(HotkeyLabel),
            nameof(HotkeyVisibility));
    }

    /// <summary>
    /// Cheap 10 Hz update. Progress itself is intentionally not projected: only a cue starting,
    /// finishing, pausing, resuming or changing audition state changes a bound property.
    /// </summary>
    public void SetLive(string? playheadId, RunningDto? running)
    {
        var playheadChanged = !string.Equals(_playheadId, playheadId, StringComparison.Ordinal);
        var runningChanged = !SameRunningState(_running, running);

        _playheadId = playheadId;
        _running = running;

        if (playheadChanged)
        {
            OnPropertyChanged(nameof(IsStandby), nameof(StandbyVisibility));
        }

        if (runningChanged)
        {
            OnPropertyChanged(
                nameof(IsRunning),
                nameof(IsPaused),
                nameof(IsAuditioning),
                nameof(RunGlyph),
                nameof(RunVisibility),
                nameof(RunTooltip));
        }

        if (playheadChanged || runningChanged)
        {
            OnPropertyChanged(nameof(StatusGlyph));
        }
    }

    /// <summary>Media lengths arrive asynchronously; refresh only the timing columns.</summary>
    public void RefreshTiming()
    {
        OnPropertyChanged(
            nameof(PreWaitText),
            nameof(DurationText),
            nameof(PostWaitText));
    }

    private static bool SameRunningState(RunningDto? left, RunningDto? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        return left.Paused == right.Paused
               && left.Audition == right.Audition
               && left.CueId == right.CueId;
    }

    public static string FormatSeconds(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || Math.Abs(seconds) < 0.0005)
        {
            return "-";
        }

        return seconds.ToString("0.##", CultureInfo.CurrentCulture) + " s";
    }

    /// <summary>
    /// WinUI brushes are not freezable and are created once per color on the UI thread, the first
    /// time a row projects its color. The brush objects are then shared by every row.
    /// </summary>
    private static class ColorBrushes
    {
        private static readonly Brush None = Create(0x8C, 0x8C, 0x8C);
        private static readonly Brush Red = Create(0xD9, 0x3B, 0x3B);
        private static readonly Brush Orange = Create(0xE0, 0x82, 0x22);
        private static readonly Brush Yellow = Create(0xD6, 0xB5, 0x1E);
        private static readonly Brush Green = Create(0x3E, 0xA6, 0x5B);
        private static readonly Brush Cyan = Create(0x31, 0xA8, 0xB0);
        private static readonly Brush Blue = Create(0x3C, 0x77, 0xD6);
        private static readonly Brush Purple = Create(0x8B, 0x5C, 0xD6);
        private static readonly Brush Pink = Create(0xD6, 0x5C, 0xA8);

        public static Brush For(ColorDto color) => color switch
        {
            ColorDto.Red => Red,
            ColorDto.Orange => Orange,
            ColorDto.Yellow => Yellow,
            ColorDto.Green => Green,
            ColorDto.Cyan => Cyan,
            ColorDto.Blue => Blue,
            ColorDto.Purple => Purple,
            ColorDto.Pink => Pink,
            _ => None,
        };

        private static Brush Create(byte red, byte green, byte blue)
            => new SolidColorBrush(global::Windows.UI.Color.FromArgb(0xFF, red, green, blue));
    }
}
