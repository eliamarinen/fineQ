using System;
using System.Windows;
using System.Windows.Controls;
using FineQ.Windows.Services;

namespace FineQ.Windows.Views
{
    /// <summary>
    /// Privacy settings for the anonymous crash reporter: the opt-in switch, a local-only
    /// preview of the newest redacted report, local deletion and install-ID reset.
    /// </summary>
    public partial class ReportConsentView : UserControl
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
            CrashReporter.Current.SetConsent(enabled);
            Refresh();

            ShowAction(enabled
                ? "Anonymous reporting is on. A P-256 device key will be created or reused."
                : "Anonymous reporting is off. Local reports remain available for preview or deletion.");
        }

        private void OnPreviewClick(object sender, RoutedEventArgs e)
        {
            PreviewBox.Text = CrashReporter.Current.PreviewLatestReport();
            PreviewBox.Visibility = Visibility.Visible;
            ShowAction("The preview is a local file read; nothing was sent.");
        }

        private void OnDeleteClick(object sender, RoutedEventArgs e)
        {
            var answer = MessageBox.Show(
                "Delete every local crash and error report on this PC?\n\n" +
                "This cannot be undone. The anonymous install ID is kept.",
                "fineQ reporting",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (answer != MessageBoxResult.Yes)
            {
                return;
            }

            var deleted = CrashReporter.Current.DeleteLocalReports();
            PreviewBox.Text = string.Empty;
            PreviewBox.Visibility = Visibility.Collapsed;
            Refresh();
            ShowAction(deleted == 1
                ? "Deleted 1 local report."
                : "Deleted " + deleted + " local reports.");
        }

        private void OnResetClick(object sender, RoutedEventArgs e)
        {
            var answer = MessageBox.Show(
                "Forget the anonymous install ID and device key?\n\n" +
                "A new key and install ID are created the next time reporting is on. " +
                "Local reports are not deleted.",
                "fineQ reporting",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (answer != MessageBoxResult.Yes)
            {
                return;
            }

            CrashReporter.Current.ResetInstallId();
            Refresh();
            ShowAction("The install ID and device key were reset.");
        }

        private void ShowAction(string message)
        {
            ActionText.Text = message;
            ActionText.Visibility = Visibility.Visible;
        }
    }
}
