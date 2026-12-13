using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using FineQ.Windows.ViewModels;

namespace FineQ.Windows.Views;

/// <summary>
/// Cue list: read-only grid bound to <c>Cues</c>/<c>SelectedCue</c>, with the row context menu,
/// file drag/drop and double-click editing. All show state lives in the inherited
/// <see cref="WorkspaceViewModel"/>; this view only translates pointer/file gestures into its
/// commands and import entry point.
/// </summary>
/// <remarks>
/// No operator key bindings are added here. Unhandled keys bubble to MainWindow, which matches
/// them through <c>Services.KeyboardBindings</c> and executes view-model commands; the DataGrid
/// keeps its standard navigation. Hard-coding GO/Panic/etc. here would bypass remapping.
/// </remarks>
public partial class CueListView : UserControl
{
    private CueRowViewModel? _contextCue;

    public CueListView()
    {
        InitializeComponent();
    }

    private WorkspaceViewModel? Workspace => DataContext as WorkspaceViewModel;

    private void OnPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Commands act on SelectedCue, so right-click selects the row first. This also makes
        // Pause/Stop apply to the clicked running cue rather than whatever was selected.
        _contextCue = RowAt(e.GetPosition(CueGrid));
        if (_contextCue != null)
        {
            CueGrid.SelectedItem = _contextCue;
            CueGrid.Focus();
        }
    }

    private void OnContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        // Keyboard-invoked menus (Shift+F10) have no right-click target; fall back to selection.
        var row = _contextCue ?? CueGrid.SelectedItem as CueRowViewModel;
        if (row is null)
        {
            e.Handled = true;
            return;
        }

        CueGrid.SelectedItem = row;
        _contextCue = null;
    }

    private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (RowAt(e.GetPosition(CueGrid)) is null)
        {
            return;
        }

        var workspace = Workspace;
        if (workspace is null || workspace.ShowMode)
        {
            return;
        }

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

    private void OnDragOver(object sender, DragEventArgs e)
    {
        var allowed = Workspace is { ShowMode: false }
            && e.Data.GetDataPresent(DataFormats.FileDrop);

        e.Effects = allowed ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        var workspace = Workspace;
        if (workspace is null || workspace.ShowMode)
        {
            return;
        }

        var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
        if (paths is null || paths.Length == 0)
        {
            return;
        }

        e.Handled = true;

        // CUE-ROW REORDER HOOK
        // The contract exposes only step-wise MoveCueUpCommand/MoveCueDownCommand, not a
        // reorder-to-drop-target command, so cue-row drag is intentionally not started here.
        // When WorkspaceViewModel adds one (for example MoveCueToCommand, or
        // ReorderCue(sourceId, targetId, asChild)), start a DragDrop from a PreviewMouseMove
        // handler using a private "FineQ.CueRow" data format and handle that format here,
        // before the file branch. Never splice Cues locally: this view must not become a
        // second state store.

        // The view model owns classification, Welcome/new-show handling, unsupported-file
        // reporting and the group-row rule: a Group target receives the audio as children,
        // anything else inserts after the drop target / selection.
        var targetId = (RowAt(e.GetPosition(CueGrid)) ?? workspace.SelectedCue)?.Cue.Id;
        workspace.ImportFiles(paths, targetId);
    }

    private CueRowViewModel? RowAt(Point point)
    {
        var element = CueGrid.InputHitTest(point) as DependencyObject;
        while (element != null && !(element is DataGridRow))
        {
            element = element is Visual
                ? VisualTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);
        }

        return (element as DataGridRow)?.Item as CueRowViewModel;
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
