using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FineQ.Windows.ViewModels;
using uniffi.fineq_ffi;

namespace FineQ.Windows.Views;

/// <summary>
/// Cue list: read-only grid bound to <c>Cues</c>, with extended multi-selection, cue-row drag
/// reorder/reparent, the row context menu, duration progress fills, file drag/drop and
/// double-click editing. All show state lives in the inherited
/// <see cref="WorkspaceViewModel"/>; this view only translates pointer/file gestures into its
/// commands and import/move entry points.
/// </summary>
/// <remarks>
/// The grid owns the pointer selection, so <see cref="OnSelectionChanged"/> forwards it to
/// <see cref="WorkspaceViewModel.SetSelection"/>; the view model keeps <c>SelectedCue</c> as the
/// primary (inspector and single-target commands) and <c>SelectedCues</c> as the full set.
/// Programmatic selection changes flow back through the workspace events so the grid and the
/// view model never disagree.
///
/// No operator key bindings are added here. Unhandled keys bubble to MainWindow, which matches
/// them through <c>Services.KeyboardBindings</c> and executes view-model commands; the DataGrid
/// keeps its standard navigation. Hard-coding GO/Panic/etc. here would bypass remapping.
/// </remarks>
public partial class CueListView : UserControl
{
    /// <summary>Private drag format for cue rows; file drops keep <see cref="DataFormats.FileDrop"/>.</summary>
    internal const string CueRowDataFormat = "FineQ.CueRow";

    private const int MaxTreeDepth = 256;
    private const int DurationTickMilliseconds = 100;

    private readonly HashSet<CueDurationBar> _durationBars = new();
    private readonly DispatcherTimer _durationTimer;

    private WorkspaceViewModel? _subscribedWorkspace;
    private CueRowViewModel? _dragCandidate;
    private Point _dragOrigin;
    private bool _dragArmed;
    private bool _syncingSelection;
    private bool _selectionSyncQueued;
    private bool _loaded;

    public CueListView()
    {
        InitializeComponent();

        _durationTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(DurationTickMilliseconds),
        };
        _durationTimer.Tick += OnDurationTick;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += OnDataContextChanged;
    }

    private WorkspaceViewModel? Workspace => DataContext as WorkspaceViewModel;

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_loaded)
        {
            SubscribeWorkspace(e.NewValue as WorkspaceViewModel);
            ScheduleSelectionSync();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loaded = true;
        SubscribeWorkspace(Workspace);
        ApplySelectionFromViewModel();
        _durationTimer.Start();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _loaded = false;
        _durationTimer.Stop();
        SubscribeWorkspace(null);
    }

    // MARK: - Selection

    private void SubscribeWorkspace(WorkspaceViewModel? workspace)
    {
        if (ReferenceEquals(_subscribedWorkspace, workspace))
        {
            return;
        }

        if (_subscribedWorkspace is not null)
        {
            _subscribedWorkspace.PropertyChanged -= OnWorkspacePropertyChanged;
            _subscribedWorkspace.SelectedCues.CollectionChanged -= OnSelectedCuesChanged;
        }

        _subscribedWorkspace = workspace;
        if (workspace is not null)
        {
            workspace.PropertyChanged += OnWorkspacePropertyChanged;
            workspace.SelectedCues.CollectionChanged += OnSelectedCuesChanged;
        }
    }

    private void OnWorkspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // SelectedCue covers external navigation; IsCueListUpdating covers the end of a
        // snapshot refresh, where rows and selection are restored together.
        if (string.Equals(e.PropertyName, nameof(WorkspaceViewModel.SelectedCue), StringComparison.Ordinal)
            || string.Equals(e.PropertyName, nameof(WorkspaceViewModel.IsCueListUpdating), StringComparison.Ordinal))
        {
            ScheduleSelectionSync();
        }
    }

    private void OnSelectedCuesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        ScheduleSelectionSync();
    }

    /// <summary>
    /// Coalesces selection events from a refresh or a batch command into one grid update at
    /// data-bind priority, after the view model has finished reshaping the list.
    /// </summary>
    private void ScheduleSelectionSync()
    {
        if (_selectionSyncQueued || !_loaded)
        {
            return;
        }

        _selectionSyncQueued = true;
        Dispatcher.BeginInvoke(
            new Action(() =>
            {
                _selectionSyncQueued = false;
                ApplySelectionFromViewModel();
            }),
            DispatcherPriority.DataBind);
    }

    /// <summary>
    /// Mirrors the view model's selection into the grid without touching the primary row's
    /// position: the primary is added last so DataGrid makes it the current row, while the rest
    /// of the multi-selection stays selected.
    /// </summary>
    private void ApplySelectionFromViewModel()
    {
        var workspace = Workspace;
        if (!_loaded || workspace is null || _syncingSelection || workspace.IsCueListUpdating)
        {
            return;
        }

        var wanted = workspace.SelectedCues
            .Where(row => workspace.Cues.Contains(row))
            .ToList();
        var primary = workspace.SelectedCue;

        if (wanted.Count == 0)
        {
            if (CueGrid.SelectedItems.Count == 0)
            {
                return;
            }

            _syncingSelection = true;
            try
            {
                CueGrid.UnselectAll();
            }
            finally
            {
                _syncingSelection = false;
            }

            return;
        }

        var current = CueGrid.SelectedItems.OfType<CueRowViewModel>().ToList();
        if (current.Count == wanted.Count && wanted.All(current.Contains))
        {
            return;
        }

        _syncingSelection = true;
        try
        {
            CueGrid.SelectedItems.Clear();
            foreach (var row in wanted)
            {
                if (!ReferenceEquals(row, primary))
                {
                    CueGrid.SelectedItems.Add(row);
                }
            }

            if (primary is not null && wanted.Contains(primary))
            {
                CueGrid.SelectedItems.Add(primary);
            }
        }
        finally
        {
            _syncingSelection = false;
        }
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelection)
        {
            return;
        }

        var workspace = Workspace;
        if (workspace is null || workspace.IsCueListUpdating)
        {
            return;
        }

        var rows = CueGrid.SelectedItems.OfType<CueRowViewModel>().ToList();
        workspace.SetSelection(rows, CueGrid.SelectedItem as CueRowViewModel);
    }

    /// <summary>
    /// Makes the clicked row the primary while keeping an existing multi-selection intact. The
    /// grid is only re-selected when the row was outside the selection, which is the plain
    /// right-click behaviour the operator expects.
    /// </summary>
    private void MakePrimary(CueRowViewModel row)
    {
        var workspace = Workspace;
        if (workspace is null)
        {
            return;
        }

        if (!CueGrid.SelectedItems.Contains(row))
        {
            _syncingSelection = true;
            try
            {
                CueGrid.SelectedItem = row;
            }
            finally
            {
                _syncingSelection = false;
            }
        }

        workspace.SetSelection(CueGrid.SelectedItems.OfType<CueRowViewModel>().ToList(), row);
    }

    private void OnPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        // The clicked row becomes primary so Pause/Stop target that running cue. If the row is
        // already part of a multi-selection the rest of the selection stays intact, which is
        // what lets Delete/Move act on the whole set.
        var row = RowAt(e.GetPosition(CueGrid));
        if (row is null)
        {
            return;
        }

        MakePrimary(row);
        CueGrid.Focus();
    }

    private void OnContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        // Keyboard-invoked menus (Shift+F10) act on the existing selection. With no selection
        // there is nothing to act on, so cancel.
        if (Workspace is not { HasSelection: true })
        {
            e.Handled = true;
        }
    }

    private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        var row = RowAt(e.GetPosition(CueGrid));
        if (row is null)
        {
            return;
        }

        var workspace = Workspace;
        if (workspace is null || workspace.ShowMode)
        {
            return;
        }

        // Edit the row that was double-clicked even when it sits inside a multi-selection.
        MakePrimary(row);

        if (workspace.EditSelectedCommand.CanExecute(null))
        {
            workspace.EditSelectedCommand.Execute(null);
        }

        e.Handled = true;
    }

    // Duplicate, Load and Reset have view-model methods but no ICommand properties yet, so
    // these three menu items dispatch directly to the shared view model. If the contract adds
    // DuplicateSelectedCommand / LoadSelectedCommand / ResetSelectedCommand, replace the
    // Click handlers with Command bindings (keeps one command surface for menus/gestures).
    private void OnDuplicateCue(object sender, RoutedEventArgs e)
    {
        if (Workspace is { ShowMode: false } workspace)
        {
            workspace.DuplicateCue();
        }
    }

    private void OnLoadCue(object sender, RoutedEventArgs e)
    {
        Workspace?.LoadSelectedCue();
    }

    private void OnResetCue(object sender, RoutedEventArgs e)
    {
        var workspace = Workspace;
        var cueId = workspace?.SelectedCue?.Cue.Id;
        if (workspace != null && cueId != null)
        {
            workspace.ResetCue(cueId);
        }
    }

    // MARK: - Cue row drag reorder and reparent

    private void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragOrigin = e.GetPosition(CueGrid);
        _dragCandidate = RowAt(_dragOrigin);
        _dragArmed = e.ClickCount == 1
                     && _dragCandidate is not null
                     && Workspace is { CanReorderCues: true };
    }

    private void OnPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragArmed = false;
        _dragCandidate = null;
    }

    private void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragArmed || _dragCandidate is null || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var workspace = Workspace;
        if (workspace is null || !workspace.CanReorderCues)
        {
            _dragArmed = false;
            return;
        }

        var position = e.GetPosition(CueGrid);
        if (Math.Abs(position.X - _dragOrigin.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(position.Y - _dragOrigin.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        _dragArmed = false;

        // A row inside the multi-selection drags the whole selection; any other row becomes
        // the single dragged row.
        var rows = CueGrid.SelectedItems
            .OfType<CueRowViewModel>()
            .Where(row => workspace.Cues.Contains(row))
            .ToList();
        if (!rows.Contains(_dragCandidate))
        {
            rows = new List<CueRowViewModel> { _dragCandidate };
        }

        var ids = workspace.Cues
            .Where(row => rows.Contains(row))
            .Select(row => row.Cue.Id)
            .ToArray();
        if (ids.Length == 0)
        {
            return;
        }

        DragDrop.DoDragDrop(CueGrid, new DataObject(CueRowDataFormat, ids), DragDropEffects.Move);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        var workspace = Workspace;
        var cueDrag = e.Data.GetDataPresent(CueRowDataFormat);
        var fileDrag = e.Data.GetDataPresent(DataFormats.FileDrop);

        var allowed = workspace is { ShowMode: false }
                      && (fileDrag || (cueDrag && workspace.CanReorderCues));

        e.Effects = !allowed
            ? DragDropEffects.None
            : cueDrag
                ? DragDropEffects.Move
                : DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        var workspace = Workspace;
        if (workspace is null || workspace.ShowMode)
        {
            return;
        }

        if (e.Data.GetData(CueRowDataFormat) is string[] cueIds && cueIds.Length > 0)
        {
            e.Handled = true;
            DropCueRows(workspace, e, cueIds);
            return;
        }

        var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
        if (paths is null || paths.Length == 0)
        {
            return;
        }

        e.Handled = true;

        // The view model owns classification, Welcome/new-show handling, unsupported-file
        // reporting and the group-row rule: a Group target receives the audio as children,
        // anything else inserts after the drop target / selection.
        var targetId = (RowAt(e.GetPosition(CueGrid)) ?? workspace.SelectedCue)?.Cue.Id;
        workspace.ImportFiles(paths, targetId);
    }

    private void DropCueRows(WorkspaceViewModel workspace, DragEventArgs e, string[] cueIds)
    {
        if (!workspace.CanReorderCues)
        {
            return;
        }

        var target = RowAt(e.GetPosition(CueGrid));
        var dragged = new HashSet<string>(cueIds, StringComparer.Ordinal);
        if (target is not null && dragged.Contains(target.Cue.Id))
        {
            // Dropped on one of the dragged rows: nothing to move.
            return;
        }

        // Drop rules: a Group row appends as its child, any other row inserts before that row
        // in its parent, and empty space appends to the root list.
        string? parentId;
        string? beforeId;
        if (target is null)
        {
            parentId = null;
            beforeId = null;
        }
        else if (target.Cue.IsGroup)
        {
            parentId = target.Cue.Id;
            beforeId = null;
        }
        else
        {
            parentId = target.Cue.ParentId;
            beforeId = target.Cue.Id;
        }

        workspace.MoveCues(cueIds, parentId, beforeId);
    }

    // MARK: - Duration progress

    internal void RegisterDurationBar(CueDurationBar bar) => _durationBars.Add(bar);

    internal void UnregisterDurationBar(CueDurationBar bar) => _durationBars.Remove(bar);

    private void OnDurationTick(object? sender, EventArgs e)
    {
        if (_durationBars.Count == 0)
        {
            return;
        }

        var running = Workspace?.Live.Running;
        if (running is null)
        {
            return;
        }

        var byId = new Dictionary<string, RunningDto>(running.Length, StringComparer.Ordinal);
        foreach (var run in running)
        {
            byId[run.CueId] = run;
        }

        foreach (var bar in _durationBars.ToArray())
        {
            if (!bar.IsLoaded)
            {
                _durationBars.Remove(bar);
                continue;
            }

            UpdateDurationBar(bar, byId);
        }
    }

    private void UpdateDurationBar(CueDurationBar bar, IReadOnlyDictionary<string, RunningDto>? runningById)
    {
        if (runningById is not null
            && !string.IsNullOrEmpty(bar.CueId)
            && runningById.TryGetValue(bar.CueId, out var run)
            && run.Progress >= 0)
        {
            bar.SetProgress(run.Progress, run.Paused);
            return;
        }

        bar.SetProgress(0, false);
    }

    // MARK: - Hit testing

    private CueRowViewModel? RowAt(Point point)
    {
        var element = CueGrid.InputHitTest(point) as DependencyObject;
        for (var depth = 0; depth < MaxTreeDepth && element != null; depth++)
        {
            if (element is DataGridRow row)
            {
                return row.Item as CueRowViewModel;
            }

            element = element is Visual
                ? VisualTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);
        }

        return null;
    }
}

/// <summary>
/// One Duration cell: a progress fill anchored to the leading edge plus the duration text.
///
/// The fill spans the full row height and is proportional to the running cue's progress
/// (0.0..1.0). The text is drawn here rather than in a sibling TextBlock so the slice covered
/// by the fill can switch to <see cref="CoveredTextBrush"/>: white on the row background and a
/// dark operator colour over the green fill. Paused cues use <see cref="PausedFill"/>, which is
/// dimmed, so the text stays in the normal foreground.
/// </summary>
public sealed class CueDurationBar : FrameworkElement
{
    private const double TextRightPadding = 8;

    private static readonly Brush DefaultFill = CreateBrush(0x2F, 0x9E, 0x6B);
    private static readonly Brush DefaultPausedFill = CreateBrush(0x41, 0x59, 0x4C);
    private static readonly Brush DefaultTextBrush = CreateBrush(0xF5, 0xF5, 0xF7);
    private static readonly Brush DefaultCoveredTextBrush = CreateBrush(0x07, 0x17, 0x0F);

    public static readonly DependencyProperty CueIdProperty = DependencyProperty.Register(
        nameof(CueId),
        typeof(string),
        typeof(CueDurationBar),
        new FrameworkPropertyMetadata(string.Empty));

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text),
        typeof(string),
        typeof(CueDurationBar),
        new FrameworkPropertyMetadata(
            string.Empty,
            FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress),
        typeof(double),
        typeof(CueDurationBar),
        new FrameworkPropertyMetadata(
            0.0,
            FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsPausedProperty = DependencyProperty.Register(
        nameof(IsPaused),
        typeof(bool),
        typeof(CueDurationBar),
        new FrameworkPropertyMetadata(
            false,
            FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill),
        typeof(Brush),
        typeof(CueDurationBar),
        new FrameworkPropertyMetadata(
            DefaultFill,
            FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PausedFillProperty = DependencyProperty.Register(
        nameof(PausedFill),
        typeof(Brush),
        typeof(CueDurationBar),
        new FrameworkPropertyMetadata(
            DefaultPausedFill,
            FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TextBrushProperty = DependencyProperty.Register(
        nameof(TextBrush),
        typeof(Brush),
        typeof(CueDurationBar),
        new FrameworkPropertyMetadata(
            DefaultTextBrush,
            FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CoveredTextBrushProperty = DependencyProperty.Register(
        nameof(CoveredTextBrush),
        typeof(Brush),
        typeof(CueDurationBar),
        new FrameworkPropertyMetadata(
            DefaultCoveredTextBrush,
            FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontFamilyProperty = DependencyProperty.Register(
        nameof(FontFamily),
        typeof(FontFamily),
        typeof(CueDurationBar),
        new FrameworkPropertyMetadata(
            new FontFamily("Segoe UI"),
            FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontSizeProperty = DependencyProperty.Register(
        nameof(FontSize),
        typeof(double),
        typeof(CueDurationBar),
        new FrameworkPropertyMetadata(
            13.0,
            FrameworkPropertyMetadataOptions.AffectsRender));

    public CueDurationBar()
    {
        IsHitTestVisible = false;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public string CueId
    {
        get => (string)GetValue(CueIdProperty);
        set => SetValue(CueIdProperty, value);
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    public bool IsPaused
    {
        get => (bool)GetValue(IsPausedProperty);
        set => SetValue(IsPausedProperty, value);
    }

    public Brush Fill
    {
        get => (Brush)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public Brush PausedFill
    {
        get => (Brush)GetValue(PausedFillProperty);
        set => SetValue(PausedFillProperty, value);
    }

    public Brush TextBrush
    {
        get => (Brush)GetValue(TextBrushProperty);
        set => SetValue(TextBrushProperty, value);
    }

    public Brush CoveredTextBrush
    {
        get => (Brush)GetValue(CoveredTextBrushProperty);
        set => SetValue(CoveredTextBrushProperty, value);
    }

    public FontFamily FontFamily
    {
        get => (FontFamily)GetValue(FontFamilyProperty);
        set => SetValue(FontFamilyProperty, value);
    }

    public double FontSize
    {
        get => (double)GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    /// <summary>Applies one live tick; duplicates are ignored so idle rows do not repaint.</summary>
    public void SetProgress(double progress, bool paused)
    {
        var normalized = double.IsNaN(progress) || progress < 0
            ? 0
            : Math.Min(progress, 1);

        if (Math.Abs(normalized - Progress) < 0.0001 && paused == IsPaused)
        {
            return;
        }

        Progress = normalized;
        IsPaused = paused;
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);

        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        drawingContext.PushClip(new RectangleGeometry(new Rect(0, 0, width, height)));
        try
        {
            var progress = Math.Max(0, Math.Min(1, Progress));
            if (progress > 0)
            {
                drawingContext.DrawRectangle(
                    IsPaused ? PausedFill : Fill,
                    null,
                    new Rect(0, 0, width * progress, height));
            }

            if (string.IsNullOrEmpty(Text))
            {
                return;
            }

            var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var size = FontSize > 0 ? FontSize : 13;
            var typeface = new Typeface(
                FontFamily,
                FontStyles.Normal,
                FontWeights.Normal,
                FontStretches.Normal);

            var text = CreateText(typeface, size, pixelsPerDip, TextBrush);
            var x = Math.Max(0, width - text.Width - TextRightPadding);
            var y = Math.Max(0, (height - text.Height) / 2);

            drawingContext.DrawText(text, new Point(x, y));

            if (progress <= 0 || IsPaused)
            {
                return;
            }

            var covered = width * progress;
            if (covered <= x)
            {
                return;
            }

            // Repaint the text clipped to the filled slice in the contrasting colour. The
            // dimmed paused fill keeps the normal foreground, so the overlay is running-only.
            var coveredText = CreateText(typeface, size, pixelsPerDip, CoveredTextBrush);
            drawingContext.PushClip(new RectangleGeometry(new Rect(0, 0, covered, height)));
            try
            {
                drawingContext.DrawText(coveredText, new Point(x, y));
            }
            finally
            {
                drawingContext.Pop();
            }
        }
        finally
        {
            drawingContext.Pop();
        }
    }

    private FormattedText CreateText(
        Typeface typeface,
        double size,
        double pixelsPerDip,
        Brush brush)
    {
        return new FormattedText(
            Text,
            CultureInfo.CurrentCulture,
            FlowDirection,
            typeface,
            size,
            brush,
            pixelsPerDip)
        {
            MaxTextWidth = Math.Max(0, ActualWidth - (TextRightPadding * 2)),
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
        };
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => FindHost()?.RegisterDurationBar(this);

    private void OnUnloaded(object sender, RoutedEventArgs e) => FindHost()?.UnregisterDurationBar(this);

    private CueListView? FindHost()
    {
        DependencyObject? parent = this;
        for (var depth = 0; depth < 256 && parent != null; depth++)
        {
            if (parent is CueListView host)
            {
                return host;
            }

            parent = parent is Visual
                ? VisualTreeHelper.GetParent(parent)
                : LogicalTreeHelper.GetParent(parent);
        }

        return null;
    }

    private static Brush CreateBrush(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }
}

/// <summary>
/// Indents a cue name by its model depth. <c>CueRowViewModel</c> does not expose Depth in the
/// contract (its <c>Cue</c> does), so a converter keeps the row template declarative.
/// </summary>
public sealed class DepthToMarginConverter : IValueConverter
{
    private const double IndentPerLevel = 14;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var depth = value is uint levels ? levels : 0u;
        return new Thickness(depth * IndentPerLevel, 0, 0, 0);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
