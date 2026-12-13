using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using FineQ.Windows.ViewModels;

namespace FineQ.Windows.Views;

/// <summary>
/// Inline inspector host. Picks the cue to edit from <see cref="WorkspaceViewModel.EditingCue"/>
/// first and the current selection second, then hands it to <see cref="CueEditorView"/>.
/// The editor itself owns no show state; it reads snapshots and writes through the Core
/// update commands exposed by the workspace.
/// </summary>
public sealed partial class InspectorView : UserControl
{
    private WorkspaceViewModel? _workspace;

    public InspectorView()
    {
        InitializeComponent();

        Loaded += (_, _) => Attach(ResolveWorkspace());
        DataContextChanged += (_, _) => Attach(ResolveWorkspace());
        Unloaded += (_, _) => Attach(null);
    }

    private WorkspaceViewModel? ResolveWorkspace()
        => DataContext as WorkspaceViewModel ?? FineQ_WinUI.App.Workspace;

    private void Attach(WorkspaceViewModel? workspace)
    {
        if (ReferenceEquals(_workspace, workspace))
        {
            UpdateTarget();
            return;
        }

        if (_workspace is not null)
        {
            _workspace.PropertyChanged -= Workspace_PropertyChanged;
        }

        _workspace = workspace;
        if (_workspace is not null)
        {
            _workspace.PropertyChanged += Workspace_PropertyChanged;
        }

        UpdateTarget();
    }

    private void Workspace_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        var name = e.PropertyName;
        if (string.IsNullOrEmpty(name)
            || name == nameof(WorkspaceViewModel.SelectedCue)
            || name == nameof(WorkspaceViewModel.EditingCue)
            || name == nameof(WorkspaceViewModel.Snapshot)
            || name == nameof(WorkspaceViewModel.ShowMode))
        {
            UpdateTarget();
        }
    }

    private void UpdateTarget()
    {
        if (_workspace is null)
        {
            Editor.Cue = null;
            SetEmptyState("Select a cue to inspect and edit.");
            return;
        }

        var cue = _workspace.EditingCue ?? _workspace.SelectedCue?.Cue;
        Editor.Cue = cue;
        Editor.IsReadOnly = _workspace.ShowMode;

        if (cue is null)
        {
            SetEmptyState(_workspace.ShowMode
                ? "Show Mode. Select a cue to inspect it; editing is disabled."
                : "Select a cue to inspect and edit.");
        }
        else
        {
            Editor.Visibility = Visibility.Visible;
            EmptyText.Visibility = Visibility.Collapsed;
        }
    }

    private void SetEmptyState(string message)
    {
        Editor.Visibility = Visibility.Collapsed;
        EmptyText.Text = message;
        EmptyText.Visibility = Visibility.Visible;
    }
}
