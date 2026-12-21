#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using FineQ.Windows.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Printing;
using Windows.Foundation;
using Windows.Graphics.Printing;
using Windows.UI;
using WinRT.Interop;

namespace FineQ.Windows.Services;

/// <summary>Display options controlling what appears on a printed fineQ cue sheet.</summary>
internal sealed record CueSheetPrintOptions(
    bool IncludeNotes = true,
    bool IncludeTiming = true,
    bool IncludeTarget = true,
    bool IncludeWarnings = true);

/// <summary>
/// Builds formatted, light-background cue-sheet pages and bridges them to the Windows
/// <see cref="PrintManagerInterop"/> pipeline so unpackaged WinUI 3 windows can preview
/// and print (including Microsoft Print to PDF).
/// </summary>
internal sealed class ShowPrintService
{
    public const double DefaultPageWidth = 816;   // 8.5 in at 96 DPI
    public const double DefaultPageHeight = 1056; // 11 in at 96 DPI

    private const double DefaultMargin = 48;
    private const double HeaderHeight = 76;
    private const double TableHeaderHeight = 28;
    private const double FooterHeight = 28;
    private const double BaseRowHeight = 28;
    private const double NotesLineHeight = 16;
    private const double NotesCharsPerLine = 92;

    private static readonly SolidColorBrush PageBackground = Brush(0xFF, 0xFF, 0xFF);
    private static readonly SolidColorBrush InkPrimary = Brush(0x11, 0x18, 0x27);
    private static readonly SolidColorBrush InkSecondary = Brush(0x4B, 0x55, 0x63);
    private static readonly SolidColorBrush InkMuted = Brush(0x6B, 0x72, 0x80);
    private static readonly SolidColorBrush HairlineBrush = Brush(0xD1, 0xD5, 0xDB);
    private static readonly SolidColorBrush TableHeaderBrush = Brush(0xF3, 0xF4, 0xF6);
    private static readonly SolidColorBrush WarningInk = Brush(0xB4, 0x53, 0x09);
    private static readonly SolidColorBrush BrokenInk = Brush(0xB9, 0x1C, 0x1C);
    private static readonly SolidColorBrush StripeBrush = Brush(0xF9, 0xFA, 0xFB);

    private readonly List<UIElement> _printPages = new();

    private Window? _window;
    private PrintManager? _printManager;
    private PrintDocument? _printDocument;
    private IPrintDocumentSource? _printDocumentSource;
    private Panel? _visualHost;
    private Func<WorkspaceViewModel?>? _workspaceProvider;
    private Func<CueSheetPrintOptions>? _optionsProvider;

    public bool IsRegistered => _printManager is not null && _printDocument is not null;

    /// <summary>
    /// Registers <see cref="PrintDocument"/> against the window's HWND. <paramref name="visualHost"/>
    /// must remain in the live visual tree so WinUI lays out and shapes text before printing.
    /// </summary>
    public void Register(
        Window window,
        Panel visualHost,
        Func<WorkspaceViewModel?> workspaceProvider,
        Func<CueSheetPrintOptions> optionsProvider)
    {
        if (IsRegistered)
        {
            Unregister();
        }

        _window = window ?? throw new ArgumentNullException(nameof(window));
        _visualHost = visualHost ?? throw new ArgumentNullException(nameof(visualHost));
        _workspaceProvider = workspaceProvider ?? throw new ArgumentNullException(nameof(workspaceProvider));
        _optionsProvider = optionsProvider ?? throw new ArgumentNullException(nameof(optionsProvider));

        var hwnd = WindowNative.GetWindowHandle(window);
        if (hwnd == 0)
        {
            return;
        }

        _printManager = PrintManagerInterop.GetForWindow(hwnd);
        _printManager.PrintTaskRequested += OnPrintTaskRequested;

        _printDocument = new PrintDocument();
        _printDocumentSource = _printDocument.DocumentSource;
        _printDocument.Paginate += OnPaginate;
        _printDocument.GetPreviewPage += OnGetPreviewPage;
        _printDocument.AddPages += OnAddPages;
    }

    public void Unregister()
    {
        if (_printDocument is not null)
        {
            _printDocument.Paginate -= OnPaginate;
            _printDocument.GetPreviewPage -= OnGetPreviewPage;
            _printDocument.AddPages -= OnAddPages;
            _printDocument = null;
            _printDocumentSource = null;
        }

        if (_printManager is not null)
        {
            _printManager.PrintTaskRequested -= OnPrintTaskRequested;
            _printManager = null;
        }

        _printPages.Clear();
        _visualHost?.Children.Clear();
        _visualHost = null;
        _window = null;
        _workspaceProvider = null;
        _optionsProvider = null;
    }

    /// <summary>
    /// Opens the system print dialog for the registered window. Returns <c>null</c> on success
    /// or a user-facing error message when printing is unavailable.
    /// </summary>
    public async Task<string?> ShowPrintDialogAsync()
    {
        if (_window is null || !IsRegistered)
        {
            return "Printing is not ready for this window yet.";
        }

        if (!PrintManager.IsSupported())
        {
            return "Printing is not supported on this device.";
        }

        try
        {
            var hwnd = WindowNative.GetWindowHandle(_window);
            if (hwnd == 0)
            {
                return "Couldn’t find the window handle for printing.";
            }

            await PrintManagerInterop.ShowPrintUIForWindowAsync(hwnd);
            return null;
        }
        catch (Exception ex)
        {
            return "Couldn’t open the print dialog: " + ex.Message;
        }
    }

    /// <summary>Builds paginated white-paper cue-sheet pages suitable for preview or print.</summary>
    public static List<UIElement> BuildPages(
        WorkspaceViewModel workspace,
        CueSheetPrintOptions options,
        double pageWidth = DefaultPageWidth,
        double pageHeight = DefaultPageHeight,
        Thickness? margins = null)
    {
        var pad = margins ?? new Thickness(DefaultMargin);
        var contentHeight = Math.Max(200, pageHeight - pad.Top - pad.Bottom);
        var bodyCapacity = Math.Max(60, contentHeight - HeaderHeight - TableHeaderHeight - FooterHeight);

        var rows = workspace.Cues.ToList();
        var warningCount = rows.Count(r => r.IsBroken || r.Cue.Warnings.Length > 0);
        var title = string.IsNullOrWhiteSpace(workspace.Title) ? "Untitled Show" : workspace.Title;
        var filePath = workspace.Snapshot?.FilePath;
        var printedAt = DateTime.Now.ToString("g", CultureInfo.CurrentCulture);

        var slices = PaginateRows(rows, options, bodyCapacity);
        var totalPages = slices.Count;
        var pages = new List<UIElement>(totalPages);

        for (var i = 0; i < totalPages; i++)
        {
            pages.Add(BuildPageVisual(
                title,
                filePath,
                printedAt,
                rows.Count,
                warningCount,
                slices[i],
                options,
                i + 1,
                totalPages,
                pageWidth,
                pageHeight,
                pad));
        }

        return pages;
    }

    private void OnPrintTaskRequested(PrintManager sender, PrintTaskRequestedEventArgs args)
    {
        var workspace = _workspaceProvider?.Invoke();
        var showTitle = string.IsNullOrWhiteSpace(workspace?.Title)
            ? "fineQ Cue Sheet"
            : $"{workspace.Title} — Cue Sheet";

        var source = _printDocumentSource;
        args.Request.CreatePrintTask(showTitle, sourceRequested =>
        {
            if (source is not null)
            {
                sourceRequested.SetSource(source);
            }
        });
    }

    private void OnPaginate(object sender, PaginateEventArgs e)
    {
        if (_printDocument is null || _visualHost is null)
        {
            return;
        }

        var workspace = _workspaceProvider?.Invoke();
        var options = _optionsProvider?.Invoke() ?? new CueSheetPrintOptions();
        _printPages.Clear();
        _visualHost.Children.Clear();

        var pageWidth = DefaultPageWidth;
        var pageHeight = DefaultPageHeight;
        var margins = new Thickness(DefaultMargin);

        var description = e.PrintTaskOptions.GetPageDescription(0);
        if (description.PageSize.Width > 0 && description.PageSize.Height > 0)
        {
            pageWidth = description.PageSize.Width;
            pageHeight = description.PageSize.Height;
            var rect = description.ImageableRect;
            if (rect.Width > 0 && rect.Height > 0)
            {
                margins = new Thickness(
                    Math.Max(DefaultMargin * 0.75, rect.Left),
                    Math.Max(DefaultMargin * 0.75, rect.Top),
                    Math.Max(DefaultMargin * 0.75, pageWidth - rect.Right),
                    Math.Max(DefaultMargin * 0.75, pageHeight - rect.Bottom));
            }
        }

        if (workspace is not null)
        {
            var pages = BuildPages(workspace, options, pageWidth, pageHeight, margins);
            foreach (var page in pages)
            {
                _printPages.Add(page);
                _visualHost.Children.Add(page);
                page.Measure(new Size(pageWidth, pageHeight));
                page.Arrange(new Rect(0, 0, pageWidth, pageHeight));
            }

            _visualHost.UpdateLayout();
        }

        _printDocument.SetPreviewPageCount(Math.Max(1, _printPages.Count), PreviewPageCountType.Final);
    }

    private void OnGetPreviewPage(object sender, GetPreviewPageEventArgs e)
    {
        if (_printDocument is null || e.PageNumber < 1 || e.PageNumber > _printPages.Count)
        {
            return;
        }

        _printDocument.SetPreviewPage(e.PageNumber, _printPages[e.PageNumber - 1]);
    }

    private void OnAddPages(object sender, AddPagesEventArgs e)
    {
        if (_printDocument is null)
        {
            return;
        }

        foreach (var page in _printPages)
        {
            _printDocument.AddPage(page);
        }

        _printDocument.AddPagesComplete();
    }

    private static List<List<CueRowViewModel>> PaginateRows(
        IReadOnlyList<CueRowViewModel> rows,
        CueSheetPrintOptions options,
        double bodyCapacity)
    {
        var pages = new List<List<CueRowViewModel>>();
        if (rows.Count == 0)
        {
            pages.Add(new List<CueRowViewModel>());
            return pages;
        }

        var current = new List<CueRowViewModel>();
        double used = 0;

        foreach (var row in rows)
        {
            var rowHeight = EstimateRowHeight(row, options);
            if (current.Count > 0 && used + rowHeight > bodyCapacity)
            {
                pages.Add(current);
                current = new List<CueRowViewModel>();
                used = 0;
            }

            current.Add(row);
            used += rowHeight;
        }

        if (current.Count > 0)
        {
            pages.Add(current);
        }

        return pages;
    }

    private static double EstimateRowHeight(CueRowViewModel row, CueSheetPrintOptions options)
    {
        var height = BaseRowHeight;
        if (options.IncludeNotes && !string.IsNullOrWhiteSpace(row.Cue.Notes))
        {
            var rawLines = row.Cue.Notes.Split('\n');
            var wrappedLines = 0;
            foreach (var line in rawLines)
            {
                wrappedLines += Math.Max(1, (int)Math.Ceiling(line.Length / NotesCharsPerLine));
            }

            height += wrappedLines * NotesLineHeight + 4;
        }

        return height;
    }

    private static Border BuildPageVisual(
        string title,
        string? filePath,
        string printedAt,
        int totalCues,
        int warningCount,
        IReadOnlyList<CueRowViewModel> rows,
        CueSheetPrintOptions options,
        int pageNumber,
        int totalPages,
        double pageWidth,
        double pageHeight,
        Thickness margins)
    {
        var layout = new Grid { RowSpacing = 0 };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = BuildHeader(title, filePath, printedAt, totalCues, warningCount, pageNumber, totalPages);
        Grid.SetRow(header, 0);
        layout.Children.Add(header);

        var tableHeader = BuildTableHeader(options);
        Grid.SetRow(tableHeader, 1);
        layout.Children.Add(tableHeader);

        var body = new StackPanel { Orientation = Orientation.Vertical };
        if (rows.Count == 0)
        {
            body.Children.Add(new Border
            {
                Padding = new Thickness(12, 24, 12, 24),
                BorderBrush = HairlineBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = new TextBlock
                {
                    Text = "This show does not contain any cues yet.",
                    FontSize = 12,
                    Foreground = InkMuted,
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
            });
        }
        else
        {
            for (var i = 0; i < rows.Count; i++)
            {
                body.Children.Add(BuildCueRow(rows[i], options, i % 2 == 1));
            }
        }

        Grid.SetRow(body, 2);
        layout.Children.Add(body);

        var footer = BuildFooter(title, pageNumber, totalPages);
        Grid.SetRow(footer, 3);
        layout.Children.Add(footer);

        return new Border
        {
            Width = pageWidth,
            Height = pageHeight,
            Padding = margins,
            Background = PageBackground,
            Child = layout,
        };
    }

    private static FrameworkElement BuildHeader(
        string title,
        string? filePath,
        string printedAt,
        int totalCues,
        int warningCount,
        int pageNumber,
        int totalPages)
    {
        var stack = new StackPanel { Spacing = 4, Margin = new Thickness(0, 0, 0, 14) };

        var topRow = new Grid();
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleText = new TextBlock
        {
            Text = title,
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Foreground = InkPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(titleText, 0);
        topRow.Children.Add(titleText);

        var brandText = new TextBlock
        {
            Text = "fineQ Cue Sheet",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = InkMuted,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(12, 0, 0, 3),
        };
        Grid.SetColumn(brandText, 1);
        topRow.Children.Add(brandText);
        stack.Children.Add(topRow);

        var metaParts = new List<string>
        {
            totalCues == 1 ? "1 cue" : $"{totalCues} cues",
        };
        if (warningCount > 0)
        {
            metaParts.Add(warningCount == 1 ? "1 warning" : $"{warningCount} warnings");
        }
        metaParts.Add($"Printed {printedAt}");
        if (totalPages > 1)
        {
            metaParts.Add($"Page {pageNumber} of {totalPages}");
        }

        stack.Children.Add(new TextBlock
        {
            Text = string.Join("  ·  ", metaParts),
            FontSize = 11,
            Foreground = InkSecondary,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        if (!string.IsNullOrWhiteSpace(filePath))
        {
            stack.Children.Add(new TextBlock
            {
                Text = filePath,
                FontSize = 10,
                Foreground = InkMuted,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }

        stack.Children.Add(new Border
        {
            Height = 1.5,
            Margin = new Thickness(0, 6, 0, 0),
            Background = InkPrimary,
        });

        return stack;
    }

    private static Border BuildTableHeader(CueSheetPrintOptions options)
    {
        var grid = CreateRowGrid(options);
        AddHeaderCell(grid, 0, "#", HorizontalAlignment.Left);
        AddHeaderCell(grid, 1, "Cue", HorizontalAlignment.Left);
        AddHeaderCell(grid, 2, "Type", HorizontalAlignment.Left);
        var column = 3;
        if (options.IncludeTarget)
        {
            AddHeaderCell(grid, column++, "Target / Summary", HorizontalAlignment.Left);
        }

        if (options.IncludeTiming)
        {
            AddHeaderCell(grid, column++, "Pre", HorizontalAlignment.Right);
            AddHeaderCell(grid, column++, "Dur", HorizontalAlignment.Right);
            AddHeaderCell(grid, column++, "Post", HorizontalAlignment.Right);
            AddHeaderCell(grid, column++, "Cont", HorizontalAlignment.Center);
        }

        return new Border
        {
            Background = TableHeaderBrush,
            BorderBrush = HairlineBrush,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(6, 6, 6, 6),
            Child = grid,
        };
    }

    private static Border BuildCueRow(
        CueRowViewModel row,
        CueSheetPrintOptions options,
        bool alternate)
    {
        var container = new StackPanel { Spacing = 2 };
        var grid = CreateRowGrid(options);

        AddBodyCell(grid, 0, row.Number, InkSecondary, FontWeights.SemiBold, HorizontalAlignment.Left);

        var namePanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(Math.Min(4, row.Depth) * 14, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        namePanel.Children.Add(new TextBlock
        {
            Text = row.Name,
            FontSize = 11,
            FontWeight = row.IsGroup ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = InkPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });

        if (options.IncludeWarnings && (row.IsBroken || row.Cue.Warnings.Length > 0))
        {
            namePanel.Children.Add(new TextBlock
            {
                Text = row.IsBroken ? "BROKEN" : "WARN",
                FontSize = 9,
                FontWeight = FontWeights.SemiBold,
                Foreground = row.IsBroken ? BrokenInk : WarningInk,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        Grid.SetColumn(namePanel, 1);
        grid.Children.Add(namePanel);

        AddBodyCell(grid, 2, row.KindName, InkSecondary, FontWeights.Normal, HorizontalAlignment.Left);

        var column = 3;
        if (options.IncludeTarget)
        {
            AddBodyCell(grid, column++, row.Target, InkSecondary, FontWeights.Normal, HorizontalAlignment.Left);
        }

        if (options.IncludeTiming)
        {
            AddBodyCell(grid, column++, row.PreWaitText, InkSecondary, FontWeights.Normal, HorizontalAlignment.Right);
            AddBodyCell(grid, column++, row.DurationText, InkPrimary, FontWeights.Normal, HorizontalAlignment.Right);
            AddBodyCell(grid, column++, row.PostWaitText, InkSecondary, FontWeights.Normal, HorizontalAlignment.Right);
            AddBodyCell(grid, column++, row.ContinueGlyph, InkSecondary, FontWeights.Normal, HorizontalAlignment.Center);
        }

        container.Children.Add(grid);

        if (options.IncludeNotes && !string.IsNullOrWhiteSpace(row.Cue.Notes))
        {
            container.Children.Add(new TextBlock
            {
                Text = row.Cue.Notes.Trim(),
                FontSize = 10,
                Foreground = InkMuted,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(48 + Math.Min(4, row.Depth) * 14, 0, 12, 0),
            });
        }

        return new Border
        {
            Background = alternate ? StripeBrush : PageBackground,
            BorderBrush = HairlineBrush,
            BorderThickness = new Thickness(0, 0, 0, 0.75),
            Padding = new Thickness(6, 5, 6, 5),
            Child = container,
        };
    }

    private static FrameworkElement BuildFooter(string title, int pageNumber, int totalPages)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new TextBlock
        {
            Text = title,
            FontSize = 9.5,
            Foreground = InkMuted,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        var right = new TextBlock
        {
            Text = $"Page {pageNumber} of {totalPages}",
            FontSize = 9.5,
            Foreground = InkMuted,
        };
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);

        return new Border
        {
            Margin = new Thickness(0, 10, 0, 0),
            BorderBrush = HairlineBrush,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 6, 0, 0),
            Child = grid,
        };
    }

    private static Grid CreateRowGrid(CueSheetPrintOptions options)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.6, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });

        if (options.IncludeTarget)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
        }

        if (options.IncludeTiming)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        }

        return grid;
    }

    private static void AddHeaderCell(Grid grid, int column, string text, HorizontalAlignment alignment)
    {
        var cell = new TextBlock
        {
            Text = text,
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = InkSecondary,
            HorizontalAlignment = alignment,
        };
        Grid.SetColumn(cell, column);
        grid.Children.Add(cell);
    }

    private static void AddBodyCell(
        Grid grid,
        int column,
        string text,
        SolidColorBrush foreground,
        global::Windows.UI.Text.FontWeight weight,
        HorizontalAlignment alignment)
    {
        var cell = new TextBlock
        {
            Text = text,
            FontSize = 11,
            FontWeight = weight,
            Foreground = foreground,
            HorizontalAlignment = alignment,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(cell, column);
        grid.Children.Add(cell);
    }

    private static SolidColorBrush Brush(byte r, byte g, byte b) =>
        new(Color.FromArgb(0xFF, r, g, b));
}
