using System;
using System.Windows.Input;
using FineQ.Windows.Services;
using FineQ_WinUI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;

namespace FineQ.Windows.Views;

/// <summary>
/// Standalone start window hosting <see cref="WelcomeView"/>. Owned by <see cref="App"/>
/// until a show is created or opened, at which point <see cref="MainWindow"/> takes over
/// and this window closes.
/// </summary>
public sealed partial class WelcomeWindow : Window
{
    private const int DefaultWidth = 920;
    private const int DefaultHeight = 600;
    private const int MinWidth = 740;
    private const int MinHeight = 480;

    private bool _initialSizeApplied;
    private bool _prepared;

    public WelcomeWindow()
    {
        InitializeComponent();

        Title = "fineQ";
        if (MicaController.IsSupported())
        {
            SystemBackdrop = new MicaBackdrop();
        }
        else if (Application.Current.Resources.TryGetValue(
                     "ApplicationPageBackgroundThemeBrush",
                     out var pageBackground)
                 && pageBackground is Brush brush)
        {
            WindowRoot.Background = brush;
        }

        WindowIconHelper.Apply(this);
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        Activated += OnWindowActivated;

        // Wait for Loaded so XamlRoot reports the display's real DPI before sizing.
        WindowRoot.Loaded += (_, _) => ApplyInitialSize();
        WindowRoot.AddHandler(
            UIElement.PreviewKeyDownEvent,
            new KeyEventHandler(OnPreviewKeyDown),
            handledEventsToo: false);
    }

    internal void PrepareWelcome()
    {
        if (_prepared)
        {
            return;
        }

        var workspace = App.Workspace;
        if (workspace is null)
        {
            return;
        }

        WelcomeHost.Content = new WelcomeView { DataContext = workspace };
        _prepared = true;
    }

    private void ApplyInitialSize()
    {
        if (_initialSizeApplied)
        {
            return;
        }

        _initialSizeApplied = true;
        try
        {
            var scale = WindowRoot.XamlRoot?.RasterizationScale ?? 1.0;
            if (scale <= 0)
            {
                scale = 1.0;
            }

            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
            var work = area.WorkArea;
            var workWidthDip = work.Width / scale;
            var workHeightDip = work.Height / scale;

            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                var minWidthDip = Math.Min(MinWidth, (int)Math.Floor(workWidthDip));
                var minHeightDip = Math.Min(MinHeight, (int)Math.Floor(workHeightDip));
                presenter.PreferredMinimumWidth = (int)Math.Ceiling(Math.Max(1, minWidthDip) * scale);
                presenter.PreferredMinimumHeight = (int)Math.Ceiling(Math.Max(1, minHeightDip) * scale);
            }

            var width = (int)Math.Round(Math.Min(workWidthDip, DefaultWidth) * scale);
            var height = (int)Math.Round(Math.Min(workHeightDip, DefaultHeight) * scale);
            var x = work.X + Math.Max(0, (work.Width - width) / 2);
            var y = work.Y + Math.Max(0, (work.Height - height) / 2);

            AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
        }
        catch (Exception)
        {
            // Sizing is best-effort; never block the start window from opening.
        }
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        var key = args.WindowActivationState == WindowActivationState.Deactivated
            ? "TextFillColorTertiaryBrush"
            : "TextFillColorPrimaryBrush";
        if (Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush)
        {
            TitleBarText.Foreground = brush;
        }
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled || e.KeyStatus.RepeatCount > 1 || IsTextEntryFocused())
        {
            return;
        }

        var workspace = App.Workspace;
        if (workspace is null)
        {
            return;
        }

        var modifiers = KeyChord.GetCurrentModifiers();
        if (modifiers != KeyModifiers.Control)
        {
            return;
        }

        ICommand? command = e.Key switch
        {
            VirtualKey.N => workspace.NewCommand,
            VirtualKey.O => workspace.OpenCommand,
            (VirtualKey)0xBC => workspace.ShowSettingsCommand, // Ctrl+,
            _ => null,
        };

        if (command is not null && command.CanExecute(null))
        {
            command.Execute(null);
            e.Handled = true;
        }
    }

    private static bool IsTextEntryFocused()
    {
        var element = FocusManager.GetFocusedElement() as DependencyObject;
        while (element is not null)
        {
            if (element is TextBox or PasswordBox or RichEditBox or ComboBox or AutoSuggestBox)
            {
                return true;
            }

            element = VisualTreeHelper.GetParent(element);
        }

        return false;
    }
}
