using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading.Tasks;
using FineQ_WinUI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace FineQ.Windows.Views;

/// <summary>
/// Standalone splash window built on <see cref="WinUIEx.SplashScreen"/> for
/// unpackaged WinUI 3 startup. Runs core composition inside <see cref="OnLoading"/>
/// and holds briefly so the native Fluent backdrop and progress bar never flash.
/// </summary>
public sealed partial class LaunchSplashWindow : WinUIEx.SplashScreen
{
    private const double SplashWidth = 480;
    private const double SplashHeight = 320;
    private static readonly TimeSpan MinimumDwell = TimeSpan.FromMilliseconds(450);

    public LaunchSplashWindow() : base(typeof(WelcomeWindow))
    {
        InitializeComponent();
        Width = SplashWidth;
        Height = SplashHeight;

        if (MicaController.IsSupported())
        {
            SystemBackdrop = new MicaBackdrop();
        }
        else if (Application.Current.Resources.TryGetValue(
                     "ApplicationPageBackgroundThemeBrush",
                     out var pageBackground)
                 && pageBackground is Brush brush)
        {
            SplashRoot.Background = brush;
        }

        FineQ.Windows.Services.WindowIconHelper.Apply(this);
        VersionText.Text = "Version " + ResolveVersion();
        BuildText.Text = "Build " + ResolveBuild();
    }

    protected override async Task OnLoading()
    {
        var started = Stopwatch.StartNew();
        try
        {
            if (App.Current is App app)
            {
                await app.ComposeCoreAsync(UpdateProgress);
            }
        }
        catch (Exception error)
        {
            if (App.Current is App app)
            {
                app.ReportStartupFailure(error);
            }

            return;
        }

        UpdateProgress("Ready", 100);
        var remaining = MinimumDwell - started.Elapsed;
        if (remaining > TimeSpan.Zero)
        {
            await Task.Delay(remaining);
        }
    }

    private void UpdateProgress(string message, double percent)
    {
        var clamped = Math.Clamp(percent, 0, 100);

        void Apply()
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                StatusText.Text = message;
            }

            LoadingBar.Value = clamped;
            PercentText.Text = $"{Math.Round(clamped):0}%";
        }

        if (DispatcherQueue is { HasThreadAccess: false } queue)
        {
            queue.TryEnqueue(Apply);
            return;
        }

        Apply();
    }

    private static string ResolveVersion()
    {
        try
        {
            var assembly = typeof(LaunchSplashWindow).Assembly;
            var informational = assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion;

            if (!string.IsNullOrWhiteSpace(informational))
            {
                var plus = informational.IndexOf('+');
                if (plus >= 0)
                {
                    informational = informational.Substring(0, plus);
                }

                return informational;
            }

            var version = assembly.GetName().Version;
            if (version is not null)
            {
                return version.Major + "." + version.Minor + "." + Math.Max(0, version.Build);
            }
        }
        catch (Exception)
        {
            // Fall through to the default version.
        }

        return "0.1.0";
    }

    private static string ResolveBuild()
    {
        try
        {
            var version = typeof(LaunchSplashWindow).Assembly.GetName().Version;
            if (version is not null)
            {
                var build = version.Build > 0 ? version.Build : version.Revision;
                if (build > 0)
                {
                    return build.ToString();
                }
            }
        }
        catch (Exception)
        {
            // Fall through to the default build.
        }

        return "1";
    }
}
