#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Input;
using FineQ.Windows.Platform;
using FineQ.Windows.Services;
using uniffi.fineq_ffi;

namespace FineQ.Windows.ViewModels;

/// <summary>
/// Parameter for <c>WorkspaceViewModel.MoveCueToCommand</c>. <see cref="TargetId"/> is the cue
/// the source should be placed before; null appends to the source's own container. When
/// <see cref="AsChild"/> is true, the target must be a Group and the source must already be one
/// of its children. The cue list drag path uses <c>WorkspaceViewModel.MoveCues</c> instead,
/// which can reparent through <c>Core.MoveCues</c>.
/// </summary>
internal sealed record CueMoveRequest(string SourceId, string? TargetId, bool AsChild = false);

internal enum CueEditorField
{
    Number,
    Name,
    Notes,
    Target,
    PreWait,
    Duration,
    PostWait,
}

internal enum CueIssueTarget
{
    None,
    AudioFile,
    AudioPatch,
    AudioTiming,
    AudioRate,
    CueTarget,
    FadeLevels,
    OscAddress,
    OscDestination,
    MidiDestination,
    GroupChildren,
}

internal sealed record CueIssueNavigationRequest(string CueId, CueIssueTarget Target);

/// <summary>
/// The single shared view model behind every Windows view.
///
/// The full snapshot is rebuilt only when the show's structure or transport flags change.
/// Playback progress is polled through <see cref="Core.LiveState"/> at 10 Hz so a running show
/// does not make each tick clone the show and rebuild every cue DTO (the macOS CPU fix).
/// </summary>
internal sealed class WorkspaceViewModel : ObservableObject, IDisposable
{
    private const int PollIntervalMilliseconds = 100;
    private const long DoublePanicWindowMilliseconds = 600;

    private readonly FineQCoreService _service;
    private readonly IUiDispatcher _dispatcher;
    private readonly IDialogService _dialogs;
    private readonly IFilePickerService _pickers;
    private readonly IClipboardService _clipboard;
    private readonly FileImportService _files;
    private readonly List<Action> _commandStates = new();
    private readonly bool _ownsService;
    private IDisposable? _pollTimer;

    private readonly Dictionary<string, double> _mediaLengths = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _requestedMediaPaths = new(StringComparer.OrdinalIgnoreCase);
    private WindowsOutputSink? _outputSink;

    private Dictionary<string, CueDto> _cueById = new(StringComparer.Ordinal);
    private Dictionary<string, List<CueDto>> _childrenByParent = new(StringComparer.Ordinal);
    private Dictionary<string, RunningDto> _runningById = new(StringComparer.Ordinal);
    private readonly HashSet<string> _collapsedGroupIds = new(StringComparer.Ordinal);

    private Snapshot _snapshot = null!;
    private LiveState _live = null!;

    private CueRowViewModel? _selectedCue;
    private CueRowViewModel? _standbyRow;
    private CueDto? _editingCue;
    private bool _syncingSelection;
    private bool _isCueListUpdating;

    private bool _showMode;
    private bool _showsWelcome = true;
    private string? _outputError;
    private string _title = "Untitled Show";
    private bool _isDirty;
    private bool _isPanicking;
    private int _runningCount;
    private string? _auditionDevice;
    private bool _disposed;
    private long _lastPanicTick;
    private string _commandStateKey = string.Empty;

    /// <summary>
    /// App.xaml.cs constructs the sink and core during startup and then hands them to the view
    /// model. The caller keeps ownership of the core, so this instance does not dispose it.
    /// </summary>
    public WorkspaceViewModel(
        Core core,
        WindowsOutputSink sink,
        IUiDispatcher dispatcher,
        IDialogService dialogs,
        IFilePickerService pickers,
        IClipboardService clipboard)
        : this(
            new FineQCoreService(core),
            dispatcher,
            dialogs,
            pickers,
            clipboard,
            ownsService: false)
    {
        _outputSink = sink;
        sink.AttachCore(core);
        sink.OutputError += OnOutputSinkError;
        ConfigureOscListener(_snapshot.OscEnabled, _snapshot.OscListenPort);
    }

    /// <summary>
    /// Test and design-time constructor: every shell seam is supplied by the caller, and the
    /// caller decides whether the view model owns (and therefore disposes) the core service.
    /// </summary>
    public WorkspaceViewModel(
        FineQCoreService service,
        IUiDispatcher dispatcher,
        IDialogService dialogs,
        IFilePickerService pickers,
        IClipboardService clipboard,
        bool ownsService = false,
        RecentShows? recentShows = null,
        KeyboardBindings? keyboardBindings = null,
        WorkspaceSettings? settings = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _pickers = pickers ?? throw new ArgumentNullException(nameof(pickers));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        _files = new FileImportService(_pickers);
        RecentShows = recentShows ?? new global::FineQ.Windows.Services.RecentShows();
        Keyboard = keyboardBindings ?? new KeyboardBindings();
        Settings = settings ?? new WorkspaceSettings();
        _ownsService = ownsService;
        Core = service.Core;

        Settings.PropertyChanged += OnSettingsPropertyChanged;

        if (service.OutputSink is { } outputSink)
        {
            _outputSink = outputSink;
            outputSink.OutputError += OnOutputSinkError;
            outputSink.AttachCore(Core);
        }

        Cues = new ObservableCollection<CueRowViewModel>();
        SelectedCues = new ObservableCollection<CueRowViewModel>();

        InitializeCommands();

        // A shell may replace this with its own native prompt. The fallback keeps New/Open
        // safe even when the shell only handles the window-close path.
        ConfirmDiscardChangesAsync ??= ConfirmDiscardWithDialogAsync;

        var initial = service.ReadSnapshot();
        if (initial is null)
        {
            throw new InvalidOperationException(
                service.LastError ?? "The fineQ core did not return an initial snapshot.");
        }

        _snapshot = initial;
        _live = service.ReadLiveState()
                ?? new LiveState(
                    Array.Empty<RunningDto>(),
                    initial.GoBlocked,
                    initial.Panicking,
                    initial.IsDirty);

        ApplySnapshot(initial);
        RefreshDeviceLists();

        StartPolling();
    }

    // MARK: - Contract properties

    public Core Core { get; }

    public Snapshot Snapshot => _snapshot;

    public LiveState Live => _live;

    /// <summary>Latest cue DTOs keyed by id, shared with views instead of rebuilding a snapshot index.</summary>
    public IReadOnlyDictionary<string, CueDto> CueById => _cueById;

    /// <summary>Running cues keyed by id, refreshed by each 10 Hz poll.</summary>
    public IReadOnlyDictionary<string, RunningDto> RunningById => _runningById;

    public ObservableCollection<CueRowViewModel> Cues { get; }

    /// <summary>
    /// Every selected cue row in cue-list order. <see cref="SelectedCue"/> remains the primary
    /// (the inspector target and the single-target commands); batch-safe commands such as
    /// Delete, Move and drag reorder read this collection.
    /// </summary>
    public ObservableCollection<CueRowViewModel> SelectedCues { get; }

    /// <summary>True when at least one row is selected.</summary>
    public bool HasSelection => _selectedCue is not null || SelectedCues.Count > 0;

    /// <summary>True when the list may be reordered by drag or by the move commands.</summary>
    public bool CanReorderCues => !ShowMode && RunningCount == 0;

    /// <summary>
    /// True while <see cref="ApplySnapshot"/> reshapes <see cref="Cues"/>. The cue list ignores
    /// selection changes during that window so an intermediate collection change cannot
    /// collapse the restored multi-selection.
    /// </summary>
    public bool IsCueListUpdating
    {
        get => _isCueListUpdating;
        private set => SetProperty(ref _isCueListUpdating, value);
    }

    /// <summary>
    /// The primary cue: the inspector target and the cue that single-target row commands act
    /// on. In a multi-selection this is the row the operator last clicked; the full selection
    /// lives in <see cref="SelectedCues"/>.
    /// </summary>
    public CueRowViewModel? SelectedCue
    {
        get => _selectedCue;
        set
        {
            if (ReferenceEquals(_selectedCue, value))
            {
                return;
            }

            _selectedCue = value;
            _editingCue = value?.Cue;

            // A programmatic selection (Add Cue, Select Playhead, external navigation)
            // replaces the multi-selection. The cue list suppresses this collapse through
            // SetSelection so pointer multi-select is preserved.
            if (!_syncingSelection)
            {
                ReplaceSelection(value is null
                    ? Array.Empty<CueRowViewModel>()
                    : new[] { value });
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(EditingCue));
            RaiseCommandStates(force: true);
        }
    }

    /// <summary>
    /// Applies the cue list's multi-selection. <paramref name="primary"/> is the row the
    /// operator last clicked; when it is null the first selected row becomes primary. Rows that
    /// are no longer part of <see cref="Cues"/> are ignored so a stale DataGrid selection can
    /// never leave deleted rows in the command set.
    /// </summary>
    public void SetSelection(IEnumerable<CueRowViewModel> rows, CueRowViewModel? primary)
    {
        var selected = new List<CueRowViewModel>();
        foreach (var row in rows)
        {
            if (row is not null && Cues.Contains(row) && !selected.Contains(row))
            {
                selected.Add(row);
            }
        }

        if (primary is not null && Cues.Contains(primary) && !selected.Contains(primary))
        {
            selected.Insert(0, primary);
        }

        _syncingSelection = true;
        try
        {
            ReplaceSelection(selected);
            SelectedCue = primary ?? selected.FirstOrDefault();
        }
        finally
        {
            _syncingSelection = false;
        }

        RaiseCommandStates(force: true);
    }

    /// <summary>
    /// The cue shown in the inline inspector. It follows the selection unless a view explicitly
    /// puts a different cue here. Record updates are applied through <see cref="UpdateCue"/>.
    /// </summary>
    public CueDto? EditingCue
    {
        get => _editingCue;
        set
        {
            if (ReferenceEquals(_editingCue, value))
            {
                return;
            }

            _editingCue = value;
            OnPropertyChanged();
        }
    }

    /// <summary>The cue on standby (the playhead), also exposed for the transport header.</summary>
    public CueRowViewModel? Standby => _standbyRow;

    public CueDto? StandbyCue
    {
        get
        {
            var playhead = _snapshot.Playhead;
            return !string.IsNullOrEmpty(playhead) && _cueById.TryGetValue(playhead, out var cue)
                ? cue
                : null;
        }
    }

    public bool ShowMode
    {
        get => _showMode;
        set
        {
            if (SetProperty(ref _showMode, value))
            {
                RaiseCommandStates(force: true);
            }
        }
    }

    public bool ShowsWelcome
    {
        get => _showsWelcome;
        set => SetProperty(ref _showsWelcome, value);
    }

    public string? OutputError
    {
        get => _outputError;
        set => SetProperty(ref _outputError, value);
    }

    /// <summary>Raised with a stable code when a reportable workspace failure changes the banner.</summary>
    public event Action<string, string>? FailureReported;

    /// <summary>Sets the inline banner and reports the failure only when the text changes.</summary>
    public void ReportFailure(string message, string code, string cueKind = "other")
    {
        var changed = !string.Equals(_outputError, message, StringComparison.Ordinal);
        OutputError = message;
        if (changed)
        {
            FailureReported?.Invoke(code, cueKind);
        }
    }

    public string Title
    {
        get => _title;
        private set => SetProperty(ref _title, value);
    }

    public bool IsDirty
    {
        get => _isDirty;
        private set => SetProperty(ref _isDirty, value);
    }

    public bool IsPanicking
    {
        get => _isPanicking;
        private set => SetProperty(ref _isPanicking, value);
    }

    public int RunningCount
    {
        get => _runningCount;
        private set => SetProperty(ref _runningCount, value);
    }

    public string? AuditionDevice
    {
        get => _auditionDevice;
        private set => SetProperty(ref _auditionDevice, value);
    }

    public bool GoBlocked => _live.GoBlocked;

    // MARK: - Shell services and hooks

    public RecentShows RecentShows { get; }

    public ObservableCollection<RecentShowEntry> RecentShowEntries => RecentShows.Entries;

    public KeyboardBindings Keyboard { get; }

    /// <summary>
    /// Friendly names of the available audio outputs, in DeviceRegistry order (System Default
    /// first). Audio cues store the name or the matching <see cref="AudioDeviceIds"/> value;
    /// both resolve through <c>DeviceRegistry.TryResolveAudioDevice</c>.
    /// </summary>
    public IReadOnlyList<string> AudioDevices { get; private set; } = Array.Empty<string>();

    /// <summary>Stable device ids parallel to <see cref="AudioDevices"/> (empty = default).</summary>
    public IReadOnlyList<string> AudioDeviceIds { get; private set; } = Array.Empty<string>();

    /// <summary>Alias used by inspectors that bind a generic device-choice list.</summary>
    public IReadOnlyList<string> DeviceChoices => AudioDevices;

    /// <summary>MIDI output destination names (MIDI cues store the destination by name).</summary>
    public IReadOnlyList<string> MidiDestinations { get; private set; } = Array.Empty<string>();

    /// <summary>Persisted application preferences, including the MIDI input switch.</summary>
    public WorkspaceSettings Settings { get; }

    /// <summary>
    /// MIDI input preference. The Windows port has no MIDI input service yet; a future platform
    /// implementation should subscribe to <see cref="MidiInputEnabledChanged"/> and open/close
    /// its input port. The value is persisted either way, so Settings can bind it now without
    /// silently forgetting the operator's choice.
    /// </summary>
    public bool MidiInputEnabled
    {
        get => Settings.MidiInputEnabled;
        set
        {
            if (Settings.MidiInputEnabled == value)
            {
                return;
            }

            // Never let a locked/missing settings profile break a settings toggle.
            try
            {
                Settings.MidiInputEnabled = value;
            }
            catch (Exception)
            {
                // Persistence is best-effort; the property change is still reported below.
                OnPropertyChanged();
            }
        }
    }

    /// <summary>Raised when <see cref="MidiInputEnabled"/> changes (platform input hook).</summary>
    public event EventHandler<bool>? MidiInputEnabledChanged;

    /// <summary>
    /// Called by New/Open when the current show has unsaved changes. The shell may install its
    /// own native prompt; resolving false cancels the replacement. When unset, the built-in
    /// save/discard/cancel dialog is used.
    /// </summary>
    public Func<string, Task<bool>>? ConfirmDiscardChangesAsync { get; set; }

    /// <summary>
    /// Synchronous variant for shells that already hold a modal answer (the window-close path).
    /// When set it is consulted before <see cref="ConfirmDiscardChangesAsync"/>.
    /// </summary>
    public Func<string, bool>? ConfirmDiscardChanges { get; set; }

    /// <summary>Native file pickers injected by the shell (also used by the cue editor).</summary>
    public IFilePickerService Pickers => _pickers;

    /// <summary>Dialog surface injected by the shell.</summary>
    public IDialogService Dialogs => _dialogs;

    /// <summary>Clipboard surface injected by the shell.</summary>
    public IClipboardService Clipboard => _clipboard;

    /// <summary>Raised by Edit Selected so the cue list can focus the inline name editor.</summary>
    public event EventHandler<string>? EditCueRequested;

    /// <summary>Focuses a specific Basics field in the inspector (QLab N/Q/O/T/E/D/W shortcuts).</summary>
    public event EventHandler<CueEditorField>? EditFieldRequested;

    /// <summary>Selects a cue, reveals the inspector, switches to the relevant tab, and highlights the control for a warning.</summary>
    public event EventHandler<CueIssueNavigationRequest>? NavigateToIssueRequested;

    /// <summary>Toggles visibility of the inspector pane (QLab Ctrl+I / Cmd+I).</summary>
    public event EventHandler? ToggleInspectorRequested;

    /// <summary>Switches inspector tabs (QLab Ctrl+Left/Right / Cmd+Left/Right).</summary>
    public event EventHandler<int>? SwitchInspectorTabRequested;

    /// <summary>Prompts for a cue number to select (QLab Ctrl+J / Cmd+J).</summary>
    public event EventHandler? SelectCuePromptRequested;

    /// <summary>Prompts for a cue number to move the playhead to (QLab Ctrl+Shift+J / Cmd+Shift+J).</summary>
    public event EventHandler? MovePlayheadPromptRequested;

    public void RequestEditField(CueEditorField field)
    {
        if (ShowMode || _selectedCue is null)
        {
            return;
        }

        EditFieldRequested?.Invoke(this, field);
    }

    public void RequestNavigateToIssue(string cueId, CueIssueTarget target)
    {
        if (string.IsNullOrWhiteSpace(cueId))
        {
            return;
        }

        var row = Cues.FirstOrDefault(r => string.Equals(r.Cue.Id, cueId, StringComparison.Ordinal));
        if (row is not null)
        {
            SelectedCue = row;
            EditingCue = row.Cue;
        }

        NavigateToIssueRequested?.Invoke(this, new CueIssueNavigationRequest(cueId, target));
    }

    public void RequestShowWarnings(string? focusCueId = null)
    {
        FocusedWarningCueId = focusCueId;
        ShowWarningsRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Optional cue ID to emphasize when the Cue Warnings dialog opens.</summary>
    public string? FocusedWarningCueId { get; set; }

    public void RequestToggleInspector() => ToggleInspectorRequested?.Invoke(this, EventArgs.Empty);

    public void RequestSwitchInspectorTab(int delta) => SwitchInspectorTabRequested?.Invoke(this, delta);

    public void RequestSelectCuePrompt() => SelectCuePromptRequested?.Invoke(this, EventArgs.Empty);

    public void RequestMovePlayheadPrompt() => MovePlayheadPromptRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Raised by <see cref="ShowSettingsCommand"/>. MainWindow is expected to subscribe and
    /// open SettingsView (or the settings window) without changing Show Mode.
    /// </summary>
    public event EventHandler? ShowSettingsRequested;

    /// <summary>
    /// Raised by <see cref="ShowWarningsCommand"/>. MainWindow is expected to subscribe and
    /// open the warnings dialog/sheet; the view model does not own that window.
    /// </summary>
    public event EventHandler? ShowWarningsRequested;

    /// <summary>
    /// Raised once per new audio file so the platform audio layer can decode its length and call
    /// <see cref="SetMediaDuration"/>. The model does not decode media itself.
    /// </summary>
    public event EventHandler<string>? MediaDurationRequested;

    // MARK: - Commands

    public ICommand GoCommand { get; private set; } = null!;
    public ICommand PanicCommand { get; private set; } = null!;
    public ICommand StopAllCommand { get; private set; } = null!;
    public ICommand PauseAllCommand { get; private set; } = null!;
    public ICommand ResumeAllCommand { get; private set; } = null!;
    public ICommand ResetAllCommand { get; private set; } = null!;
    public ICommand PreviewCommand { get; private set; } = null!;
    public ICommand AuditionCommand { get; private set; } = null!;
    public ICommand StartSelectedCommand { get; private set; } = null!;
    public ICommand PauseSelectedCommand { get; private set; } = null!;
    public ICommand StopSelectedCommand { get; private set; } = null!;
    public ICommand SetStandbyCommand { get; private set; } = null!;
    public ICommand EditSelectedCommand { get; private set; } = null!;
    public ICommand DeleteSelectedCommand { get; private set; } = null!;
    public ICommand MoveCueUpCommand { get; private set; } = null!;
    public ICommand MoveCueDownCommand { get; private set; } = null!;
    public ICommand AddCueCommand { get; private set; } = null!;
    public ICommand AddTransportCueCommand { get; private set; } = null!;
    public ICommand SaveCommand { get; private set; } = null!;
    public ICommand SaveAsCommand { get; private set; } = null!;
    public ICommand OpenCommand { get; private set; } = null!;
    public ICommand NewCommand { get; private set; } = null!;
    public ICommand ShowSettingsCommand { get; private set; } = null!;
    public ICommand ShowWarningsCommand { get; private set; } = null!;
    public ICommand ToggleShowModeCommand { get; private set; } = null!;

    // Extra commands used by the Welcome view and the error banner.
    public ICommand OpenRecentCommand { get; private set; } = null!;
    public ICommand DismissErrorCommand { get; private set; } = null!;

    /// <summary>
    /// Legacy step-wise drag entry point. Parameter is a <see cref="CueMoveRequest"/>.
    /// Reordering uses <c>Core.MoveCue</c>; reparenting through this command stays rejected.
    /// The cue list uses <see cref="MoveCues"/> so a drop can reparent in one undo step.
    /// </summary>
    public ICommand MoveCueToCommand { get; private set; } = null!;

    // MARK: - Polling

    /// <summary>
    /// Raised on the UI thread after every 10 Hz live-state poll, including progress-only ticks,
    /// so views can project progress without owning their own playback timers.
    /// </summary>
    public event EventHandler? PlaybackTick;

    /// <summary>Cheap live-state refresh, called from the 10 Hz timer.</summary>
    public void StartPolling()
    {
        if (_disposed || _pollTimer is not null)
        {
            return;
        }

        _pollTimer = _dispatcher.CreateTimer(
            TimeSpan.FromMilliseconds(PollIntervalMilliseconds),
            PollLive);
    }

    public void StopPolling()
    {
        _pollTimer?.Dispose();
        _pollTimer = null;
    }

    private void PollLive()
    {
        if (_disposed || !_dispatcher.HasThreadAccess)
        {
            return;
        }

        var live = _service.ReadLiveState();
        if (live is null)
        {
            return;
        }

        ApplyLive(live);

        // A cue starting/finishing, a phase change, a pause, audition, GO protection toggle
        // or an autosave dirty-baseline change still needs the full snapshot for guards,
        // selection, standby display and the window title.
        if (!SameRunningStructure(live.Running, _snapshot.Running)
            || live.GoBlocked != _snapshot.GoBlocked
            || live.Panicking != _snapshot.Panicking
            || live.IsDirty != _snapshot.IsDirty)
        {
            Refresh();
        }

        PlaybackTick?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyLive(LiveState live)
    {
        var previous = _live;
        var flagsChanged = live.Panicking != previous.Panicking
                           || live.GoBlocked != previous.GoBlocked;
        var runningChanged = !SameRunningStructure(live.Running, previous.Running);

        var runningById = new Dictionary<string, RunningDto>(live.Running.Length, StringComparer.Ordinal);
        foreach (var running in live.Running)
        {
            runningById[running.CueId] = running;
        }

        foreach (var row in Cues)
        {
            row.SetLive(
                _snapshot.Playhead,
                runningById.TryGetValue(row.Cue.Id, out var running) ? running : null);
        }

        _runningById = runningById;
        _live = live;

        if (flagsChanged || runningChanged)
        {
            OnPropertyChanged(nameof(Live), nameof(GoBlocked));
        }

        IsPanicking = live.Panicking;
        RunningCount = live.Running.Length;
        RaiseCommandStates(force: false);
    }

    /// <summary>
    /// Compares everything about the running set except continuously changing progress. This is
    /// what keeps the 10 Hz pump from rebuilding the full snapshot.
    /// </summary>
    private static bool SameRunningStructure(RunningDto[] left, RunningDto[] right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left.Length != right.Length)
        {
            return false;
        }

        for (var index = 0; index < left.Length; index++)
        {
            var lhs = left[index];
            var rhs = right[index];
            if (lhs.CueId != rhs.CueId
                || lhs.Phase != rhs.Phase
                || lhs.Paused != rhs.Paused
                || lhs.Audition != rhs.Audition
                || !lhs.PlaylistOrder.SequenceEqual(rhs.PlaylistOrder)
                || !lhs.FadingOut.SequenceEqual(rhs.FadingOut)
                || (lhs.Progress < 0) != (rhs.Progress < 0))
            {
                return false;
            }
        }

        return true;
    }

    // MARK: - Refresh

    /// <summary>Reads a full snapshot and updates the cue list. Safe to call from any thread.</summary>
    public void Refresh()
    {
        if (_disposed)
        {
            return;
        }

        if (!_dispatcher.HasThreadAccess)
        {
            _dispatcher.TryEnqueue(Refresh);
            return;
        }

        var updated = _service.ReadSnapshot();
        if (updated is null)
        {
            if (OutputError is null)
            {
                ReportFailure(
                    "Couldn’t refresh the show: " + (_service.LastError ?? "unknown error"),
                    "SHOW_LOAD_FAILED");
            }

            return;
        }

        ApplySnapshot(updated);
    }

    private void ApplySnapshot(Snapshot snapshot)
    {
        var previousSelectionId = _selectedCue?.Cue.Id;
        var previousSelectionIds = SelectedCues.Select(row => row.Cue.Id).ToArray();
        var previousEditingId = _editingCue?.Id;

        _snapshot = snapshot;
        RebuildIndexes(snapshot);

        _runningById = new Dictionary<string, RunningDto>(snapshot.Running.Length, StringComparer.Ordinal);
        foreach (var running in snapshot.Running)
        {
            _runningById[running.CueId] = running;
        }

        IsCueListUpdating = true;
        try
        {
            SyncRows(snapshot, previousSelectionId, previousSelectionIds, previousEditingId);
        }
        finally
        {
            IsCueListUpdating = false;
        }

        Title = DisplayTitle(snapshot);
        AuditionDevice = snapshot.AuditionDevice;
        _live = new LiveState(
            snapshot.Running,
            snapshot.GoBlocked,
            snapshot.Panicking,
            snapshot.IsDirty);
        IsPanicking = snapshot.Panicking;
        RunningCount = snapshot.Running.Length;

        OnPropertyChanged(
            nameof(Snapshot),
            nameof(Live),
            nameof(GoBlocked),
            nameof(Standby),
            nameof(StandbyCue),
            nameof(EditingCue));

        UpdateDirty();
        RequestMissingMediaDurations(snapshot);
        SyncOutputConfiguration();
        RaiseCommandStates(force: true);
    }

    private void RebuildIndexes(Snapshot snapshot)
    {
        _cueById = new Dictionary<string, CueDto>(snapshot.Cues.Length, StringComparer.Ordinal);
        _childrenByParent = new Dictionary<string, List<CueDto>>(StringComparer.Ordinal);

        foreach (var cue in snapshot.Cues)
        {
            _cueById[cue.Id] = cue;
            if (cue.ParentId is { } parentId)
            {
                if (!_childrenByParent.TryGetValue(parentId, out var children))
                {
                    children = new List<CueDto>();
                    _childrenByParent[parentId] = children;
                }

                children.Add(cue);
            }
        }
    }

    private void SyncRows(
        Snapshot snapshot,
        string? selectionId,
        IReadOnlyList<string> selectionIds,
        string? editingId)
    {
        // Drop stale collapsed ids that no longer refer to an existing group.
        _collapsedGroupIds.RemoveWhere(id => !_cueById.TryGetValue(id, out var cue) || !cue.IsGroup);

        var rows = new List<CueRowViewModel>(snapshot.Cues.Length);
        var existing = new Dictionary<string, CueRowViewModel>(Cues.Count, StringComparer.Ordinal);
        foreach (var row in Cues)
        {
            existing[row.Cue.Id] = row;
        }

        foreach (var cue in snapshot.Cues)
        {
            if (HasCollapsedAncestor(cue))
            {
                continue;
            }

            if (!existing.TryGetValue(cue.Id, out var row))
            {
                row = new CueRowViewModel(cue, TargetText, Duration, DisplayName);
            }
            else
            {
                row.Update(
                    cue,
                    snapshot.Playhead,
                    _runningById.TryGetValue(cue.Id, out var running) ? running : null,
                    TargetText(cue),
                    DisplayName(cue));
            }

            var childCount = _childrenByParent.TryGetValue(cue.Id, out var children)
                ? children.Count
                : 0;
            row.SetGroupState(!_collapsedGroupIds.Contains(cue.Id), childCount);

            rows.Add(row);
        }

        var keep = rows.Select(row => row.Cue.Id).ToHashSet(StringComparer.Ordinal);
        for (var index = Cues.Count - 1; index >= 0; index--)
        {
            if (!keep.Contains(Cues[index].Cue.Id))
            {
                Cues.RemoveAt(index);
            }
        }

        for (var index = 0; index < rows.Count; index++)
        {
            if (index < Cues.Count && ReferenceEquals(Cues[index], rows[index]))
            {
                continue;
            }

            var existingIndex = Cues.IndexOf(rows[index]);
            if (existingIndex >= 0)
            {
                Cues.Move(existingIndex, index);
            }
            else
            {
                Cues.Insert(index, rows[index]);
            }
        }

        while (Cues.Count > rows.Count)
        {
            Cues.RemoveAt(Cues.Count - 1);
        }

        CueRowViewModel? selected = null;
        if (!string.IsNullOrEmpty(selectionId))
        {
            selected = rows.FirstOrDefault(
                row => string.Equals(row.Cue.Id, selectionId, StringComparison.Ordinal));
        }

        // Restore the full multi-selection by id. Rows that disappeared are dropped, and the
        // primary stays the last-clicked row even when the selection order changed.
        var restored = new List<CueRowViewModel>(selectionIds.Count);
        foreach (var id in selectionIds)
        {
            var row = rows.FirstOrDefault(
                candidate => string.Equals(candidate.Cue.Id, id, StringComparison.Ordinal));
            if (row is not null && !restored.Contains(row))
            {
                restored.Add(row);
            }
        }

        if (selected is null)
        {
            selected = restored.FirstOrDefault();
        }

        if (selected is not null && !restored.Contains(selected))
        {
            restored.Insert(0, selected);
        }

        ReplaceSelection(restored);

        if (!ReferenceEquals(_selectedCue, selected))
        {
            _selectedCue = selected;
            OnPropertyChanged(nameof(SelectedCue));
        }

        CueDto? editing = null;
        if (!string.IsNullOrEmpty(editingId) && _cueById.TryGetValue(editingId, out var found))
        {
            editing = found;
        }

        editing ??= selected?.Cue;
        if (!ReferenceEquals(_editingCue, editing))
        {
            _editingCue = editing;
            OnPropertyChanged(nameof(EditingCue));
        }

        var playhead = snapshot.Playhead;
        _standbyRow = string.IsNullOrEmpty(playhead)
            ? null
            : rows.FirstOrDefault(
                row => string.Equals(row.Cue.Id, playhead, StringComparison.Ordinal));
    }

    private void UpdateDirty() => IsDirty = _snapshot.IsDirty;

    // MARK: - Projection helpers

    public bool Armed(CueDto cue) =>
        _snapshot.ArmOverrides.TryGetValue(cue.Id, out var armed) ? armed : cue.Armed;

    /// <summary>Target column text for a cue, including Control action and target overrides.</summary>
    public string TargetText(CueDto cue)
    {
        switch (cue.Kind)
        {
            case KindDto.Audio:
            case KindDto.Network:
            case KindDto.Midi:
            case KindDto.Group:
                return cue.Summary;

            case KindDto.Fade:
            case KindDto.Control:
                var targetId = _snapshot.TargetOverrides.TryGetValue(cue.Id, out var overridden)
                    ? overridden
                    : cue.TargetCueId;
                if (string.IsNullOrEmpty(targetId))
                {
                    return "No target";
                }

                if (cue.Kind == KindDto.Fade)
                {
                    return _cueById.TryGetValue(targetId, out var fadeTarget)
                        ? fadeTarget.Number
                        : "Missing cue";
                }

                var name = _cueById.TryGetValue(targetId, out var target)
                    ? (string.IsNullOrEmpty(target.Name) ? "Untitled cue" : target.Name)
                    : "Missing cue";
                return cue.Kind == KindDto.Control
                    ? $"{ControlActionTitle(cue.ControlAction)} \u2192 {name}"
                    : name;

            default:
                return string.Empty;
        }
    }

    private static string ControlActionTitle(ControlActionDto action) => action switch
    {
        ControlActionDto.Start => "Start",
        ControlActionDto.Stop => "Stop",
        ControlActionDto.Pause => "Pause",
        ControlActionDto.Load => "Load",
        ControlActionDto.Reset => "Reset",
        ControlActionDto.GoTo => "GoTo",
        ControlActionDto.Arm => "Arm",
        ControlActionDto.Disarm => "Disarm",
        ControlActionDto.Devamp => "Devamp",
        ControlActionDto.Target => "Target",
        _ => action.ToString(),
    };

    /// <summary>
    /// Action duration used by the cue list: decoded media length for Audio when available,
    /// otherwise the model's scheduled duration; Timeline/Playlist groups derive from children.
    /// </summary>
    public double Duration(CueDto cue) => DurationImpl(cue, depth: 0);

    private double DurationImpl(CueDto cue, int depth)
    {
        if (cue.Kind == KindDto.Audio)
        {
            var filePath = cue.FilePath;
            if (!cue.Looping
                && !string.IsNullOrWhiteSpace(filePath)
                && _mediaLengths.TryGetValue(filePath, out var length))
            {
                var end = cue.EndSecs ?? length;
                var span = Math.Max(0, Math.Min(length, end) - cue.StartSecs);
                return span * (1 + cue.Repeats) / Math.Max(0.01, cue.Rate);
            }

            return Math.Max(0, cue.ScheduledDurationSecs);
        }

        if (!cue.IsGroup || depth > 16)
        {
            return Math.Max(0, cue.ScheduledDurationSecs);
        }

        if (!_childrenByParent.TryGetValue(cue.Id, out var children) || children.Count == 0)
        {
            return 0;
        }

        switch (cue.GroupMode)
        {
            case GroupModeDto.Timeline:
                return children.Max(
                    child => Math.Max(0, child.PreWaitSecs) + DurationImpl(child, depth + 1));

            case GroupModeDto.Playlist:
                return children.Sum(
                    child => Math.Max(0, child.PreWaitSecs) + DurationImpl(child, depth + 1));

            default:
                return Math.Max(0, cue.ScheduledDurationSecs);
        }
    }

    private string DisplayTitle(Snapshot snapshot)
    {
        var filePath = snapshot.FilePath;
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return string.IsNullOrWhiteSpace(snapshot.Title) ? "Untitled Show" : snapshot.Title;
        }

        var path = filePath.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar);

        if (string.Equals(Path.GetFileName(path), "show.json", StringComparison.OrdinalIgnoreCase))
        {
            path = Path.GetDirectoryName(path) ?? path;
        }

        var name = Path.GetFileNameWithoutExtension(path);
        return string.IsNullOrWhiteSpace(name)
            ? (string.IsNullOrWhiteSpace(snapshot.Title) ? "Untitled Show" : snapshot.Title)
            : name;
    }

    // MARK: - Media durations (platform hook)

    /// <summary>
    /// Reports the decoded length of an audio file. The platform audio layer calls this after
    /// decoding a new media file; rows showing that file refresh their timing columns.
    /// </summary>
    public void SetMediaDuration(string path, double seconds)
    {
        if (string.IsNullOrWhiteSpace(path)
            || double.IsNaN(seconds)
            || double.IsInfinity(seconds)
            || seconds <= 0)
        {
            return;
        }

        EnsureUi(() =>
        {
            _mediaLengths[path] = seconds;
            foreach (var row in Cues)
            {
                if (row.Cue.Kind == KindDto.Audio
                    && string.Equals(row.Cue.FilePath, path, StringComparison.OrdinalIgnoreCase))
                {
                    row.RefreshTiming();
                }
            }
        });
    }

    public void ReportMediaDuration(string path, double seconds) =>
        SetMediaDuration(path, seconds);

    private void RequestMissingMediaDurations(Snapshot snapshot)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var cue in snapshot.Cues)
        {
            var filePath = cue.FilePath;
            if (cue.Kind == KindDto.Audio && !string.IsNullOrWhiteSpace(filePath))
            {
                paths.Add(filePath);
            }
        }

        foreach (var stale in _mediaLengths.Keys.Where(path => !paths.Contains(path)).ToArray())
        {
            _mediaLengths.Remove(stale);
        }

        _requestedMediaPaths.RemoveWhere(path => !paths.Contains(path));

        var handler = MediaDurationRequested;
        if (handler is null)
        {
            return;
        }

        foreach (var path in paths)
        {
            if (_mediaLengths.ContainsKey(path) || !_requestedMediaPaths.Add(path))
            {
                continue;
            }

            handler(this, path);
        }
    }

    // MARK: - File commands

    /// <summary>
    /// Synchronous open. When the show has unsaved changes the confirmation is awaited in the
    /// background (WinUI cannot run a nested modal loop) and the open completes afterwards;
    /// true then means the request was accepted for processing.
    /// </summary>
    public bool OpenShow(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        Refresh();
        if (!IsDirty)
        {
            return OpenShowNow(path);
        }

        if (ConfirmDiscardChanges is not null)
        {
            return ConfirmDiscardChanges(Title) && OpenShowNow(path);
        }

        _ = OpenShowAsync(path);
        return true;
    }

    /// <summary>Opens a show, awaiting the unsaved-changes prompt when the show is dirty.</summary>
    public async Task<bool> OpenShowAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        if (!await CanReplaceShowAsync().ConfigureAwait(true))
        {
            return false;
        }

        return OpenShowNow(path);
    }

    private bool OpenShowNow(string path)
    {
        if (!_service.Open(path))
        {
            ReportFailure(
                $"Couldn’t open “{Path.GetFileName(path)}”: {_service.LastError ?? "unknown error"}",
                "SHOW_LOAD_FAILED");
            return false;
        }

        DidReplaceShow();
        RecentShows.Add(path);
        return true;
    }

    public bool NewShow()
    {
        Refresh();
        if (!IsDirty)
        {
            return NewShowNow();
        }

        if (ConfirmDiscardChanges is not null)
        {
            return ConfirmDiscardChanges(Title) && NewShowNow();
        }

        _ = NewShowAsync();
        return true;
    }

    /// <summary>Replaces the show with an empty one, awaiting the unsaved-changes prompt.</summary>
    public async Task<bool> NewShowAsync()
    {
        if (!await CanReplaceShowAsync().ConfigureAwait(true))
        {
            return false;
        }

        return NewShowNow();
    }

    /// <summary>
    /// Closes the current show after confirming unsaved changes, stops playback, resets to a clean
    /// empty show, and returns the shell to the Welcome window.
    /// </summary>
    public async Task<bool> CloseShowAsync()
    {
        if (!await CanReplaceShowAsync().ConfigureAwait(true))
        {
            return false;
        }

        _service.TryRun(core => core.HardStop());
        if (!_service.NewShow())
        {
            ReportFailure(
                "Couldn’t close the show: " + (_service.LastError ?? "unknown error"),
                "SHOW_LOAD_FAILED");
            return false;
        }

        DidReplaceShow(showWelcome: true);
        return true;
    }

    /// <summary>Opens the multi-select audio picker and imports any chosen files into the show.</summary>
    public async Task ImportAudioFilesWithPickerAsync()
    {
        if (ShowMode)
        {
            OutputError = "Exit Show Mode before importing audio files.";
            return;
        }

        var paths = await _files.PickAudioFilesAsync().ConfigureAwait(true);
        if (paths.Count > 0)
        {
            await ImportFilesAsync(paths).ConfigureAwait(true);
        }
    }

    private bool NewShowNow()
    {
        if (!_service.NewShow())
        {
            ReportFailure(
                "Couldn’t create a new show: " + (_service.LastError ?? "unknown error"),
                "SHOW_LOAD_FAILED");
            return false;
        }

        DidReplaceShow();
        return true;
    }

    private void DidReplaceShow(bool showWelcome = false)
    {
        OutputError = null;
        SelectedCue = null;
        EditingCue = null;
        ShowsWelcome = showWelcome;
        _mediaLengths.Clear();
        _requestedMediaPaths.Clear();
        _lastPanicTick = 0;

        Refresh();
    }

    /// <summary>
    /// Confirms an unsaved show before replacing it without prompting: true when the show is
    /// clean or the shell's synchronous hook approved discarding it.
    /// </summary>
    public bool CanReplaceShow()
    {
        Refresh();
        return !IsDirty || ConfirmDiscardChanges?.Invoke(Title) != false;
    }

    /// <summary>
    /// Confirms an unsaved show through the injected dialog service (or the shell's own hook)
    /// before New/Open replaces it.
    /// </summary>
    public async Task<bool> CanReplaceShowAsync()
    {
        Refresh();
        if (!IsDirty)
        {
            return true;
        }

        if (ConfirmDiscardChanges is not null)
        {
            return ConfirmDiscardChanges(Title);
        }

        return ConfirmDiscardChangesAsync is { } confirm
            ? await confirm(Title).ConfigureAwait(true)
            : true;
    }

    /// <summary>
    /// Fallback unsaved-changes prompt for New/Open when the shell has not installed its own
    /// handler. Answering Save runs the save flow; a cancelled or failed save keeps the show.
    /// </summary>
    private async Task<bool> ConfirmDiscardWithDialogAsync(string title)
    {
        var choice = await _dialogs
            .ShowAsync(
                "Save changes?",
                $"Do you want to save changes to “{title}”?\n\nUnsaved changes will be lost if you don’t save.",
                DialogButtons.SaveDontSaveCancel)
            .ConfigureAwait(true);

        switch (choice)
        {
            case DialogResult.Yes:
                await SaveAsync().ConfigureAwait(true);
                return !IsDirty;

            case DialogResult.No:
                return true;

            default:
                return false;
        }
    }

    private async Task SaveAsync(bool saveAs = false)
    {
        var path = _snapshot.FilePath;
        if (saveAs || string.IsNullOrWhiteSpace(path))
        {
            path = await _files.ChooseShowToSaveAsync(Title, CurrentShowDirectory)
                .ConfigureAwait(true);
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            if (!_service.Save(path))
            {
                ReportFailure(
                    $"Couldn’t save “{Title}”: {_service.LastError ?? "unknown error"}",
                    "SHOW_SAVE_FAILED");
                return;
            }
        }
        else if (!_service.SaveCurrent())
        {
            ReportFailure(
                $"Couldn’t save “{Title}”: {_service.LastError ?? "unknown error"}",
                "SHOW_SAVE_FAILED");
            return;
        }

        Refresh();

        var savedPath = _snapshot.FilePath;
        if (!string.IsNullOrWhiteSpace(savedPath))
        {
            RecentShows.Add(savedPath);
        }
        else if (!string.IsNullOrWhiteSpace(path))
        {
            RecentShows.Add(path);
        }
    }

    private async Task OpenAsync()
    {
        var path = await _files.ChooseShowToOpenAsync(CurrentShowDirectory).ConfigureAwait(true);
        if (!string.IsNullOrEmpty(path))
        {
            await OpenShowAsync(path).ConfigureAwait(true);
        }
    }

    private string? CurrentShowDirectory
    {
        get
        {
            var path = _snapshot.FilePath;
            return string.IsNullOrWhiteSpace(path) ? null : Path.GetDirectoryName(path);
        }
    }

    public void OpenRecentShow(string path) => OpenShow(path);

    /// <summary>Opens a recent show, awaiting the unsaved-changes prompt when needed.</summary>
    public Task<bool> OpenRecentShowAsync(string path) => OpenShowAsync(path);

    public void ForgetRecentShow(string path) => RecentShows.Remove(path);

    public void ClearRecentShows() => RecentShows.Clear();

    // MARK: - Import

    /// <summary>
    /// Handles a drop or an "Open With" request. A single show bundle opens the show; audio
    /// files become one Audio cue per file in a single Rust undo step (or in a new show when
    /// Welcome is on screen); unsupported files are reported without becoming junk cues.
    /// The synchronous form processes the drop immediately unless a confirmation dialog is
    /// needed, in which case the work continues in the background.
    /// </summary>
    public void ImportFiles(IEnumerable<string> paths) => ImportFiles(paths, targetCueId: null);

    public void ImportFiles(IEnumerable<string> paths, string? targetCueId) =>
        _ = ImportFilesAsync(paths, targetCueId);

    /// <summary>Awaited form of <see cref="ImportFiles(IEnumerable{string}, string?)"/>.</summary>
    public async Task ImportFilesAsync(
        IEnumerable<string>? paths,
        string? targetCueId = null)
    {
        try
        {
            if (paths is null)
            {
                return;
            }

            if (ShowMode)
            {
                OutputError = "Exit Show Mode before opening or importing files.";
                return;
            }

            var list = paths.Where(path => !string.IsNullOrWhiteSpace(path)).ToArray();
            if (list.Length == 0)
            {
                return;
            }

            var dropped = Classify(list);
            if (dropped.IsEmpty)
            {
                return;
            }

            if (dropped.Shows.Count == 1 && dropped.Musicue.Count == 0 && dropped.Audio.Count == 0)
            {
                var opened = await OpenShowAsync(dropped.Shows[0]).ConfigureAwait(true);
                if (opened && dropped.Unsupported.Count > 0)
                {
                    OutputError = $"Skipped {FileList(dropped.Unsupported)}.";
                }

                return;
            }

            if (dropped.Musicue.Count == 1 && dropped.Shows.Count == 0 && dropped.Audio.Count == 0)
            {
                OutputError =
                    $"MusiCue workspace “{Path.GetFileName(dropped.Musicue[0])}” detected. "
                    + "Preview and conversion UI is currently available in the macOS app; "
                    + "Windows core bindings are ready.";
                return;
            }

            var imported = false;
            if (dropped.Audio.Count > 0)
            {
                if (ShowsWelcome && !await NewShowAsync().ConfigureAwait(true))
                {
                    return;
                }

                var parentId = targetCueId is not null
                               && _cueById.TryGetValue(targetCueId, out var target)
                               && target.IsGroup
                    ? target.Id
                    : null;
                var afterId = parentId is null
                    ? (targetCueId ?? _selectedCue?.Cue.Id)
                    : null;

                var first = _service.ImportAudioFiles(dropped.Audio, parentId, afterId);
                if (first is null)
                {
                    ReportFailure(
                        "Couldn’t add audio cues for the dropped files. "
                        + (_service.LastError ?? string.Empty),
                        "INVALID_OPERATION");
                }
                else
                {
                    if (parentId is not null)
                    {
                        _collapsedGroupIds.Remove(parentId);
                    }

                    Refresh();
                    SelectCueById(first);
                    imported = true;
                }
            }

            var messages = new List<string>();
            if (dropped.Unsupported.Count > 0)
            {
                messages.Add(
                    $"Skipped {FileList(dropped.Unsupported)}. "
                    + "Drop audio files (WAV, MP3, AIFF, FLAC, M4A), a fineQ show (.fineq), or a MusiCue workspace (.musicue).");
            }

            if (dropped.Musicue.Count > 1)
            {
                messages.Add("Only one MusiCue workspace can be imported at a time.");
            }
            else if (dropped.Musicue.Count == 1)
            {
                messages.Add(
                    $"MusiCue workspace “{Path.GetFileName(dropped.Musicue[0])}” was skipped. "
                    + "Preview and conversion UI is currently available in the macOS app.");
            }

            if (dropped.Shows.Count > 1)
            {
                messages.Add("Only one fineQ show can be opened at a time.");
            }
            else if (dropped.Shows.Count == 1 && imported)
            {
                messages.Add(
                    $"Drop “{Path.GetFileName(dropped.Shows[0])}” by itself to open that show.");
            }

            if (messages.Count > 0)
            {
                OutputError = string.Join(" ", messages);
            }
        }
        catch (Exception exception)
        {
            ReportFailure(
                "Couldn’t open the dropped files: " + exception.Message,
                "SHOW_LOAD_FAILED");
        }
    }

    /// <summary>Adds one Audio cue per path in one Rust edit and returns the first new id.</summary>
    public string? ImportAudioFiles(
        IEnumerable<string> paths,
        string? parentId = null,
        string? afterId = null)
    {
        if (ShowMode)
        {
            OutputError = "Exit Show Mode before importing files.";
            return null;
        }

        if (paths is null)
        {
            return null;
        }

        var audio = paths.Where(IsAudioFile).ToArray();
        if (audio.Length == 0)
        {
            return null;
        }

        var first = _service.ImportAudioFiles(audio, parentId, afterId);
        if (first is null)
        {
            ReportFailure(
                "Couldn’t add audio cues: " + (_service.LastError ?? "unknown error"),
                "INVALID_OPERATION");
            return null;
        }

        Refresh();
        SelectCueById(first);
        return first;
    }

    /// <summary>
    /// Pure drop classification, kept in <see cref="FileImportService"/> so a drop is explained
    /// before the show changes.
    /// </summary>
    private static ClassifiedFiles Classify(IEnumerable<string> paths) =>
        FileImportService.Classify(paths);

    private static bool IsAudioFile(string path) => FileImportService.IsAudioFile(path);

    /// <summary>Human-readable list of up to three file names, like the macOS drop banner.</summary>
    private static string FileList(IReadOnlyList<string> paths) => FileImportService.FileList(paths);

    // MARK: - Transport commands

    private bool CanGo()
    {
        return !string.IsNullOrEmpty(_snapshot.Playhead)
               && !_snapshot.Panicking
               && !_snapshot.EngineFaulted;
    }

    private void Go()
    {
        var playhead = _snapshot.Playhead;
        if (string.IsNullOrEmpty(playhead) || _snapshot.Panicking || _snapshot.EngineFaulted)
        {
            return;
        }

        // The GO button is not a key release, so it uses the non-key core path and keeps the
        // stale-standby guard. Keyboard GO goes through KeyGo and the key-up re-arm gate.
        _service.TryRun(core => { core.GoIfOnStandby(playhead); });
        Refresh();
    }

    private bool CanPanic() => RunningCount > 0 || IsPanicking;

    private void Panic()
    {
        var now = Environment.TickCount64;
        if (IsPanicking || (now - _lastPanicTick < DoublePanicWindowMilliseconds && _lastPanicTick != 0))
        {
            // Panic again (or double-tap) hard-stops immediately, like the macOS Escape rule.
            _lastPanicTick = 0;
            StopAll();
            return;
        }

        _lastPanicTick = now;
        _service.TryRun(core => core.Panic());
        Refresh();
    }

    private void StopAll()
    {
        _service.TryRun(core => core.StopAll());
        Refresh();
    }

    private void PauseAll()
    {
        _service.TryRun(core => core.PauseAll());
        Refresh();
    }

    private void ResumeAll()
    {
        _service.TryRun(core => core.ResumeAll());
        Refresh();
    }

    private void ResetAll()
    {
        _service.TryRun(core => core.ResetAll());
        Refresh();
        SelectCueById(_snapshot.Playhead);
    }

    private bool CanPreview()
    {
        var cue = _selectedCue?.Cue;
        return cue is not null && Armed(cue) && !cue.Broken && !IsPanicking;
    }

    private void Preview()
    {
        var cue = _selectedCue?.Cue;
        if (cue is null || !Armed(cue) || cue.Broken || IsPanicking)
        {
            return;
        }

        _service.TryRun(core => core.Preview(cue.Id));
        Refresh();
    }

    private bool CanAudition()
    {
        var cue = _selectedCue?.Cue;
        return cue is not null
               && cue.Kind == KindDto.Audio
               && Armed(cue)
               && !cue.Broken
               && !IsPanicking;
    }

    private void Audition()
    {
        var cue = _selectedCue?.Cue;
        if (cue is null
            || cue.Kind != KindDto.Audio
            || !Armed(cue)
            || cue.Broken
            || IsPanicking)
        {
            return;
        }

        if (_runningById.TryGetValue(cue.Id, out var running) && running.Audition)
        {
            _service.TryRun(core => core.StopCue(cue.Id));
        }
        else
        {
            _service.TryRun(core => core.AuditionCue(cue.Id));
        }

        Refresh();
    }

    private bool CanStartSelected()
    {
        var cue = _selectedCue?.Cue;
        return cue is not null && Armed(cue) && !cue.Broken && !IsPanicking;
    }

    private void StartSelected()
    {
        var cue = _selectedCue?.Cue;
        if (cue is null || !Armed(cue) || cue.Broken || IsPanicking)
        {
            return;
        }

        _service.TryRun(core => core.StartCue(cue.Id));
        Refresh();
    }

    private bool CanPauseSelected()
    {
        var cue = _selectedCue?.Cue;
        return cue is not null && _runningById.ContainsKey(cue.Id);
    }

    private void PauseSelected()
    {
        var cue = _selectedCue?.Cue;
        if (cue is null || !_runningById.TryGetValue(cue.Id, out var running))
        {
            return;
        }

        _service.TryRun(core =>
        {
            if (running.Paused)
            {
                core.ResumeCue(cue.Id);
            }
            else
            {
                core.PauseCue(cue.Id);
            }
        });
        Refresh();
    }

    private bool CanStopSelected()
    {
        var cue = _selectedCue?.Cue;
        return cue is not null && _runningById.ContainsKey(cue.Id);
    }

    private void StopSelected()
    {
        var cue = _selectedCue?.Cue;
        if (cue is null)
        {
            return;
        }

        _service.TryRun(core => core.StopCue(cue.Id));
        Refresh();
    }

    // MARK: - Selection and editing commands

    private void SetStandby()
    {
        // Standby is a single playhead: in a multi-selection the primary row wins.
        var cue = _selectedCue?.Cue;
        if (cue is null)
        {
            return;
        }

        _service.TryRun(core => core.SetPlayhead(cue.Id));
        Refresh();
    }

    private void EditSelected()
    {
        var cue = _selectedCue?.Cue;
        if (ShowMode || cue is null)
        {
            return;
        }

        EditingCue = cue;
        EditCueRequested?.Invoke(this, cue.Id);
    }

    private bool CanDeleteSelected() =>
        !ShowMode && HasSelection && RunningCount == 0;

    private async Task<bool> ConfirmDeleteIfNeededAsync(IReadOnlyList<CueRowViewModel> rows)
    {
        var ids = rows.Select(row => row.Cue.Id).ToArray();
        if (!ids.Any(id => !_service.TryRun(core => core.CueNeedsDeleteConfirmation(id), out var needed) || needed))
        {
            return true;
        }

        var title = ids.Length == 1 ? "Delete this cue?" : $"Delete {ids.Length} cues?";
        var detail = ids.Length == 1
            ? (string.IsNullOrWhiteSpace(rows[0].Name)
                ? "This cue has changes or content. Deleting it removes it from the show."
                : $"\"{rows[0].Name}\" has changes or content. Deleting it removes it from the show.")
            : "This removes the selected cues and any children they contain.";
        return await _dialogs.ShowAsync(title, detail, DialogButtons.DeleteCancel) == DialogResult.Yes;
    }

    private async Task DeleteSelected()
    {
        if (ShowMode || RunningCount > 0)
        {
            return;
        }

        var rows = SelectedRowsInListOrder();
        if (rows.Count == 0)
        {
            return;
        }

        var ids = rows.Select(row => row.Cue.Id).Reverse().ToArray();
        if (!await ConfirmDeleteIfNeededAsync(rows))
        {
            return;
        }

        var live = _service.ReadLiveState();
        if (ShowMode || live is null || live.Running.Length > 0)
        {
            return;
        }

        foreach (var id in ids)
        {
            _service.TryRun(core => core.DeleteCue(id));
        }

        SelectedCue = null;
        Refresh();
    }

    private bool CanMoveSelected() => !ShowMode && HasSelection;

    private void MoveSelected(int delta)
    {
        if (ShowMode || delta == 0)
        {
            return;
        }

        var rows = SelectedRowsInListOrder();
        if (rows.Count == 0)
        {
            return;
        }

        // Moving a block keeps the rows together: the topmost cue moves first when going up,
        // the bottommost when going down.
        var ids = rows.Select(row => row.Cue.Id).ToList();
        if (delta > 0)
        {
            ids.Reverse();
        }

        foreach (var cueId in ids)
        {
            if (!_service.TryRun(core => core.MoveCue(cueId, delta)))
            {
                ReportFailure(
                    "Couldn’t move the cue: " + (_service.LastError ?? "unknown error"),
                    "INVALID_OPERATION");
                break;
            }
        }

        Refresh();
    }

    public void AddCue(KindDto kind)
    {
        if (ShowMode)
        {
            return;
        }

        var afterId = _selectedCue?.Cue.Id;
        if (!_service.TryRun(core => core.AddCue(kind, afterId), out var newId))
        {
            ReportFailure(
                "Couldn’t add the cue: " + (_service.LastError ?? "unknown error"),
                "INVALID_OPERATION");
            return;
        }

        Refresh();
        SelectCueById(newId);
    }

    private void AddControlCue(ControlActionDto action)
    {
        if (ShowMode)
        {
            return;
        }

        var afterId = _selectedCue?.Cue.Id;
        if (!_service.TryRun(core => core.AddControlCue(action, afterId), out var newId))
        {
            ReportFailure(
                "Couldn’t add the control cue: " + (_service.LastError ?? "unknown error"),
                "INVALID_OPERATION");
            return;
        }

        Refresh();
        SelectCueById(newId);
    }

    /// <summary>
    /// Adds a child cue to a Group and selects it. Blocked in Show Mode and while any cue is
    /// running; the inspector uses this instead of calling <c>Core.AddChild</c> directly so the
    /// cue list, selection and guards stay coherent.
    /// </summary>
    public bool AddChild(string parentId, KindDto kind)
    {
        if (ShowMode)
        {
            OutputError = "Exit Show Mode before adding cues.";
            return false;
        }

        if (RunningCount > 0)
        {
            OutputError = "Stop all cues before adding a child cue.";
            return false;
        }

        if (string.IsNullOrEmpty(parentId)
            || !_cueById.TryGetValue(parentId, out var parent)
            || !parent.IsGroup)
        {
            OutputError = "Choose a Group cue for the new child.";
            return false;
        }

        if (!_service.TryRun(core => core.AddChild(parentId, kind), out var newId)
            || string.IsNullOrEmpty(newId))
        {
            ReportFailure(
                "Couldn’t add the child cue: " + (_service.LastError ?? "unknown error"),
                "INVALID_OPERATION");
            return false;
        }

        _collapsedGroupIds.Remove(parentId);
        Refresh();
        SelectCueById(newId);
        return true;
    }

    /// <summary>Applies one coherent inspector edit and refreshes on return.</summary>
    public bool UpdateCue(CueDto dto)
    {
        if (ShowMode)
        {
            return false;
        }

        if (!_service.TryUpdateCue(dto, out var accepted))
        {
            ReportFailure(
                "Couldn’t update the cue: " + (_service.LastError ?? "unknown error"),
                "INVALID_OPERATION");
            return false;
        }

        if (!accepted)
        {
            var previous = _snapshot.Cues.FirstOrDefault(cue => cue.Id == dto.Id);
            OutputError = previous is not null && previous.Number != dto.Number.Trim()
                ? "That cue number is already in use."
                : "The cue could not be updated.";
        }

        Refresh();
        return accepted;
    }

    public void SetTitle(string title)
    {
        if (ShowMode)
        {
            return;
        }

        _service.TryRun(core => core.SetTitle(title ?? string.Empty));
        Refresh();
    }

    // MARK: - Bulk actions (selection and batch fade cues)

    public void SelectAllCues()
    {
        var ids = _snapshot.Cues.Select(c => c.Id).ToArray();
        SelectCueIds(ids);
    }

    public void SelectCuesByKind(KindDto kind)
    {
        var ids = _snapshot.Cues
            .Where(c => c.Kind == kind)
            .Select(c => c.Id)
            .ToArray();
        SelectCueIds(ids);
    }

    private void SelectCueIds(IReadOnlyList<string> ids)
    {
        if (ids.Count == 0)
        {
            ReplaceSelection(Array.Empty<CueRowViewModel>());
            _selectedCue = null;
            OnPropertyChanged(nameof(SelectedCue));
            OnPropertyChanged(nameof(HasSelection));
            return;
        }

        var expandedAny = false;
        foreach (var id in ids)
        {
            if (EnsureAncestorsExpanded(id))
            {
                expandedAny = true;
            }
        }

        if (expandedAny)
        {
            Refresh();
        }

        var idSet = new HashSet<string>(ids, StringComparer.Ordinal);
        var rows = Rows.Where(row => idSet.Contains(row.Cue.Id)).ToList();
        ReplaceSelection(rows);
        _selectedCue = rows.FirstOrDefault();
        OnPropertyChanged(nameof(SelectedCue));
        OnPropertyChanged(nameof(HasSelection));
        Editor.Load(_selectedCue?.Cue, ShowMode);
    }

    internal int AddFadeCuesForAudio(IReadOnlyList<string> audioCueIds, BulkFadeOptions options)
    {
        if (ShowMode || audioCueIds.Count == 0)
        {
            return 0;
        }

        var targetSet = new HashSet<string>(audioCueIds, StringComparer.Ordinal);
        // Process in reverse show order so inserting a Fade cue immediately after an Audio cue
        // never shifts the position of earlier Audio cues.
        var orderedTargets = _snapshot.Cues
            .Where(c => c.Kind == KindDto.Audio && targetSet.Contains(c.Id))
            .Reverse()
            .ToList();

        if (orderedTargets.Count == 0)
        {
            return 0;
        }

        var createdIds = new List<string>(orderedTargets.Count);
        foreach (var audio in orderedTargets)
        {
            if (!string.IsNullOrEmpty(audio.ParentId))
            {
                _collapsedGroupIds.Remove(audio.ParentId);
            }

            if (!_service.TryRun(core => core.AddCue(KindDto.Fade, audio.Id), out var fadeId)
                || string.IsNullOrEmpty(fadeId))
            {
                continue;
            }

            var fadeName = string.IsNullOrWhiteSpace(options.NamePrefix)
                ? audio.Name
                : $"{options.NamePrefix.Trim()} — {audio.Name}";

            if (_service.TryRun(core => core.Snapshot(), out var snap))
            {
                var created = snap.Cues.FirstOrDefault(c => c.Id == fadeId);
                if (created is not null)
                {
                    var updated = created with
                    {
                        Name = fadeName,
                        TargetCueId = audio.Id,
                        DurationSecs = Math.Max(0.0, options.DurationSecs),
                        FadeToDb = options.FadeToDb,
                        Curve = options.Curve,
                        Relative = options.Relative,
                        StopTargetWhenDone = options.StopTargetWhenDone,
                        PreWaitSecs = Math.Max(0.0, options.PreWaitSecs),
                        PostWaitSecs = Math.Max(0.0, options.PostWaitSecs),
                        ContinueMode = options.ContinueMode,
                    };
                    _service.TryRun(core => core.UpdateCue(updated));
                }
            }

            createdIds.Add(fadeId);
        }

        Refresh();
        if (createdIds.Count > 0)
        {
            createdIds.Reverse();
            SelectCueIds(createdIds);
        }

        return createdIds.Count;
    }

    // MARK: - Direct cue actions (row context menus and keyboard agent)

    public void SelectCue(string cueId) => SelectCueById(cueId);

    public void SetStandby(string cueId)
    {
        if (!_cueById.ContainsKey(cueId))
        {
            return;
        }

        _service.TryRun(core => core.SetPlayhead(cueId));
        Refresh();
    }

    public void StartCue(string cueId)
    {
        if (!_cueById.TryGetValue(cueId, out var cue)
            || !Armed(cue)
            || cue.Broken
            || IsPanicking)
        {
            return;
        }

        _service.TryRun(core => core.StartCue(cueId));
        Refresh();
    }

    public void StopCue(string cueId)
    {
        _service.TryRun(core => core.StopCue(cueId));
        Refresh();
    }

    public void PauseCue(string cueId)
    {
        _service.TryRun(core => core.PauseCue(cueId));
        Refresh();
    }

    public void ResumeCue(string cueId)
    {
        _service.TryRun(core => core.ResumeCue(cueId));
        Refresh();
    }

    public void TogglePauseCue(string cueId)
    {
        if (!_runningById.TryGetValue(cueId, out var running))
        {
            return;
        }

        _service.TryRun(core =>
        {
            if (running.Paused)
            {
                core.ResumeCue(cueId);
            }
            else
            {
                core.PauseCue(cueId);
            }
        });
        Refresh();
    }

    public void PanicCue(string cueId)
    {
        _service.TryRun(core => core.PanicCue(cueId));
        Refresh();
    }

    public void PreviewCue(string cueId)
    {
        if (!_cueById.TryGetValue(cueId, out var cue)
            || !Armed(cue)
            || cue.Broken
            || IsPanicking)
        {
            return;
        }

        _service.TryRun(core => core.Preview(cueId));
        Refresh();
    }

    public void AuditionCue(string cueId)
    {
        if (!_cueById.TryGetValue(cueId, out var cue)
            || cue.Kind != KindDto.Audio
            || !Armed(cue)
            || cue.Broken
            || IsPanicking)
        {
            return;
        }

        if (_runningById.TryGetValue(cueId, out var running) && running.Audition)
        {
            _service.TryRun(core => core.StopCue(cueId));
        }
        else
        {
            _service.TryRun(core => core.AuditionCue(cueId));
        }

        Refresh();
    }

    public void LoadCue(string cueId)
    {
        _service.TryRun(core => core.LoadCue(cueId, 0));
        Refresh();
    }

    public void ResetCue(string cueId)
    {
        _service.TryRun(core => core.ResetCue(cueId));
        Refresh();
    }

    public void GotoCue(string cueId)
    {
        _service.TryRun(core => core.GotoCue(cueId));
        Refresh();
    }

    public async void DeleteCue(string cueId)
    {
        if (ShowMode || RunningCount > 0)
        {
            return;
        }

        var row = Cues.FirstOrDefault(r => string.Equals(r.Cue.Id, cueId, StringComparison.Ordinal));
        if (row is not null && !await ConfirmDeleteIfNeededAsync(new[] { row }))
        {
            return;
        }

        var live = _service.ReadLiveState();
        if (ShowMode || live is null || live.Running.Length > 0)
        {
            return;
        }

        _service.TryRun(core => core.DeleteCue(cueId));
        if (string.Equals(_selectedCue?.Cue.Id, cueId, StringComparison.Ordinal))
        {
            SelectedCue = null;
        }

        Refresh();
    }

    public void MoveCue(string cueId, int delta)
    {
        if (ShowMode)
        {
            return;
        }

        _service.TryRun(core => core.MoveCue(cueId, delta));
        Refresh();
    }

    /// <summary>
    /// Reorders a cue within its current container. The target is the cue the source should be
    /// placed before; null moves the source to the end of its container. Returns true when the
    /// order changed.
    ///
    /// This legacy path uses <c>Core.MoveCue(cueId, delta)</c> nudges. Reparenting is rejected
    /// here and performed by <see cref="MoveCues"/> through <c>Core.MoveCues</c>. Show Mode and
    /// any running cue block reordering.
    /// </summary>
    public bool ReorderCue(string sourceId, string? targetId, bool asChild = false)
    {
        if (ShowMode)
        {
            OutputError = "Exit Show Mode before reordering cues.";
            return false;
        }

        if (RunningCount > 0)
        {
            OutputError = "Stop all cues before reordering the cue list.";
            return false;
        }

        if (string.IsNullOrEmpty(sourceId)
            || !_cueById.TryGetValue(sourceId, out var source)
            || string.Equals(sourceId, targetId, StringComparison.Ordinal))
        {
            return false;
        }

        if (asChild)
        {
            if (string.IsNullOrEmpty(targetId)
                || !_cueById.TryGetValue(targetId, out var parent)
                || !parent.IsGroup)
            {
                OutputError = "Drop a cue on a Group to add it to that group.";
                return false;
            }

            if (!string.Equals(source.ParentId, parent.Id, StringComparison.Ordinal))
            {
                // This step-wise path only reorders; MoveCues performs the reparent in one
                // engine edit. Duplicating here would lose IDs, triggers and undo history.
                OutputError =
                    "Use the drag-and-drop move to reparent a cue; this command only reorders within one container.";
                return false;
            }

            // Already a child: dropping on the group appends it.
            targetId = null;
        }

        var siblings = SiblingsOf(source);
        var sourceIndex = siblings.FindIndex(cue => cue.Id == sourceId);
        if (sourceIndex < 0)
        {
            return false;
        }

        int desiredIndex;
        if (string.IsNullOrEmpty(targetId))
        {
            desiredIndex = siblings.Count - 1;
        }
        else
        {
            if (!_cueById.TryGetValue(targetId, out var target)
                || !string.Equals(source.ParentId, target.ParentId, StringComparison.Ordinal))
            {
                OutputError =
                    "Use the drag-and-drop move to reparent a cue; this command only reorders within one container.";
                return false;
            }

            var targetIndex = siblings.FindIndex(cue => cue.Id == targetId);
            if (targetIndex < 0)
            {
                return false;
            }

            // Insert before the drop target. When dragging down, the target has already
            // shifted by one after the source is lifted out.
            desiredIndex = sourceIndex < targetIndex ? targetIndex - 1 : targetIndex;
        }

        if (desiredIndex == sourceIndex)
        {
            return false;
        }

        var step = desiredIndex > sourceIndex ? 1 : -1;
        var moved = false;
        var current = sourceIndex;
        while (current != desiredIndex)
        {
            if (!_service.TryRun(core => core.MoveCue(sourceId, step)))
            {
                ReportFailure(
                    "Couldn’t reorder the cue: " + (_service.LastError ?? "unknown error"),
                    "INVALID_OPERATION");
                break;
            }

            current += step;
            moved = true;
        }

        Refresh();
        SelectCueById(sourceId);
        return moved;
    }

    /// <summary>
    /// Moves one or more cues through <c>Core.MoveCues</c>, which performs the whole move as a
    /// single undo step. <paramref name="parentId"/> is the destination container (null for the
    /// root list); <paramref name="beforeId"/> inserts the block before that cue and null appends
    /// to the container. Group rows receive children; dropping on another row inserts before it
    /// in that row's parent.
    /// </summary>
    public bool MoveCues(string[] cueIds, string? parentId, string? beforeId)
    {
        if (ShowMode)
        {
            OutputError = "Exit Show Mode before moving cues.";
            return false;
        }

        if (RunningCount > 0)
        {
            OutputError = "Stop all cues before moving the cue list.";
            return false;
        }

        var moved = cueIds
            .Where(id => !string.IsNullOrEmpty(id))
            .Distinct(StringComparer.Ordinal)
            .Where(id => _cueById.ContainsKey(id))
            .ToArray();
        if (moved.Length == 0)
        {
            return false;
        }

        var destination = string.IsNullOrEmpty(parentId) ? null : parentId;
        if (destination is not null)
        {
            if (!_cueById.TryGetValue(destination, out var parent) || !parent.IsGroup)
            {
                OutputError = "Drop a cue on a Group to make it a child of that group.";
                return false;
            }

            foreach (var id in moved)
            {
                if (IsSelfOrDescendant(destination, _cueById[id]))
                {
                    OutputError = "A group cannot be moved inside itself.";
                    return false;
                }
            }
        }

        var before = string.IsNullOrEmpty(beforeId) ? null : beforeId;
        if (before is not null
            && (moved.Contains(before, StringComparer.Ordinal)
                || !_cueById.TryGetValue(before, out var beforeCue)
                || !string.Equals(beforeCue.ParentId, destination, StringComparison.Ordinal)))
        {
            // Dropping a block before one of its own rows, or before a row in another
            // container, degrades to "append to the destination".
            before = null;
        }

        ulong changed = 0;
        if (!_service.TryRun(core =>
            {
                changed = core.MoveCues(moved, destination, before);
            }))
        {
            ReportFailure(
                "Couldn’t move the selected cues: " + (_service.LastError ?? "unknown error"),
                "INVALID_OPERATION");
            return false;
        }

        if (changed == 0)
        {
            return false;
        }

        if (destination is not null)
        {
            _collapsedGroupIds.Remove(destination);
        }

        // ApplySnapshot restores the selection by id, so the moved block stays selected.
        Refresh();
        return true;
    }

    // MARK: - Group collapse and management

    public bool IsGroupCollapsed(string groupId) => _collapsedGroupIds.Contains(groupId);

    public int GroupChildCount(string groupId) =>
        _childrenByParent.TryGetValue(groupId, out var children) ? children.Count : 0;

    public void ToggleGroupExpanded(string groupId)
    {
        if (string.IsNullOrEmpty(groupId)
            || !_cueById.TryGetValue(groupId, out var cue)
            || !cue.IsGroup)
        {
            return;
        }

        if (!_collapsedGroupIds.Add(groupId))
        {
            _collapsedGroupIds.Remove(groupId);
        }

        ApplySnapshot(_snapshot);
    }

    public void ExpandAllGroups()
    {
        if (_collapsedGroupIds.Count == 0)
        {
            return;
        }

        _collapsedGroupIds.Clear();
        ApplySnapshot(_snapshot);
    }

    public void CollapseAllGroups()
    {
        var changed = false;
        foreach (var cue in _snapshot.Cues)
        {
            if (cue.IsGroup && _collapsedGroupIds.Add(cue.Id))
            {
                changed = true;
            }
        }

        if (changed)
        {
            ApplySnapshot(_snapshot);
        }
    }

    /// <summary>
    /// Creates a new Group cue. When cues are selected (matching QLab's Cmd+0 behavior),
    /// they are moved into the new group at the position of the first selected cue.
    /// </summary>
    public void GroupSelectedCues()
    {
        if (ShowMode)
        {
            OutputError = "Exit Show Mode before adding cues.";
            return;
        }

        if (RunningCount > 0)
        {
            OutputError = "Stop all cues before grouping cues.";
            return;
        }

        var selectedIds = SelectedRowsInListOrder()
            .Select(row => row.Cue.Id)
            .ToArray();

        if (selectedIds.Length == 0)
        {
            AddCue(KindDto.Group);
            return;
        }

        // Only wrap top-most selected cues so moving a parent doesn't conflict with its selected child.
        var selectedSet = new HashSet<string>(selectedIds, StringComparer.Ordinal);
        var topLevel = selectedIds
            .Where(id => !HasAncestorInSet(id, selectedSet))
            .ToArray();
        if (topLevel.Length == 0 || !_cueById.TryGetValue(topLevel[0], out var anchor))
        {
            AddCue(KindDto.Group);
            return;
        }

        var targetParent = anchor.ParentId;
        var insertBefore = anchor.Id;

        string? groupId = null;
        if (!_service.TryRun(core =>
            {
                groupId = core.AddCue(KindDto.Group, insertBefore);
            }) || string.IsNullOrEmpty(groupId))
        {
            ReportFailure(
                "Couldn’t create the group cue: " + (_service.LastError ?? "unknown error"),
                "INVALID_OPERATION");
            return;
        }

        // AddCue inserts after insertBefore; move the group before anchor and move the selected cues into it.
        if (!_service.TryRun(core =>
            {
                core.MoveCues(new[] { groupId }, targetParent, insertBefore);
                core.MoveCues(topLevel, groupId, null);
            }))
        {
            ReportFailure(
                "Couldn’t move cues into the new group: " + (_service.LastError ?? "unknown error"),
                "INVALID_OPERATION");
        }

        _collapsedGroupIds.Remove(groupId);
        Refresh();
        SelectCueById(groupId);
    }

    /// <summary>Moves a group's direct children to its parent and deletes the group.</summary>
    public void UngroupCue(string groupId)
    {
        if (ShowMode)
        {
            OutputError = "Exit Show Mode before editing groups.";
            return;
        }

        if (RunningCount > 0)
        {
            OutputError = "Stop all cues before ungrouping.";
            return;
        }

        if (!_cueById.TryGetValue(groupId, out var group) || !group.IsGroup)
        {
            return;
        }

        var children = _childrenByParent.TryGetValue(groupId, out var list)
            ? list.Select(c => c.Id).ToArray()
            : Array.Empty<string>();

        if (!_service.TryRun(core =>
            {
                if (children.Length > 0)
                {
                    core.MoveCues(children, group.ParentId, group.Id);
                }

                core.DeleteCue(group.Id);
            }))
        {
            ReportFailure(
                "Couldn’t ungroup: " + (_service.LastError ?? "unknown error"),
                "INVALID_OPERATION");
            return;
        }

        _collapsedGroupIds.Remove(groupId);
        Refresh();
        if (children.Length > 0)
        {
            SelectCueById(children[0]);
        }
    }

    /// <summary>Moves the given child cues out one level to their parent group's parent.</summary>
    public bool MoveOutOfGroup(string[] cueIds)
    {
        if (ShowMode || RunningCount > 0 || cueIds.Length == 0)
        {
            return false;
        }

        var movedAny = false;
        foreach (var group in cueIds
                     .Where(id => _cueById.TryGetValue(id, out var cue) && !string.IsNullOrEmpty(cue.ParentId))
                     .GroupBy(id => _cueById[id].ParentId!, StringComparer.Ordinal))
        {
            if (!_cueById.TryGetValue(group.Key, out var parent))
            {
                continue;
            }

            var grandparent = parent.ParentId;
            var parentSiblings = SiblingsOf(parent);
            var parentIndex = parentSiblings.FindIndex(c => string.Equals(c.Id, parent.Id, StringComparison.Ordinal));
            var beforeId = parentIndex >= 0 && parentIndex + 1 < parentSiblings.Count
                ? parentSiblings[parentIndex + 1].Id
                : null;

            if (MoveCues(group.ToArray(), grandparent, beforeId))
            {
                movedAny = true;
            }
        }

        return movedAny;
    }

    private bool HasCollapsedAncestor(CueDto cue)
    {
        if (_collapsedGroupIds.Count == 0)
        {
            return false;
        }

        var parentId = cue.ParentId;
        for (var depth = 0; depth < 256 && !string.IsNullOrEmpty(parentId); depth++)
        {
            if (_collapsedGroupIds.Contains(parentId))
            {
                return true;
            }

            parentId = _cueById.TryGetValue(parentId, out var parent) ? parent.ParentId : null;
        }

        return false;
    }

    private bool EnsureAncestorsExpanded(string cueId)
    {
        if (_collapsedGroupIds.Count == 0 || !_cueById.TryGetValue(cueId, out var cue))
        {
            return false;
        }

        var expanded = false;
        var parentId = cue.ParentId;
        for (var depth = 0; depth < 256 && !string.IsNullOrEmpty(parentId); depth++)
        {
            if (_collapsedGroupIds.Remove(parentId))
            {
                expanded = true;
            }

            parentId = _cueById.TryGetValue(parentId, out var parent) ? parent.ParentId : null;
        }

        return expanded;
    }

    private bool HasAncestorInSet(string cueId, HashSet<string> ids)
    {
        var parentId = _cueById.TryGetValue(cueId, out var cue) ? cue.ParentId : null;
        for (var depth = 0; depth < 256 && !string.IsNullOrEmpty(parentId); depth++)
        {
            if (ids.Contains(parentId))
            {
                return true;
            }

            parentId = _cueById.TryGetValue(parentId, out var parent) ? parent.ParentId : null;
        }

        return false;
    }

    /// <summary>True when <paramref name="candidateId"/> is <paramref name="ancestor"/> or lies inside it.</summary>
    internal bool IsSelfOrDescendant(string candidateId, CueDto ancestor)
    {
        string? current = candidateId;
        for (var depth = 0; depth < 256 && !string.IsNullOrEmpty(current); depth++)
        {
            if (string.Equals(current, ancestor.Id, StringComparison.Ordinal))
            {
                return true;
            }

            current = _cueById.TryGetValue(current, out var cue) ? cue.ParentId : null;
        }

        return false;
    }

    internal bool CanMoveIntoGroup(string[] cueIds, string groupId)
    {
        if (!_cueById.TryGetValue(groupId, out var parent) || !parent.IsGroup)
        {
            return false;
        }

        foreach (var id in cueIds)
        {
            if (_cueById.TryGetValue(id, out var cue) && IsSelfOrDescendant(groupId, cue))
            {
                return false;
            }
        }

        return true;
    }

    private List<CueDto> SiblingsOf(CueDto cue)
    {
        if (cue.ParentId is { } parentId
            && _childrenByParent.TryGetValue(parentId, out var children))
        {
            return children;
        }

        return _snapshot.Cues
            .Where(candidate => candidate.ParentId is null)
            .ToList();
    }

    public void DuplicateCue(string? cueId = null)
    {
        if (ShowMode)
        {
            return;
        }

        var id = cueId ?? _selectedCue?.Cue.Id;
        if (string.IsNullOrEmpty(id))
        {
            return;
        }

        if (!_service.TryRun(core => core.DuplicateCue(id), out var newId)
            || string.IsNullOrEmpty(newId))
        {
            return;
        }

        Refresh();
        SelectCueById(newId);
    }

    public void LoadSelectedCue()
    {
        var cue = _selectedCue?.Cue;
        if (cue is null)
        {
            return;
        }

        _service.TryRun(core => core.SetPlayhead(cue.Id));
        _service.TryRun(core => core.LoadCue(cue.Id, 0));
        Refresh();
    }

    // MARK: - Show settings (settings view)

    /// <summary>
    /// Sets the MIDI input switch. Safe no-op when no platform MIDI input service exists;
    /// the preference is still persisted and exposed.
    /// </summary>
    public void SetMidiInputEnabled(bool enabled)
    {
        try
        {
            MidiInputEnabled = enabled;
        }
        catch (Exception)
        {
            // See MidiInputEnabled: settings toggles must never crash the Settings view.
        }
    }

    /// <summary>
    /// Sets or clears the audition output device (null = use each Audio cue's own output).
    /// </summary>
    public void SetAuditionDevice(string? device)
    {
        _service.TryRun(core => core.SetAuditionDevice(string.IsNullOrWhiteSpace(device) ? null : device));
        Refresh();
    }

    /// <summary>
    /// Re-enumerates Windows audio/MIDI endpoints and reports them so broken-cue flags refresh.
    /// Safe when the platform sink has not been attached yet.
    /// </summary>
    public void RefreshDevices()
    {
        if (!_service.RefreshDevices())
        {
            _outputSink?.ReportDevices();
        }

        RefreshDeviceLists();
        Refresh();
    }

    private void RefreshDeviceLists()
    {
        try
        {
            var audio = DeviceRegistry.AudioDevices();
            AudioDevices = audio
                .Select(device => device.Name)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            AudioDeviceIds = audio.Select(device => device.Id).ToArray();
        }
        catch (Exception)
        {
            AudioDevices = Array.Empty<string>();
            AudioDeviceIds = Array.Empty<string>();
        }

        try
        {
            MidiDestinations = DeviceRegistry.MidiDestinations()
                .Select(destination => destination.Name)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception)
        {
            MidiDestinations = Array.Empty<string>();
        }

        OnPropertyChanged(
            nameof(AudioDevices),
            nameof(AudioDeviceIds),
            nameof(DeviceChoices),
            nameof(MidiDestinations));
    }

    /// <summary>
    /// Configures the platform OSC sender's view of fineQ's own listener. This is the guarded
    /// helper used by Settings and by <see cref="SyncOutputConfiguration"/>; it is safe before
    /// the sink is attached (it becomes a no-op).
    /// </summary>
    public void ConfigureOscListener(bool enabled, int port)
    {
        var safePort = port <= 0 ? 53001 : Math.Min(port, ushort.MaxValue);
        if (_service.ConfigureOscListener(enabled, (ushort)safePort))
        {
            return;
        }

        _outputSink?.ConfigureOscListener(enabled, (ushort)safePort);
    }

    private void SyncOutputConfiguration()
    {
        ConfigureOscListener(_snapshot.OscEnabled, _snapshot.OscListenPort);
    }

    private void OnSettingsPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(WorkspaceSettings.MidiInputEnabled))
        {
            return;
        }

        OnPropertyChanged(nameof(MidiInputEnabled));
        MidiInputEnabledChanged?.Invoke(this, Settings.MidiInputEnabled);
    }

    public void SetOscEnabled(bool enabled)
    {
        _service.TryRun(core => core.SetOscEnabled(enabled));
        Refresh();
        ConfigureOscListener(enabled, _snapshot.OscListenPort);
    }

    public void SetOscListenPort(ushort port)
    {
        var listenPort = port == 0 ? (ushort)53001 : port;
        _service.TryRun(core => core.SetOscListenPort(listenPort));
        Refresh();
        ConfigureOscListener(_snapshot.OscEnabled, listenPort);
    }

    public void SetMinGoInterval(double seconds)
    {
        _service.TryRun(core => core.SetMinGoInterval(Math.Max(0, seconds)));
        Refresh();
    }

    public void SetRequireKeyUpBeforeRearm(bool required)
    {
        _service.TryRun(core => core.SetRequireKeyUpBeforeRearm(required));
        Refresh();
    }

    public void SetPanicDuration(double seconds)
    {
        _service.TryRun(core => core.SetPanicDuration(Math.Max(0, seconds)));
        Refresh();
    }

    public void SetAutoNumberNewCues(bool enabled)
    {
        _service.TryRun(core => core.SetAutoNumberNewCues(enabled));
        Refresh();
    }

    public void SetAutoLoadNewCues(bool enabled)
    {
        _service.TryRun(core => core.SetAutoLoadNewCues(enabled));
        Refresh();
    }

    public void SetLockPlayheadToSelection(bool locked)
    {
        _service.TryRun(core => core.SetLockPlayheadToSelection(locked));
        Refresh();
    }

    /// <summary>The keyboard agent releases GO to re-arm double-GO protection.</summary>
    public void RearmGo() => _service.TryRun(core => core.RearmGo());

    /// <summary>
    /// Keyboard GO with the stale-display guard: fires only while <paramref name="cueId"/> is
    /// still the standby cue. Returns true when the GO fired.
    /// </summary>
    public bool KeyGo(string? cueId)
    {
        if (string.IsNullOrEmpty(cueId) || IsPanicking || _snapshot.EngineFaulted)
        {
            return false;
        }

        var fired = _service.TryRun(core => core.KeyGoIfOnStandby(cueId), out var result) && result;
        Refresh();
        return fired;
    }

    public void ToggleFlag(string? cueId = null)
    {
        if (ShowMode)
        {
            return;
        }

        var cue = ResolveCue(cueId);
        if (cue is not null)
        {
            UpdateCue(cue with { Flagged = !cue.Flagged });
        }
    }

    public void CycleContinueMode(string? cueId = null)
    {
        if (ShowMode)
        {
            return;
        }

        var cue = ResolveCue(cueId);
        if (cue is null)
        {
            return;
        }

        var next = cue.ContinueMode switch
        {
            ContinueDto.DoNotContinue => ContinueDto.AutoContinue,
            ContinueDto.AutoContinue => ContinueDto.AutoFollow,
            _ => ContinueDto.DoNotContinue,
        };
        UpdateCue(cue with { ContinueMode = next });
    }

    public void PlayheadNextSequence()
    {
        _service.TryRun(core => core.PlayheadNextSequence());
        Refresh();
        if (_snapshot.LockPlayheadToSelection)
        {
            SelectCueById(_snapshot.Playhead);
        }
    }

    public void PlayheadPreviousSequence()
    {
        _service.TryRun(core => core.PlayheadPrevSequence());
        Refresh();
        if (_snapshot.LockPlayheadToSelection)
        {
            SelectCueById(_snapshot.Playhead);
        }
    }

    public void SelectPlayhead() => SelectCueById(_snapshot.Playhead);

    private CueDto? ResolveCue(string? cueId)
    {
        if (!string.IsNullOrEmpty(cueId) && _cueById.TryGetValue(cueId, out var target))
        {
            return target;
        }

        return _selectedCue?.Cue;
    }

    // MARK: - Command wiring

    private void InitializeCommands()
    {
        GoCommand = Track(new RelayCommand(Go, CanGo));
        PanicCommand = Track(new RelayCommand(Panic, CanPanic));
        StopAllCommand = Track(new RelayCommand(StopAll));
        PauseAllCommand = Track(new RelayCommand(PauseAll));
        ResumeAllCommand = Track(new RelayCommand(ResumeAll));
        ResetAllCommand = Track(new RelayCommand(ResetAll));
        PreviewCommand = Track(new RelayCommand(Preview, CanPreview));
        AuditionCommand = Track(new RelayCommand(Audition, CanAudition));
        StartSelectedCommand = Track(new RelayCommand(StartSelected, CanStartSelected));
        PauseSelectedCommand = Track(new RelayCommand(PauseSelected, CanPauseSelected));
        StopSelectedCommand = Track(new RelayCommand(StopSelected, CanStopSelected));
        SetStandbyCommand = Track(new RelayCommand(SetStandby, () => HasSelection));
        EditSelectedCommand = Track(new RelayCommand(
            EditSelected,
            () => !ShowMode && SelectedCue is not null));
        DeleteSelectedCommand = Track(new AsyncRelayCommand(DeleteSelected, CanDeleteSelected, ReportCommandError));
        MoveCueUpCommand = Track(new RelayCommand(
            () => MoveSelected(-1),
            CanMoveSelected));
        MoveCueDownCommand = Track(new RelayCommand(
            () => MoveSelected(1),
            CanMoveSelected));
        MoveCueToCommand = Track(new RelayCommand(
            parameter =>
            {
                if (parameter is CueMoveRequest request)
                {
                    ReorderCue(request.SourceId, request.TargetId, request.AsChild);
                }
            },
            _ => !ShowMode && RunningCount == 0));
        AddCueCommand = Track(new RelayCommand(
            parameter =>
            {
                if (CommandParameters.AsEnum<KindDto>(parameter) is { } kind)
                {
                    AddCue(kind);
                }
            },
            _ => !ShowMode));
        AddTransportCueCommand = Track(new RelayCommand(
            parameter =>
            {
                if (CommandParameters.AsEnum<ControlActionDto>(parameter) is { } action)
                {
                    AddControlCue(action);
                }
            },
            _ => !ShowMode));
        SaveCommand = Track(new AsyncRelayCommand(
            () => SaveAsync(), () => !ShowsWelcome && !_snapshot.EngineFaulted, onError: ReportCommandError));
        SaveAsCommand = Track(new AsyncRelayCommand(
            () => SaveAsync(saveAs: true), () => !ShowsWelcome && !_snapshot.EngineFaulted, onError: ReportCommandError));
        OpenCommand = Track(new AsyncRelayCommand(OpenAsync, onError: ReportCommandError));
        NewCommand = Track(new AsyncRelayCommand(
            async () =>
            {
                await NewShowAsync().ConfigureAwait(true);
            },
            onError: ReportCommandError));
        ShowSettingsCommand = Track(new RelayCommand(
            () => ShowSettingsRequested?.Invoke(this, EventArgs.Empty)));
        ShowWarningsCommand = Track(new RelayCommand(
            () => ShowWarningsRequested?.Invoke(this, EventArgs.Empty)));
        ToggleShowModeCommand = Track(new RelayCommand(() => ShowMode = !ShowMode));
        OpenRecentCommand = Track(new AsyncRelayCommand(
            OpenRecentFromParameterAsync,
            onError: ReportCommandError));
        DismissErrorCommand = Track(new RelayCommand(() => OutputError = null));
    }

    /// <summary>Recent-show menu items pass the show path as the command parameter.</summary>
    private async Task OpenRecentFromParameterAsync(object? parameter)
    {
        if (parameter is string path)
        {
            await OpenShowAsync(path).ConfigureAwait(true);
        }
    }

    private void ReportCommandError(Exception exception) =>
        OutputError = "The command could not be completed: " + exception.Message;

    private ICommand Track(RelayCommand command)
    {
        _commandStates.Add(command.RaiseCanExecuteChanged);
        return command;
    }

    private ICommand Track(AsyncRelayCommand command)
    {
        _commandStates.Add(command.RaiseCanExecuteChanged);
        return command;
    }

    private void RaiseCommandStates(bool force)
    {
        var key = BuildCommandStateKey();
        if (!force && string.Equals(key, _commandStateKey, StringComparison.Ordinal))
        {
            return;
        }

        _commandStateKey = key;
        foreach (var raise in _commandStates)
        {
            raise();
        }
    }

    private string BuildCommandStateKey()
    {
        var text = new StringBuilder(128);
        text.Append(SelectedCue?.Cue.Id)
            .Append('|').Append(SelectedCues.Count)
            .Append('|').Append(ShowMode)
            .Append('|').Append(IsPanicking)
            .Append('|').Append(_snapshot.Playhead)
            .Append('|').Append(_snapshot.EngineFaulted)
            .Append('|').Append(_snapshot.Cues.Length);

        if (_selectedCue is { } selected)
        {
            text.Append('|').Append(Armed(selected.Cue)).Append(selected.Cue.Broken);
        }

        foreach (var running in _runningById.Values.OrderBy(
                     value => value.CueId,
                     StringComparer.Ordinal))
        {
            text.Append('|')
                .Append(running.CueId)
                .Append(running.Paused ? '+' : '-')
                .Append(running.Audition ? 'a' : 'n');
        }

        return text.ToString();
    }

    private void ReplaceSelection(IReadOnlyList<CueRowViewModel> rows)
    {
        if (SelectedCues.Count == rows.Count)
        {
            var same = true;
            for (var index = 0; index < rows.Count; index++)
            {
                if (!ReferenceEquals(SelectedCues[index], rows[index]))
                {
                    same = false;
                    break;
                }
            }

            if (same)
            {
                return;
            }
        }

        SelectedCues.Clear();
        foreach (var row in rows)
        {
            SelectedCues.Add(row);
        }
    }

    /// <summary>
    /// The selection normalized to cue-list order. A selection that never reached the list
    /// (for example a keyboard action right after a refresh) falls back to the primary cue.
    /// </summary>
    private List<CueRowViewModel> SelectedRowsInListOrder()
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in SelectedCues)
        {
            ids.Add(row.Cue.Id);
        }

        if (ids.Count == 0 && _selectedCue is not null)
        {
            ids.Add(_selectedCue.Cue.Id);
        }

        var ordered = new List<CueRowViewModel>(ids.Count);
        foreach (var row in Cues)
        {
            if (ids.Contains(row.Cue.Id))
            {
                ordered.Add(row);
            }
        }

        return ordered;
    }

    public void SelectCueStep(int offset)
    {
        if (Cues.Count == 0)
        {
            return;
        }

        var currentId = _selectedCue?.Cue.Id ?? _snapshot.Playhead;
        var index = -1;
        for (var i = 0; i < Cues.Count; i++)
        {
            if (string.Equals(Cues[i].Cue.Id, currentId, StringComparison.Ordinal))
            {
                index = i;
                break;
            }
        }

        if (index < 0)
        {
            index = offset > 0 ? -1 : Cues.Count;
        }

        var next = Math.Clamp(index + offset, 0, Cues.Count - 1);
        SelectedCue = Cues[next];
    }

    public void MovePlayheadStep(bool forward)
    {
        if (!_service.TryRun(core =>
            {
                if (forward)
                {
                    core.PlayheadNext();
                }
                else
                {
                    core.PlayheadPrev();
                }
            }))
        {
            return;
        }

        Refresh();
        if (_snapshot.LockPlayheadToSelection && !string.IsNullOrEmpty(_snapshot.Playhead))
        {
            SelectCueById(_snapshot.Playhead);
        }
    }

    public void MovePlayheadSequence(bool forward)
    {
        if (!_service.TryRun(core =>
            {
                if (forward)
                {
                    core.PlayheadNextSequence();
                }
                else
                {
                    core.PlayheadPrevSequence();
                }
            }))
        {
            return;
        }

        Refresh();
        if (_snapshot.LockPlayheadToSelection && !string.IsNullOrEmpty(_snapshot.Playhead))
        {
            SelectCueById(_snapshot.Playhead);
        }
    }

    public bool SelectCueByNumber(string number)
    {
        var trimmed = (number ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return false;
        }

        var cue = _snapshot.Cues.FirstOrDefault(
            candidate => string.Equals(candidate.Number, trimmed, StringComparison.Ordinal));
        if (cue is null)
        {
            OutputError = $"No cue numbered {trimmed}.";
            return false;
        }

        SelectCueById(cue.Id);
        return true;
    }

    public bool MovePlayheadToNumber(string number)
    {
        var trimmed = (number ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return false;
        }

        var cue = _snapshot.Cues.FirstOrDefault(
            candidate => string.Equals(candidate.Number, trimmed, StringComparison.Ordinal));
        if (cue is null)
        {
            OutputError = $"No cue numbered {trimmed}.";
            return false;
        }

        _service.TryRun(core => core.SetPlayhead(cue.Id));
        Refresh();
        SelectCueById(cue.Id);
        return true;
    }

    public void Undo()
    {
        if (ShowMode)
        {
            return;
        }

        var undone = false;
        if (_service.TryRun(core => undone = core.Undo()) && undone)
        {
            Refresh();
        }
    }

    public void Redo()
    {
        if (ShowMode)
        {
            return;
        }

        var redone = false;
        if (_service.TryRun(core => redone = core.Redo()) && redone)
        {
            Refresh();
        }
    }

    /// <summary>QLab displays unnamed Fade cues as <c>fade &lt;target name&gt;</c>.</summary>
    internal string? AutoFadeName(CueDto cue)
    {
        if (cue.Kind != KindDto.Fade)
        {
            return null;
        }

        var targetId = _snapshot.TargetOverrides.TryGetValue(cue.Id, out var overridden)
            ? overridden
            : cue.TargetCueId;
        if (string.IsNullOrEmpty(targetId) || !_cueById.TryGetValue(targetId, out var target))
        {
            return null;
        }

        var targetName = string.IsNullOrEmpty(target.Name) ? "Untitled cue" : target.Name;
        return $"fade {targetName}";
    }

    internal string DisplayName(CueDto cue) =>
        string.IsNullOrEmpty(cue.Name) ? (AutoFadeName(cue) ?? "Untitled cue") : cue.Name;

    /// <summary>First audio cue contained in <paramref name="targetId"/> (inclusive).</summary>
    internal CueDto? FirstAudioDescendant(string? targetId)
    {
        if (string.IsNullOrEmpty(targetId) || !_cueById.TryGetValue(targetId, out var target))
        {
            return null;
        }

        if (target.Kind == KindDto.Audio)
        {
            return target;
        }

        foreach (var child in _snapshot.Cues)
        {
            if (string.Equals(child.ParentId, targetId, StringComparison.Ordinal))
            {
                var found = FirstAudioDescendant(child.Id);
                if (found is not null)
                {
                    return found;
                }
            }
        }

        return null;
    }

    internal void SelectCueById(string? cueId)
    {
        if (string.IsNullOrEmpty(cueId))
        {
            return;
        }

        if (EnsureAncestorsExpanded(cueId))
        {
            ApplySnapshot(_snapshot);
        }

        var row = Cues.FirstOrDefault(
            candidate => string.Equals(candidate.Cue.Id, cueId, StringComparison.Ordinal));
        if (row is not null)
        {
            SelectedCue = row;
        }
    }

    // MARK: - Lifetime

    private void EnsureUi(Action action)
    {
        if (_disposed)
        {
            return;
        }

        if (_dispatcher.HasThreadAccess)
        {
            action();
            return;
        }

        // TryEnqueue returns false while the queue is shutting down; nothing to do then.
        _dispatcher.TryEnqueue(action);
    }

    private void OnOutputSinkError(string cueId, string message)
    {
        EnsureUi(() =>
        {
            if (!string.IsNullOrEmpty(cueId)
                && _cueById.TryGetValue(cueId, out var cue)
                && !string.IsNullOrEmpty(cue.Number))
            {
                OutputError = $"Cue {cue.Number}: {message}";
            }
            else
            {
                OutputError = message;
            }
        });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopPolling();

        if (_outputSink is not null)
        {
            _outputSink.OutputError -= OnOutputSinkError;
            _outputSink = null;
        }

        Settings.PropertyChanged -= OnSettingsPropertyChanged;

        if (_ownsService)
        {
            _service.Dispose();
        }
    }
}

/// <summary>Configuration applied when creating Fade cues in bulk after Audio cues.</summary>
internal sealed record BulkFadeOptions(
    double DurationSecs,
    float FadeToDb,
    CurveDto Curve,
    bool Relative,
    bool StopTargetWhenDone,
    double PreWaitSecs,
    double PostWaitSecs,
    ContinueDto ContinueMode,
    string NamePrefix);
