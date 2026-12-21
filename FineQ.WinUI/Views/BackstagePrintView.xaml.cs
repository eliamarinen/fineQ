#nullable enable

using System;
using FineQ.Windows.Services;
using FineQ.Windows.ViewModels;
using FineQ_WinUI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FineQ.Windows.Views;

/// <summary>
/// Cue-sheet print preview and options panel hosted inside <see cref="BackstageView"/>.
/// Registers <see cref="ShowPrintService"/> while loaded against the main window HWND.
/// </summary>
public sealed partial class BackstagePrintView : UserControl
{
    private const double PreviewScale = 0.72;

    private readonly ShowPrintService _printService = new();
    private WorkspaceViewModel? _viewModel;
    private bool _isLoaded;
    private bool _printing;

    public BackstagePrintView()
    {
        InitializeComponent();

        DataContextChanged += (_, _) =>
        {
            _viewModel = DataContext as WorkspaceViewModel ?? App.Workspace;
            if (_isLoaded)
            {
                RefreshPreview();
            }
        };
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public void RefreshPreview()
    {
        var workspace = _viewModel ?? App.Workspace;
        PreviewPagesPanel.Children.Clear();
        ClearError();

        if (workspace is null)
        {
            PageSummaryText.Text = "No show loaded";
            return;
        }

        var options = CurrentOptions();
        var pages = ShowPrintService.BuildPages(workspace, options);
        for (var i = 0; i < pages.Count; i++)
        {
            var scaled = new Viewbox
            {
                Width = Math.Round(ShowPrintService.DefaultPageWidth * PreviewScale),
                Height = Math.Round(ShowPrintService.DefaultPageHeight * PreviewScale),
                Stretch = Stretch.Uniform,
                Child = pages[i],
            };

            PreviewPagesPanel.Children.Add(new Border
            {
                BorderBrush = Application.Current.Resources.TryGetValue("CardStrokeColorDefaultBrush", out var stroke)
                    && stroke is Brush borderBrush
                        ? borderBrush
                        : null,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(2),
                Child = scaled,
            });
        }

        PageSummaryText.Text = pages.Count == 1
            ? $"1 page · {workspace.Cues.Count} {(workspace.Cues.Count == 1 ? "cue" : "cues")}"
            : $"{pages.Count} pages · {workspace.Cues.Count} {(workspace.Cues.Count == 1 ? "cue" : "cues")}";
    }

    public async void TriggerPrint()
    {
        if (_printing)
        {
            return;
        }

        if (!_printService.IsRegistered)
        {
            EnsureRegistered();
        }

        _printing = true;
        PrintButton.IsEnabled = false;
        ClearError();
        try
        {
            var error = await _printService.ShowPrintDialogAsync();
            if (!string.IsNullOrEmpty(error))
            {
                ShowError(error);
            }
        }
        finally
        {
            _printing = false;
            PrintButton.IsEnabled = true;
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = true;
        _viewModel = DataContext as WorkspaceViewModel ?? App.Workspace;
        EnsureRegistered();
        RefreshPreview();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = false;
        _printService.Unregister();
    }

    private void EnsureRegistered()
    {
        if (_printService.IsRegistered || App.Window is not MainWindow window)
        {
            return;
        }

        _printService.Register(
            window,
            PrintVisualHost,
            () => _viewModel ?? App.Workspace,
            CurrentOptions);
    }

    private CueSheetPrintOptions CurrentOptions() => new(
        IncludeNotes: IncludeNotesCheck.IsChecked == true,
        IncludeTiming: IncludeTimingCheck.IsChecked == true,
        IncludeTarget: IncludeTargetCheck.IsChecked == true,
        IncludeWarnings: IncludeWarningsCheck.IsChecked == true);

    private void OnOptionChanged(object sender, RoutedEventArgs e)
    {
        if (_isLoaded)
        {
            RefreshPreview();
        }
    }

    private void OnPrintClick(object sender, RoutedEventArgs e) => TriggerPrint();

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void ClearError()
    {
        ErrorText.Text = string.Empty;
        ErrorText.Visibility = Visibility.Collapsed;
    }
}
