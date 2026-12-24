#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Windows.Input;
using FineQ.Windows.Controls;
using FineQ.Windows.ViewModels;
using FluentIcons.Common;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using uniffi.fineq_ffi;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;

namespace FineQ.Windows.Views;

/// <summary>
/// Cue list: read-only ListView bound to <c>Cues</c>, with extended multi-selection, cue-row
/// drag reorder/reparent, the row context menu, duration progress fills, file drag/drop and
/// double-click editing. All show state lives in the inherited
/// <see cref="WorkspaceViewModel"/>; this view only translates pointer/file gestures into its
/// commands and import/move entry points.
/// </summary>
/// <remarks>
/// WinUI 3 has no DataGrid. The table is a ListView plus a header Grid that repeats the row
/// column definitions, so the frozen WPF column order and widths are preserved without a
/// third-party control. Column reordering and column resizing are not available on this
/// control; the cue list never needed them for operation.
///
/// The ListView owns pointer selection, so <see cref="OnSelectionChanged"/> forwards it to
/// <see cref="WorkspaceViewModel.SetSelection"/>; the view model keeps <c>SelectedCue</c> as the
/// primary (inspector and single-target commands) and <c>SelectedCues</c> as the full set.
/// Programmatic selection changes flow back through the workspace events so the list and the
/// view model never disagree.
///
/// No operator key bindings are added here. Unhandled keys bubble to the shell, which matches
/// them through <c>Services.KeyboardBindings</c> and executes view-model commands. The list
/// keeps its standard ListView navigation. Hard-coding GO/Panic/etc. here would bypass
/// remapping.
/// </remarks>
public sealed partial class CueListView : UserControl
{
    /// <summary>Marker on the private drag text format for cue rows.</summary>
    internal const string CueRowDataFormat = "FineQ.CueRow";

    /// <summary>Prefix used to recognise our own cue-row drag inside the plain text format.</summary>
    private const string CueRowTextPrefix = CueRowDataFormat + ":";

    private const int MaxTreeDepth = 256;

    private static readonly Brush RowBackgroundBrush =
        CueListTheme.ResolveBrush("CueRowBackgroundBrush", 0x1E, 0x1E, 0x1E);

    private static readonly Brush RowAlternateBrush =
        CueListTheme.ResolveBrush("CueRowAlternateBackgroundBrush", 0x24, 0x24, 0x26);

    private static readonly Brush DropTargetFillBrush =
        CueListTheme.ResolveBrush("DropTargetFillBrush", 0x1E, 0x3A, 0x5F);

    private static readonly Brush DropTargetBorderBrush =
        CueListTheme.ResolveBrush("DropTargetBrush", 0x60, 0xCD, 0xFF);

    private readonly HashSet<CueDurationBar> _durationBars = new();

    private WorkspaceViewModel? _subscribedWorkspace;
    private CueRowViewModel? _primaryRow;
    private ListViewItem? _dropHighlightItem;
    private string[]? _activeDragIds;
    private bool _syncingSelection;
    private bool _selectionSyncQueued;
    private bool _loaded;

    public CueListView()
    {
        InitializeComponent();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += OnDataContextChanged;
    }

    /// <summary>
    /// The shared workspace arrives through <see cref="FrameworkElement.DataContext"/>; the
    /// shell assigns it when it hosts this view. Falling back to the composition root keeps the
    /// list working during a reload of the visual tree, when DataContext has not propagated
    /// yet.
    /// </summary>
    private WorkspaceViewModel? Workspace
        => DataContext as WorkspaceViewModel ?? FineQ_WinUI.App.Workspace;

    private void OnDataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        if (_loaded)
        {
            BindCues();
            SubscribeWorkspace(Workspace);
            ScheduleSelectionSync();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loaded = true;
        BindCues();
        SubscribeWorkspace(Workspace);
        ApplySelectionFromViewModel();
    }

    /// <summary>
    /// Binds the list to the resolved workspace's cue collection. The workspace can come from
    /// DataContext or, before the shell assigns it, from <c>App.Workspace</c>, so the binding is
    /// explicit rather than a XAML DataContext path.
    /// </summary>
    private void BindCues()
    {
        var source = Workspace?.Cues;
        if (ReferenceEquals(CueGrid.ItemsSource, source))
        {
            return;
        }

        // Replacing ItemsSource clears the list selection; keep that reset out of the view
        // model and restore the real selection on the queued sync.
        _syncingSelection = true;
        try
        {
            CueGrid.ItemsSource = source;
        }
        finally
        {
            _syncingSelection = false;
        }
        UpdateEmptyState();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _loaded = false;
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
            _subscribedWorkspace.Cues.CollectionChanged -= OnCuesChanged;
            _subscribedWorkspace.PlaybackTick -= OnPlaybackTick;
        }

        _subscribedWorkspace = workspace;
        if (workspace is not null)
        {
            workspace.PropertyChanged += OnWorkspacePropertyChanged;
            workspace.SelectedCues.CollectionChanged += OnSelectedCuesChanged;
            workspace.Cues.CollectionChanged += OnCuesChanged;
            workspace.PlaybackTick += OnPlaybackTick;
        }
        UpdateEmptyState();
    }

    private void OnCuesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        UpdateEmptyState();
    }

    private void UpdateEmptyState()
    {
        bool empty = (Workspace?.Cues.Count ?? 0) == 0;
        EmptyStatePanel.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        CueGrid.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        bool isShowMode = Workspace?.ShowMode ?? false;
        EmptyStateHintText.Text = isShowMode ? "Exit Show Mode to add cues." : string.Empty;
        EmptyStateHintText.Visibility = isShowMode ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnWorkspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // SelectedCue covers external navigation; IsCueListUpdating covers the end of a
        // snapshot refresh, where rows and selection are restored together.
        if (string.Equals(e.PropertyName, nameof(WorkspaceViewModel.SelectedCue), StringComparison.Ordinal)
            || string.Equals(e.PropertyName, nameof(WorkspaceViewModel.IsCueListUpdating), StringComparison.Ordinal))
        {
            ScheduleSelectionSync();
            UpdateEmptyState();
        }
        else if (string.Equals(e.PropertyName, nameof(WorkspaceViewModel.ShowMode), StringComparison.Ordinal))
        {
            UpdateEmptyState();
        }
    }

    private void OnSelectedCuesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        ScheduleSelectionSync();
    }

    /// <summary>
    /// Coalesces selection events from a refresh or a batch command into one list update after
    /// the view model has finished reshaping the list.
    /// </summary>
    private void ScheduleSelectionSync()
    {
        if (_selectionSyncQueued || !_loaded)
        {
            return;
        }

        _selectionSyncQueued = true;
        var queued = DispatcherQueue.TryEnqueue(
            global::Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
            () =>
            {
                _selectionSyncQueued = false;
                ApplySelectionFromViewModel();
            });

        if (!queued)
        {
            _selectionSyncQueued = false;
        }
    }

    /// <summary>
    /// Mirrors the view model's selection into the list without touching the primary row's
    /// position: the primary is added last so the list keeps it as the current row, while the
    /// rest of the multi-selection stays selected.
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
                CueGrid.SelectedItems.Clear();
                _primaryRow = null;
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
            _primaryRow = primary ?? _primaryRow;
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

            _primaryRow = primary ?? wanted.FirstOrDefault();
        }
        finally
        {
            _syncingSelection = false;
        }

        // External navigation (Select Playhead, reveal standby, add cue) should bring the
        // primary row on screen. Pointer selections already are.
        if (primary is not null)
        {
            CueGrid.ScrollIntoView(primary);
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

        CueRowViewModel? primary = null;
        foreach (var item in e.AddedItems)
        {
            if (item is CueRowViewModel added)
            {
                primary = added;
            }
        }

        if (primary is null || !rows.Contains(primary))
        {
            primary = _primaryRow is not null && rows.Contains(_primaryRow)
                ? _primaryRow
                : rows.FirstOrDefault();
        }

        _primaryRow = primary;
        workspace.SetSelection(rows, primary);
    }

    /// <summary>
    /// Makes the clicked row the primary while keeping an existing multi-selection intact. The
    /// list is only re-selected when the row was outside the selection, which is the plain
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
                CueGrid.SelectedItems.Clear();
                CueGrid.SelectedItems.Add(row);
            }
            finally
            {
                _syncingSelection = false;
            }
        }

        _primaryRow = row;
        workspace.SetSelection(CueGrid.SelectedItems.OfType<CueRowViewModel>().ToList(), row);
    }

    // MARK: - Row menu

    private void OnContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        var workspace = Workspace;
        if (workspace is null)
        {
            args.Handled = true;
            return;
        }

        Point position;
        var hasPosition = args.TryGetPosition(CueGrid, out position);
        CueRowViewModel? clickedRow = null;

        if (hasPosition)
        {
            // Check OriginalSource first because it identifies the exact row that received the
            // right-click even when that row is not selected. Fall back to host-coordinate hit
            // testing if OriginalSource is not inside a ListViewItem.
            clickedRow = RowAt(args.OriginalSource as DependencyObject) ?? RowAt(position);
            if (clickedRow is not null)
            {
                MakePrimary(clickedRow);
                CueGrid.Focus(FocusState.Programmatic);
            }
        }
        else
        {
            // Keyboard-invoked menus (Shift+F10) act on the existing selection.
            if (!workspace.HasSelection || workspace.SelectedCue is not { } primary)
            {
                args.Handled = true;
                return;
            }

            clickedRow = primary;
            position = PositionForRow(primary) ?? new Point(24, 24);
        }

        var flyout = clickedRow is not null
            ? BuildContextMenu(workspace, clickedRow)
            : BuildEmptyContextMenu(workspace);
        if (flyout.Items.Count == 0)
        {
            args.Handled = true;
            return;
        }

        flyout.ShowAt(CueGrid, position);
        args.Handled = true;
    }

    private MenuFlyout BuildEmptyContextMenu(WorkspaceViewModel workspace)
    {
        var flyout = new MenuFlyout();
        if (!workspace.ShowMode)
        {
            foreach (var (text, kind) in CueKinds)
            {
                var item = new MenuFlyoutItem { Text = $"Add {text} Cue" };
                item.Click += (_, _) => Workspace?.AddCue(kind);
                flyout.Items.Add(item);
            }

            AddSeparator(flyout);
        }

        if (!workspace.ShowMode && workspace.Snapshot.Cues.Length > 0)
        {
            flyout.Items.Add(BuildBulkSubmenu(workspace));
            AddSeparator(flyout);
        }

        var expandAll = new MenuFlyoutItem { Text = FineQ.Windows.Services.L.T("cuelist.expand_all_groups") };
        expandAll.Click += (_, _) => Workspace?.ExpandAllGroups();
        flyout.Items.Add(expandAll);

        var collapseAll = new MenuFlyoutItem { Text = FineQ.Windows.Services.L.T("cuelist.collapse_all_groups") };
        collapseAll.Click += (_, _) => Workspace?.CollapseAllGroups();
        flyout.Items.Add(collapseAll);

        return flyout;
    }

    private MenuFlyout BuildContextMenu(WorkspaceViewModel workspace, CueRowViewModel primaryRow)
    {
        var flyout = new MenuFlyout();

        AddCommand(flyout, "Edit Cue Name", workspace.EditSelectedCommand);

        var duplicate = new MenuFlyoutItem
        {
            Text = "Duplicate Cue",
            IsEnabled = !workspace.ShowMode && workspace.SelectedCue is not null,
        };
        duplicate.Click += (_, _) =>
        {
            if (Workspace is { ShowMode: false } target)
            {
                target.DuplicateCue();
            }
        };
        flyout.Items.Add(duplicate);

        AddSeparator(flyout);

        // Group management actions
        if (primaryRow.IsGroup)
        {
            var isCollapsed = workspace.IsGroupCollapsed(primaryRow.Cue.Id);
            var toggleExpand = new MenuFlyoutItem
            {
                Text = isCollapsed ? "Expand Group" : "Collapse Group",
            };
            toggleExpand.Click += (_, _) => Workspace?.ToggleGroupExpanded(primaryRow.Cue.Id);
            flyout.Items.Add(toggleExpand);

            if (!workspace.ShowMode)
            {
                var addChild = new MenuFlyoutSubItem
                {
                    Text = "Add Child Cue",
                    IsEnabled = workspace.RunningCount == 0,
                };
                foreach (var (text, kind) in CueKinds)
                {
                    var childItem = new MenuFlyoutItem { Text = text };
                    childItem.Click += (_, _) => Workspace?.AddChild(primaryRow.Cue.Id, kind);
                    addChild.Items.Add(childItem);
                }

                flyout.Items.Add(addChild);

                var ungroup = new MenuFlyoutItem
                {
                    Text = "Ungroup",
                    IsEnabled = workspace.RunningCount == 0,
                };
                ungroup.Click += (_, _) => Workspace?.UngroupCue(primaryRow.Cue.Id);
                flyout.Items.Add(ungroup);
            }

            AddSeparator(flyout);
        }

        if (!workspace.ShowMode)
        {
            var groupSelected = new MenuFlyoutItem
            {
                Text = workspace.SelectedCues.Count > 1
                    ? $"Group {workspace.SelectedCues.Count} Selected Cues"
                    : "Group Selected Cue",
                IsEnabled = workspace.RunningCount == 0,
            };
            groupSelected.Click += (_, _) => Workspace?.GroupSelectedCues();
            flyout.Items.Add(groupSelected);

            var childIds = workspace.SelectedCues
                .Where(row => !string.IsNullOrEmpty(row.Cue.ParentId))
                .Select(row => row.Cue.Id)
                .ToArray();
            if (childIds.Length > 0)
            {
                var moveOut = new MenuFlyoutItem
                {
                    Text = childIds.Length > 1 ? "Move Out of Group" : "Move Out of Group",
                    IsEnabled = workspace.RunningCount == 0,
                };
                moveOut.Click += (_, _) => Workspace?.MoveOutOfGroup(childIds);
                flyout.Items.Add(moveOut);
            }

            AddSeparator(flyout);
        }

        AddCommand(flyout, "Set as Standby", workspace.SetStandbyCommand);

        var load = new MenuFlyoutItem
        {
            Text = "Load Cue",
            IsEnabled = workspace.SelectedCue is not null,
        };
        load.Click += (_, _) => Workspace?.LoadSelectedCue();
        flyout.Items.Add(load);

        var reset = new MenuFlyoutItem
        {
            Text = "Reset Cue",
            IsEnabled = workspace.SelectedCue is not null,
        };
        reset.Click += (_, _) =>
        {
            var id = Workspace?.SelectedCue?.Cue.Id;
            if (id is not null)
            {
                Workspace?.ResetCue(id);
            }
        };
        flyout.Items.Add(reset);

        AddSeparator(flyout);

        AddCommand(flyout, "Move Cue Up", workspace.MoveCueUpCommand);
        AddCommand(flyout, "Move Cue Down", workspace.MoveCueDownCommand);

        AddSeparator(flyout);

        var transport = new MenuFlyoutSubItem { Text = "Add Transport Cue" };
        foreach (var (text, action) in TransportActions)
        {
            transport.Items.Add(
                CommandItem(workspace.AddTransportCueCommand, text, action));
        }

        flyout.Items.Add(transport);

        if (!workspace.ShowMode)
        {
            flyout.Items.Add(BuildBulkSubmenu(workspace));
        }

        AddSeparator(flyout);

        AddCommand(flyout, "Pause Cue", workspace.PauseSelectedCommand);
        AddCommand(flyout, "Stop Cue", workspace.StopSelectedCommand);

        AddSeparator(flyout);

        AddCommand(flyout, "Delete Cue", workspace.DeleteSelectedCommand);

        return flyout;
    }

    private MenuFlyoutSubItem BuildBulkSubmenu(WorkspaceViewModel workspace)
    {
        var bulk = new MenuFlyoutSubItem { Text = FineQ.Windows.Services.L.T("bulk.menu") };

        var selectAudio = new MenuFlyoutItem { Text = FineQ.Windows.Services.L.T("bulk.select_all_audio") };
        selectAudio.Click += (_, _) => Workspace?.SelectCuesByKind(KindDto.Audio);
        bulk.Items.Add(selectAudio);

        var selectFade = new MenuFlyoutItem { Text = FineQ.Windows.Services.L.T("bulk.select_all_fade") };
        selectFade.Click += (_, _) => Workspace?.SelectCuesByKind(KindDto.Fade);
        bulk.Items.Add(selectFade);

        var selectGroup = new MenuFlyoutItem { Text = FineQ.Windows.Services.L.T("bulk.select_all_group") };
        selectGroup.Click += (_, _) => Workspace?.SelectCuesByKind(KindDto.Group);
        bulk.Items.Add(selectGroup);

        var selectAll = new MenuFlyoutItem { Text = FineQ.Windows.Services.L.T("bulk.select_all_cues") };
        selectAll.Click += (_, _) => Workspace?.SelectAllCues();
        bulk.Items.Add(selectAll);

        bulk.Items.Add(new MenuFlyoutSeparator());

        var hasAudio = workspace.Snapshot.Cues.Any(c => c.Kind == KindDto.Audio);
        var addFades = new MenuFlyoutItem
        {
            Text = FineQ.Windows.Services.L.T("bulk.add_fade_cues"),
            IsEnabled = !workspace.ShowMode && hasAudio,
        };
        addFades.Click += async (_, _) =>
        {
            if (Workspace is { ShowMode: false } target && XamlRoot is not null)
            {
                await BulkFadeDialog.ShowAsync(XamlRoot, target);
            }
        };
        bulk.Items.Add(addFades);

        return bulk;
    }

    private static readonly (string Text, KindDto Kind)[] CueKinds =
    {
        ("Audio", KindDto.Audio),
        ("Fade", KindDto.Fade),
        ("Group", KindDto.Group),
        ("Wait", KindDto.Wait),
        ("Control", KindDto.Control),
        ("Network", KindDto.Network),
        ("MIDI", KindDto.Midi),
        ("Memo", KindDto.Memo),
    };

    private static readonly (string Text, ControlActionDto Action)[] TransportActions =
    {
        ("Start", ControlActionDto.Start),
        ("Stop", ControlActionDto.Stop),
        ("Pause", ControlActionDto.Pause),
        ("Load", ControlActionDto.Load),
        ("Reset", ControlActionDto.Reset),
        ("Go To", ControlActionDto.GoTo),
        ("Arm", ControlActionDto.Arm),
        ("Disarm", ControlActionDto.Disarm),
        ("Devamp", ControlActionDto.Devamp),
        ("Target", ControlActionDto.Target),
    };

    private static void AddCommand(MenuFlyout flyout, string text, ICommand command)
        => flyout.Items.Add(CommandItem(command, text, parameter: null));

    private static void AddSeparator(MenuFlyout flyout)
        => flyout.Items.Add(new MenuFlyoutSeparator());

    private static MenuFlyoutItem CommandItem(ICommand command, string text, object? parameter)
        => new()
        {
            Text = text,
            Command = command,
            CommandParameter = parameter,
            IsEnabled = command.CanExecute(parameter),
        };

    private Point? PositionForRow(CueRowViewModel row)
    {
        if (CueGrid.ContainerFromItem(row) is not FrameworkElement container)
        {
            return null;
        }

        var transform = container.TransformToVisual(CueGrid);
        var y = Math.Max(8, Math.Min(container.ActualHeight, 24));
        return transform.TransformPoint(new Point(16, y));
    }

    // MARK: - Double-click editing

    private void OnRowDoubleClick(object sender, DoubleTappedRoutedEventArgs e)
    {
        var row = RowAt(e.OriginalSource as DependencyObject) ?? RowAt(e.GetPosition(CueGrid));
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

    // MARK: - Group expand/collapse

    private void OnGroupToggleClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CueRowViewModel row })
        {
            return;
        }

        Workspace?.ToggleGroupExpanded(row.Cue.Id);
    }

    // MARK: - Continue mode

    private void OnContinueClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CueRowViewModel row })
        {
            return;
        }

        var workspace = FineQ_WinUI.App.Workspace;
        if (workspace is null)
        {
            return;
        }

        workspace.CycleContinueMode(row.Cue.Id);
        workspace.Refresh();
    }

    // MARK: - Keyboard

    private void OnCueGridKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.A)
        {
            return;
        }

        var state = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control);
        if ((state & CoreVirtualKeyStates.Down) != CoreVirtualKeyStates.Down)
        {
            return;
        }

        // The WPF DataGrid selected every row with Ctrl+A; ListView does not do this itself.
        CueGrid.SelectAll();
        e.Handled = true;
    }

    // MARK: - Cue row drag reorder and reparent

    private void OnDragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        var workspace = Workspace;
        if (workspace is null || !workspace.CanReorderCues)
        {
            e.Cancel = true;
            return;
        }

        var source = e.Items.OfType<CueRowViewModel>().FirstOrDefault();
        if (source is null)
        {
            e.Cancel = true;
            return;
        }

        // A row inside the multi-selection drags the whole selection; any other row becomes
        // the single dragged row.
        var rows = CueGrid.SelectedItems
            .OfType<CueRowViewModel>()
            .Where(row => workspace.Cues.Contains(row))
            .ToList();
        if (!rows.Contains(source))
        {
            rows = new List<CueRowViewModel> { source };
        }

        var ids = workspace.Cues
            .Where(row => rows.Contains(row))
            .Select(row => row.Cue.Id)
            .ToArray();
        if (ids.Length == 0)
        {
            e.Cancel = true;
            return;
        }

        _activeDragIds = ids;
        e.Data.RequestedOperation = DataPackageOperation.Move;
        e.Data.SetText(CueRowTextPrefix + string.Join("\n", ids));
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        var workspace = Workspace;
        var cueDrag = e.DataView.Contains(StandardDataFormats.Text);
        var fileDrag = e.DataView.Contains(StandardDataFormats.StorageItems);

        var allowed = workspace is { ShowMode: false }
                      && (fileDrag || (cueDrag && workspace.CanReorderCues));

        if (!allowed)
        {
            ClearDropHighlight();
            e.AcceptedOperation = DataPackageOperation.None;
            e.Handled = true;
            return;
        }

        var target = RowAt(e.GetPosition(CueGrid));
        if (cueDrag && _activeDragIds is not null && target is not null)
        {
            if (_activeDragIds.Contains(target.Cue.Id, StringComparer.Ordinal)
                || (target.Cue.IsGroup && !workspace!.CanMoveIntoGroup(_activeDragIds, target.Cue.Id)))
            {
                ClearDropHighlight();
                e.AcceptedOperation = DataPackageOperation.None;
                e.Handled = true;
                return;
            }
        }

        UpdateDropHighlight(target);
        e.AcceptedOperation = fileDrag ? DataPackageOperation.Copy : DataPackageOperation.Move;
        e.Handled = true;
    }

    private void OnDragLeave(object sender, DragEventArgs e)
    {
        ClearDropHighlight();
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        ClearDropHighlight();
        var draggedIds = _activeDragIds;
        _activeDragIds = null;

        var workspace = Workspace;
        if (workspace is null || workspace.ShowMode)
        {
            return;
        }

        var position = e.GetPosition(CueGrid);

        if (e.DataView.Contains(StandardDataFormats.Text))
        {
            string text;
            try
            {
                text = await e.DataView.GetTextAsync();
            }
            catch (Exception)
            {
                return;
            }

            if (text.StartsWith(CueRowTextPrefix, StringComparison.Ordinal))
            {
                e.Handled = true;
                var cueIds = text
                    .Substring(CueRowTextPrefix.Length)
                    .Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);

                if (cueIds.Length > 0)
                {
                    DropCueRows(workspace, position, cueIds);
                }

                return;
            }
        }
        else if (draggedIds is { Length: > 0 } && !e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.Handled = true;
            DropCueRows(workspace, position, draggedIds);
            return;
        }

        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }

        e.Handled = true;

        // The view model owns classification, Welcome/new-show handling, unsupported-file
        // reporting and the group-row rule: a Group target receives the audio as children,
        // anything else inserts after the drop target / selection.
        var targetId = (RowAt(position) ?? workspace.SelectedCue)?.Cue.Id;

        IReadOnlyList<global::Windows.Storage.IStorageItem> items;
        try
        {
            items = await e.DataView.GetStorageItemsAsync();
        }
        catch (Exception)
        {
            return;
        }

        if (!_loaded)
        {
            return;
        }

        var paths = items
            .Select(item => item.Path)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path!)
            .ToArray();
        if (paths.Length == 0)
        {
            return;
        }

        workspace.ImportFiles(paths, targetId);
    }

    private void UpdateDropHighlight(CueRowViewModel? target)
    {
        var item = target is not null
            ? CueGrid.ContainerFromItem(target) as ListViewItem
            : null;
        if (ReferenceEquals(_dropHighlightItem, item))
        {
            return;
        }

        ClearDropHighlight();
        if (item is null || target is null)
        {
            return;
        }

        _dropHighlightItem = item;
        if (target.Cue.IsGroup)
        {
            // Dropping onto a Group appends inside it: fill the entire row.
            item.Background = DropTargetFillBrush;
            item.BorderBrush = DropTargetBorderBrush;
            item.BorderThickness = new Thickness(1);
        }
        else
        {
            // Dropping onto a normal row inserts before it: show a top insertion rule.
            item.BorderBrush = DropTargetBorderBrush;
            item.BorderThickness = new Thickness(0, 2, 0, 0);
        }
    }

    private void ClearDropHighlight()
    {
        if (_dropHighlightItem is null)
        {
            return;
        }

        var item = _dropHighlightItem;
        _dropHighlightItem = null;
        item.BorderBrush = null;
        item.BorderThickness = new Thickness(0);
        var index = CueGrid.IndexFromContainer(item);
        item.Background = index >= 0 && index % 2 == 1 ? RowAlternateBrush : RowBackgroundBrush;
    }

    private void DropCueRows(WorkspaceViewModel workspace, Point position, string[] cueIds)
    {
        if (!workspace.CanReorderCues)
        {
            return;
        }

        var target = RowAt(position);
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

    private void OnPlaybackTick(object? sender, EventArgs e)
    {
        if (_durationBars.Count == 0)
        {
            return;
        }

        var runningById = _subscribedWorkspace?.RunningById;
        if (runningById is null)
        {
            return;
        }

        foreach (var bar in _durationBars.ToArray())
        {
            if (!bar.IsLoaded)
            {
                _durationBars.Remove(bar);
                continue;
            }

            UpdateDurationBar(bar, runningById);
        }
    }

    private static void UpdateDurationBar(
        CueDurationBar bar,
        IReadOnlyDictionary<string, RunningDto> runningById)
    {
        if (!string.IsNullOrEmpty(bar.CueId)
            && runningById.TryGetValue(bar.CueId, out var run)
            && run.Progress >= 0)
        {
            bar.SetProgress(run.Progress, run.Paused);
            return;
        }

        bar.SetProgress(0, false);
    }

    // MARK: - Row backgrounds and hit testing

    private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.ItemContainer is not ListViewItem item)
        {
            return;
        }

        // The WPF DataGrid alternated two row shades. ListView has no alternation index, so
        // the container is repainted whenever it is bound to a row.
        if (!ReferenceEquals(_dropHighlightItem, item))
        {
            item.BorderBrush = null;
            item.BorderThickness = new Thickness(0);
            item.Background = args.ItemIndex % 2 == 1 ? RowAlternateBrush : RowBackgroundBrush;
        }
    }

    private CueRowViewModel? RowAt(DependencyObject? element) => FindRow(element);

    private CueRowViewModel? RowAt(Point localPoint)
    {
        // VisualTreeHelper.FindElementsInHostCoordinates expects window/root coordinates,
        // while ContextRequested and DragEventArgs return coordinates relative to CueGrid.
        Point hostPoint;
        try
        {
            hostPoint = CueGrid.TransformToVisual(null).TransformPoint(localPoint);
        }
        catch (Exception)
        {
            hostPoint = localPoint;
        }

        foreach (var element in VisualTreeHelper.FindElementsInHostCoordinates(hostPoint, CueGrid))
        {
            var row = FindRow(element);
            if (row is not null)
            {
                return row;
            }
        }

        return null;
    }

    private static CueRowViewModel? FindRow(DependencyObject? element)
    {
        for (var depth = 0; depth < MaxTreeDepth && element is not null; depth++)
        {
            if (element is ListViewItem item)
            {
                return (item.Content as CueRowViewModel) ?? (item.DataContext as CueRowViewModel);
            }

            element = VisualTreeHelper.GetParent(element);
        }

        return null;
    }
}

/// <summary>
/// Resolves palette brushes from the app resource dictionaries, with the frozen WPF colours as
/// a fallback for design-time or a resource dictionary that has not loaded yet.
/// </summary>
internal static class CueListTheme
{
    public static Brush ResolveBrush(string key, byte red, byte green, byte blue)
    {
        if (Application.Current?.Resources is { } resources
            && resources.TryGetValue(key, out var value)
            && value is Brush brush)
        {
            return brush;
        }

        return new SolidColorBrush(global::Windows.UI.Color.FromArgb(0xFF, red, green, blue));
    }
}

/// <summary>Boolean to <see cref="Visibility"/>; used by the flagged marker.</summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
        => value is true ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => value is Visibility.Visible;
}

/// <summary>
/// Indents a cue name by its model depth. <c>CueRowViewModel</c> exposes <c>Depth</c>, and the
/// row template binds <c>Cue.Depth</c> straight from the model, so a converter keeps the
/// template declarative.
/// </summary>
public sealed class DepthToThicknessConverter : IValueConverter
{
    private const double IndentPerLevel = 14;

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        var depth = value is uint levels ? levels : 0u;
        return new Thickness(depth * IndentPerLevel, 0, 0, 0);
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotSupportedException();
}

/// <summary>
/// Status glyph colour. The WPF template used trigger order, so the last matching state wins:
/// broken, then paused, then running, then standby.
/// </summary>
public sealed class StatusGlyphBrushConverter : IValueConverter
{
    private static readonly Brush StandbyBrush = CueListTheme.ResolveBrush("AccentBrush", 0x0A, 0x84, 0xFF);
    private static readonly Brush RunningBrush = CueListTheme.ResolveBrush("SuccessBrush", 0x30, 0xD1, 0x58);
    private static readonly Brush PausedBrush = CueListTheme.ResolveBrush("WarningBrush", 0xFF, 0x9F, 0x0A);
    private static readonly Brush BrokenBrush = CueListTheme.ResolveBrush("ErrorBrush", 0xFF, 0x45, 0x3A);
    private static readonly Brush DefaultBrush = CueListTheme.ResolveBrush("TextPrimaryBrush", 0xF5, 0xF5, 0xF7);

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is not CueRowViewModel row)
        {
            return DefaultBrush;
        }

        if (row.IsBroken)
        {
            return BrokenBrush;
        }

        if (row.IsPaused)
        {
            return PausedBrush;
        }

        if (row.IsRunning)
        {
            return RunningBrush;
        }

        return row.IsStandby ? StandbyBrush : DefaultBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotSupportedException();
}

/// <summary>Status glyph tooltip with the same precedence as the colour converter.</summary>
public sealed class StatusTooltipConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is not CueRowViewModel row)
        {
            return null!;
        }

        if (row.IsBroken)
        {
            return "Broken or missing target";
        }

        if (row.IsPaused)
        {
            return "Paused";
        }

        if (row.IsRunning)
        {
            return "Running";
        }

        return row.IsStandby ? "Standby" : null!;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotSupportedException();
}

/// <summary>Group rows use a semibold name, as in the WPF template.</summary>
public sealed class GroupFontWeightConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
        => value is true ? FontWeights.SemiBold : FontWeights.Normal;

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotSupportedException();
}

/// <summary>Maps cue kinds to Fluent UI System Icons so the list matches CueToolsBar.</summary>
public sealed class KindToFluentIconConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) => value switch
    {
        KindDto.Audio => Icon.MusicNote2,
        KindDto.Fade => Icon.DataLine,
        KindDto.Group => Icon.Folder,
        KindDto.Wait => Icon.Timer,
        KindDto.Control => Icon.ToggleMultiple,
        KindDto.Network => Icon.Globe,
        KindDto.Midi => Icon.Midi,
        KindDto.Memo => Icon.Note,
        _ => Icon.Note,
    };

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotSupportedException();
}
