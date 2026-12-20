#nullable enable

using System;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media;
using FineQ.Windows.Services;

namespace FineQ.Windows.Views;

/// <summary>
/// Plain-language presentation for a stable error code. The raw engine or service message
/// is never stored here, so a path, show name, cue name or URL cannot reach the window or
/// the clipboard through this type.
/// </summary>
internal sealed class ErrorNotice
{
    private ErrorNotice(string code, string title, string message, bool fatal)
    {
        Code = code;
        Title = title;
        Message = message;
        Fatal = fatal;
    }

    /// <summary>Stable uppercase code shown in the window and copied with the details.</summary>
    internal string Code { get; }

    /// <summary>Short plain-language title, for example "Audio device lost".</summary>
    internal string Title { get; }

    /// <summary>One or two plain sentences describing what the operator can do.</summary>
    internal string Message { get; }

    /// <summary>True when closing the window also ends the process.</summary>
    internal bool Fatal { get; }

    internal string DismissLabel => Fatal ? "Quit fineQ" : "Close";

    internal static ErrorNotice For(string? code, bool fatal = false)
    {
        var normalized = CrashReporter.NormalizeErrorCode(code);
        var (title, message) = Describe(normalized);

        if (fatal)
        {
            title = normalized == "STARTUP_FAILED" ? "fineQ could not start" : "fineQ has to close";
            if (normalized != "STARTUP_FAILED")
            {
                message = "fineQ hit an unexpected error and has to close. "
                          + "Recent events are shown below. Open fineQ again to continue.";
            }
        }

        return new ErrorNotice(normalized, title, message, fatal);
    }

    private static (string Title, string Message) Describe(string code) => code switch
    {
        "STARTUP_FAILED" => (
            "fineQ could not start",
            "A required part of fineQ did not load. Restart the app. If this keeps happening, "
            + "copy the details below and include them in a support request."),
        "AUDIO_DEVICE_LOST" => (
            "Audio device lost",
            "The audio output device stopped responding. Check that it is connected and enabled, "
            + "then choose it again in Settings and try the cue again."),
        "AUDIO_OUTPUT_FAILED" => (
            "Audio output failed",
            "fineQ could not play a cue through the audio output. Check the output device in "
            + "Settings, then try again. Any other running cue may have stopped."),
        "ENGINE_FAULTED" => (
            "Audio engine stopped",
            "The audio engine reported a fault. Stop any running cues and check the audio device. "
            + "Restart fineQ if the fault remains."),
        "SHOW_LOAD_FAILED" => (
            "Could not open show",
            "fineQ could not read that show. The file may be missing, damaged, or saved by a "
            + "newer version of fineQ. The current show is unchanged."),
        "SHOW_SAVE_FAILED" => (
            "Could not save show",
            "fineQ could not write the show file. Check that the folder exists and that this "
            + "account can write to it, then save again."),
        "INVALID_OPERATION" => (
            "That action is not available",
            "fineQ could not complete that change. Check the current cue and show state, "
            + "then try again."),
        "UNEXPECTED" => (
            "Something went wrong",
            "fineQ hit an unexpected condition. Your show is still open. Save your work, "
            + "then restart fineQ if the problem continues."),
        _ => (
            "Something went wrong",
            "fineQ reported an error. The recent events below show what happened."),
    };
}

/// <summary>
/// Native error window for a nonfatal failure: audio device lost, output failure, engine
/// fault, show load or save failure, or an invalid operation. Also used with a fatal notice
/// for startup failures and unhandled exceptions, where the dismiss button quits the app.
///
/// Public API for App:
/// <code>
/// var window = new ErrorWindow(notice);   // notice is ErrorNotice.For(code, fatal)
/// window.Activate();
/// </code>
/// Keep one instance and call <see cref="Present"/> plus Activate() to replace the content
/// of an already open window instead of stacking windows. The window closes with
/// <c>Window.Close()</c>; App owns the process exit for fatal notices.
///
/// Reports are local by default. "Send report" appears only when the operator enabled
/// anonymous reporting and asks for an upload; it never claims the report was delivered.
/// </summary>
public sealed partial class ErrorWindow : Window
{
    private const int ExcerptLines = 30;
    private const int ClientWidth = 720;
    private const int ClientHeight = 580;

    private ErrorNotice _notice = ErrorNotice.For("UNEXPECTED");

    internal ErrorWindow(ErrorNotice notice)
    {
        InitializeComponent();
        ConfigureWindow();
        Present(notice);
        Activated += (_, _) => UpdatePrivacy();
    }

    /// <summary>Replaces the content of an already open window with a new notice.</summary>
    internal void Present(ErrorNotice notice)
    {
        _notice = notice;

        Title = notice.Code switch
        {
            "STARTUP_FAILED" => "fineQ could not start",
            _ => notice.Fatal ? "fineQ has to close" : "fineQ error",
        };
        CodeText.Text = notice.Code;
        TitleText.Text = notice.Title;
        MessageText.Text = notice.Message;
        MetaText.Text = "Version " + CrashReporter.AppVersion
                        + " (build " + CrashReporter.AppBuild + ")  \u00b7  "
                        + DateTime.Now.ToString("f", CultureInfo.CurrentCulture);

        LogText.Text = AppLog.ReadExcerpt(ExcerptLines);
        CloseButton.Content = notice.DismissLabel;
        AutomationProperties.SetName(
            CloseButton,
            notice.Fatal ? "Quit fineQ" : "Close error window");

        ActionText.Text = string.Empty;
        ActionText.Visibility = Visibility.Collapsed;
        UpdatePrivacy();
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
            Debug.WriteLine("Could not size the error window: " + error.Message);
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
                : "Anonymous reporting is off. Nothing is uploaded. The log and report files stay on this PC.";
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
            Debug.WriteLine("Could not copy the error details: " + error.Message);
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

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private string BuildDetails()
    {
        var builder = new StringBuilder();
        builder.AppendLine("fineQ error");
        builder.AppendLine("Code: " + _notice.Code);
        builder.AppendLine("Title: " + _notice.Title);
        builder.AppendLine("Detail: " + _notice.Message);
        builder.AppendLine(MetaText.Text);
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
}
