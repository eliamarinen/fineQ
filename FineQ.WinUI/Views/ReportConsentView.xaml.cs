using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using FineQ.Windows.Services;

namespace FineQ.Windows.Views;

/// <summary>
/// Privacy settings for the anonymous crash reporter: the opt-in switch, a local-only
/// preview of the newest redacted report, local deletion and install-ID reset.
///
/// Confirmation prompts go through App.Dialogs so this page never creates a message box
/// of its own, and the status line reports what happened without claiming an upload.
/// </summary>
public sealed partial class ReportConsentView : UserControl
{
    private bool _loading;

    public ReportConsentView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Refresh();
    }

    /// <summary>Reloads every field from the process-wide reporter. Local I/O only.</summary>
    internal void Refresh()
    {
        _loading = true;
        try
        {
            var reporter = CrashReporter.Current;
            var count = reporter.LocalReportCount;

            ConsentCheck.IsChecked = reporter.ConsentEnabled;
            EnrollmentText.Text = reporter.EnrollmentStatus;
            StatusText.Text = reporter.ConsentEnabled
                ? "On. Queued reports are sent anonymously after a device key is enrolled."
                : "Off. Reports stay on this PC and are never uploaded.";
            LocalCountText.Text = count switch
            {
                0 => "No local reports. Reports are kept for 7 days, at most 10.",
                1 => "1 local report kept. Reports are kept for 7 days, at most 10.",
                _ => count + " local reports kept. Reports are kept for 7 days, at most 10.",
            };

            PreviewButton.IsEnabled = count > 0;
            DeleteButton.IsEnabled = count > 0;
            ResetButton.IsEnabled = true;
        }
        catch (Exception error)
        {
            StatusText.Text = "Could not read the reporting settings: " + error.Message;
        }
        finally
        {
            _loading = false;
        }
    }

    private void OnConsentClick(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        var enabled = ConsentCheck.IsChecked == true;
        try
        {
            CrashReporter.Current.SetConsent(enabled);
        }
        catch (Exception error)
        {
            ShowAction("Could not change the reporting setting: " + error.Message);
            Refresh();
            return;
        }

        Refresh();
        ShowAction(enabled
            ? "Anonymous reporting is on. A P-256 device key will be created or reused."
            : "Anonymous reporting is off. Local reports remain available for preview or deletion.");
    }

    private void OnPreviewClick(object sender, RoutedEventArgs e)
    {
        try
        {
            PreviewBox.Text = CrashReporter.Current.PreviewLatestReport();
            PreviewBox.Visibility = Visibility.Visible;
            ShowAction("The preview is a local file read; nothing was sent.");
        }
        catch (Exception error)
        {
            ShowAction("Could not read the latest local report: " + error.Message);
        }
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        var answer = await ShowConfirmationAsync(
            "Delete every local crash and error report on this PC?\n\n"
            + "This cannot be undone. The anonymous install ID is kept.",
            "fineQ reporting");

        if (answer != DialogResult.Yes)
        {
            return;
        }

        try
        {
            var deleted = CrashReporter.Current.DeleteLocalReports();
            PreviewBox.Text = string.Empty;
            PreviewBox.Visibility = Visibility.Collapsed;
            Refresh();
            ShowAction(deleted == 1
                ? "Deleted 1 local report."
                : "Deleted " + deleted + " local reports.");
        }
        catch (Exception error)
        {
            ShowAction("Could not delete the local reports: " + error.Message);
        }
    }

    private async void OnResetClick(object sender, RoutedEventArgs e)
    {
        var answer = await ShowConfirmationAsync(
            "Forget the anonymous install ID and device key?\n\n"
            + "A new key and install ID are created the next time reporting is on. "
            + "Local reports are not deleted.",
            "fineQ reporting");

        if (answer != DialogResult.Yes)
        {
            return;
        }

        try
        {
            CrashReporter.Current.ResetInstallId();
            Refresh();
            ShowAction("The install ID and device key were reset.");
        }
        catch (Exception error)
        {
            ShowAction("Could not reset the install ID: " + error.Message);
        }
    }

    private static async Task<DialogResult> ShowConfirmationAsync(string message, string title)
    {
        var dialogs = FineQ_WinUI.App.Dialogs;
        if (dialogs is null)
        {
            return DialogResult.None;
        }

        return await dialogs.ShowAsync(title, message, DialogButtons.YesNo);
    }

    private void ShowAction(string message)
    {
        ActionText.Text = message;
        ActionText.Visibility = Visibility.Visible;
    }
}
