#nullable enable

using System;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using FineQ.Windows.Services;

namespace FineQ.Windows.Views;

/// <summary>
/// Report shown on the next launch after the crash reporter found a local crash report
/// from an earlier run or detected a missed heartbeat. It shows the stable error code, when
/// the run ended, the version and build, and the same redacted log excerpt as the error
/// window.
///
/// Public API for App:
/// <code>
/// var window = new CrashReportWindow(notice);  // notice from CrashReporter.TakeCrashReportNotice()
/// window.Activate();
/// </code>
/// Keep at most one instance and activate it again instead of stacking windows.
///
/// Nothing here uploads on its own. The Send report button appears only when anonymous
/// reporting is enabled, and the window never claims the report was delivered.
/// </summary>
public sealed partial class CrashReportWindow : Window
{
    private const int ExcerptLines = 40;
    private const int ClientWidth = 720;
    private const int ClientHeight = 580;

    internal CrashReportWindow(CrashReporter.CrashReportNotice notice)
    {
        InitializeComponent();
        ArgumentNullException.ThrowIfNull(notice);

        ConfigureWindow();

        CodeText.Text = CrashReporter.NormalizeErrorCode(notice.ErrorCode);
        WhenText.Text = FormatWhen(notice.OccurredAt);
        VersionText.Text = FormatVersion(notice);
        ReportText.Text = string.Equals(notice.Kind, "hang", StringComparison.Ordinal)
            ? "Local hang report kept on this PC"
            : "Local crash report kept on this PC";
        LogText.Text = AppLog.ReadExcerpt(ExcerptLines);

        UpdatePrivacy();
        Activated += (_, _) => UpdatePrivacy();
    }

    private void ConfigureWindow()
    {
        if (MicaController.IsSupported())
        {
            SystemBackdrop = new MicaBackdrop();
        }
        else if (Content is Microsoft.UI.Xaml.Controls.Panel root
                 && Application.Current.Resources.TryGetValue("ApplicationPageBackgroundThemeBrush", out var bg)
                 && bg is Brush brush)
        {
            root.Background = brush;
        }

        try
        {
            var appWindow = AppWindow;
            appWindow.ResizeClient(new global::Windows.Graphics.SizeInt32(ClientWidth, ClientHeight));

            var area = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary);
            var work = area.WorkArea;
            appWindow.MoveAndResize(new global::Windows.Graphics.RectInt32(
                work.X + Math.Max(0, (work.Width - ClientWidth) / 2),
                work.Y + Math.Max(0, (work.Height - ClientHeight) / 2),
                ClientWidth,
                ClientHeight));
        }
        catch (Exception error)
        {
            Debug.WriteLine("Could not size the crash report window: " + error.Message);
        }
    }

    private void UpdatePrivacy()
    {
        try
        {
            var consent = CrashReporter.Current.ConsentEnabled;
            SendButton.Visibility = consent ? Visibility.Visible : Visibility.Collapsed;
            PrivacyText.Text = consent
                ? "Anonymous reporting is on. Uploads happen in the background; this window cannot confirm delivery."
                : "Anonymous reporting is off. Nothing is uploaded. The report and log files stay on this PC.";
        }
        catch (Exception error)
        {
            Debug.WriteLine("Could not read the reporting preference: " + error.Message);
        }
    }

    private async void OnCopyClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await FineQ_WinUI.App.Clipboard.SetTextAsync(BuildDetails());
            ShowAction("Details copied to the clipboard.");
        }
        catch (Exception error)
        {
            Debug.WriteLine("Could not copy the crash report details: " + error.Message);
            ShowAction("Could not copy the details to the clipboard.");
        }
    }

    private void OnOpenLogsClick(object sender, RoutedEventArgs e)
    {
        ShowAction(AppLog.TryOpenLogsFolder()
            ? "Opened the logs folder."
            : "Could not open the logs folder.");
    }

    private void OnSendClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!CrashReporter.Current.ConsentEnabled)
            {
                UpdatePrivacy();
                ShowAction("Anonymous reporting is off, so nothing was sent.");
                return;
            }

            CrashReporter.Current.RequestSend();
            ShowAction("Upload requested. The report is queued and sent in the background.");
        }
        catch (Exception error)
        {
            Debug.WriteLine("Could not request an anonymous upload: " + error.Message);
            ShowAction("The upload could not be requested.");
        }
    }

    private void OnContinueClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private string BuildDetails()
    {
        var builder = new StringBuilder();
        builder.AppendLine("fineQ crash report");
        builder.AppendLine("Code: " + CodeText.Text);
        builder.AppendLine("When: " + WhenText.Text);
        builder.AppendLine("Version: " + VersionText.Text);
        builder.AppendLine("Report: " + ReportText.Text);
        builder.AppendLine("Reporting: " + (CrashReporter.Current.ConsentEnabled ? "on" : "off"));
        builder.AppendLine();
        builder.AppendLine("Recent events (redacted):");
        builder.AppendLine(LogText.Text);
        return builder.ToString();
    }

    private void ShowAction(string message)
    {
        ActionText.Text = message;
        ActionText.Visibility = Visibility.Visible;
    }

    private static string FormatWhen(string? occurredAt)
    {
        if (DateTimeOffset.TryParse(
                occurredAt,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var parsed))
        {
            return parsed.ToLocalTime().ToString("f", CultureInfo.CurrentCulture);
        }

        return "Unknown";
    }

    private static string FormatVersion(CrashReporter.CrashReportNotice notice)
    {
        var version = string.IsNullOrWhiteSpace(notice.AppVersion)
            ? CrashReporter.AppVersion
            : notice.AppVersion;
        var build = string.IsNullOrWhiteSpace(notice.AppBuild)
            ? CrashReporter.AppBuild
            : notice.AppBuild;

        return "fineQ " + version + " (build " + build + ")";
    }
}
