using System;
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FineQ.Windows.Views;

/// <summary>
/// Launch screen content shown while App composes the engine and the main window.
///
/// This is overlay content, not a second top-level window: App adds it as the topmost
/// child of the shell's root Grid, calls <see cref="Start"/>, keeps it visible for at
/// least 1.3 seconds, then calls <see cref="AllowClose"/> and removes it from the tree.
/// The overlay fills the window, so it blocks pointer input to the shell behind it
/// until App removes it.
/// </summary>
public sealed partial class LaunchScreen : UserControl
{
    private bool _started;
    private bool _closed;

    public LaunchScreen()
    {
        InitializeComponent();

        VersionText.Text = "Version " + ResolveVersion();
        BuildText.Text = "Build " + ResolveBuild();
    }

    /// <summary>True once <see cref="Start"/> has run.</summary>
    public bool IsStarted => _started;

    /// <summary>True once <see cref="AllowClose"/> has run.</summary>
    public bool IsClosing => _closed;

    /// <summary>
    /// Begins the activity pulse. Safe to call more than once. App should call this as
    /// soon as the overlay is in the visual tree so the first frame is animated.
    /// </summary>
    public void Start()
    {
        if (_started || _closed)
        {
            return;
        }

        _started = true;
        Visibility = Visibility.Visible;
        PulseBar.IsIndeterminate = true;
    }

    /// <summary>
    /// Stops the activity pulse and hides the overlay. App calls this after the minimum
    /// launch interval, then removes the control from its parent. Kept as the WinUI
    /// counterpart of the WPF LaunchScreen.AllowClose() call.
    /// </summary>
    public void AllowClose()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        PulseBar.IsIndeterminate = false;
        PulseBar.Value = 0;
        Visibility = Visibility.Collapsed;
    }

    private static string ResolveVersion()
    {
        try
        {
            var assembly = typeof(LaunchScreen).Assembly;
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
            var version = typeof(LaunchScreen).Assembly.GetName().Version;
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
