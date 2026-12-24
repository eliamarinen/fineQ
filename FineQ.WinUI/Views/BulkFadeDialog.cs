#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using FineQ.Windows.Services;
using FineQ.Windows.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using uniffi.fineq_ffi;

namespace FineQ.Windows.Views;

/// <summary>
/// Modal dialog for configuring and creating Fade cues immediately after selected or all Audio cues.
/// </summary>
internal static class BulkFadeDialog
{
    public static async Task<int> ShowAsync(XamlRoot xamlRoot, WorkspaceViewModel workspace)
    {
        var selectedAudioIds = workspace.SelectedCues
            .Where(row => row.Cue.Kind == KindDto.Audio)
            .Select(row => row.Cue.Id)
            .ToArray();
        var allAudioIds = workspace.Snapshot.Cues
            .Where(c => c.Kind == KindDto.Audio)
            .Select(c => c.Id)
            .ToArray();

        var useSelected = selectedAudioIds.Length > 0;

        var subtitle = new TextBlock
        {
            Text = L.T("bulk.dialog_subtitle"),
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.85,
        };

        var scopeLabel = new TextBlock
        {
            Text = L.T("bulk.scope_label"),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        };

        var selectedRadio = new RadioButton
        {
            Content = L.F("bulk.scope_selected", selectedAudioIds.Length),
            IsChecked = useSelected,
            IsEnabled = selectedAudioIds.Length > 0,
            GroupName = "BulkFadeScope",
        };
        var allRadio = new RadioButton
        {
            Content = L.F("bulk.scope_all", allAudioIds.Length),
            IsChecked = !useSelected,
            IsEnabled = allAudioIds.Length > 0,
            GroupName = "BulkFadeScope",
        };

        var durationBox = new NumberBox
        {
            Header = $"{L.T("bulk.duration_label")} ({L.T("common.seconds_short")})",
            Value = 3.0,
            Minimum = 0.0,
            Maximum = 600.0,
            SmallChange = 0.5,
            LargeChange = 5.0,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
        };

        var levelBox = new NumberBox
        {
            Header = L.T("bulk.target_level_label"),
            Value = -60.0,
            Minimum = -96.0,
            Maximum = 12.0,
            SmallChange = 1.0,
            LargeChange = 6.0,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
        };

        var presetFadeOut = new Button { Content = L.T("bulk.preset_fade_out") };
        var presetDuck = new Button { Content = L.T("bulk.preset_duck") };
        var presetFull = new Button { Content = L.T("bulk.preset_full") };

        var stopCheck = new CheckBox
        {
            Content = L.T("bulk.stop_target_label"),
            IsChecked = true,
        };
        var relativeCheck = new CheckBox
        {
            Content = L.T("bulk.relative_label"),
            IsChecked = false,
        };

        presetFadeOut.Click += (_, _) =>
        {
            levelBox.Value = -60.0;
            stopCheck.IsChecked = true;
            relativeCheck.IsChecked = false;
        };
        presetDuck.Click += (_, _) =>
        {
            levelBox.Value = -12.0;
            stopCheck.IsChecked = false;
        };
        presetFull.Click += (_, _) =>
        {
            levelBox.Value = 0.0;
            stopCheck.IsChecked = false;
            relativeCheck.IsChecked = false;
        };

        var presetRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
        };
        presetRow.Children.Add(presetFadeOut);
        presetRow.Children.Add(presetDuck);
        presetRow.Children.Add(presetFull);

        var curveCombo = new ComboBox
        {
            Header = L.T("bulk.curve_label"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[]
            {
                new EnumOption<CurveDto>(CurveDto.Linear, L.T("bulk.curve_linear")),
                new EnumOption<CurveDto>(CurveDto.EqualPower, L.T("bulk.curve_equal_power")),
                new EnumOption<CurveDto>(CurveDto.Logarithmic, L.T("bulk.curve_logarithmic")),
                new EnumOption<CurveDto>(CurveDto.SCurve, L.T("bulk.curve_scurve")),
            },
            DisplayMemberPath = nameof(EnumOption<CurveDto>.Label),
            SelectedIndex = 0,
        };

        var continueCombo = new ComboBox
        {
            Header = L.T("bulk.continue_label"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[]
            {
                new EnumOption<ContinueDto>(ContinueDto.DoNotContinue, L.T("bulk.continue_none")),
                new EnumOption<ContinueDto>(ContinueDto.AutoContinue, L.T("bulk.continue_auto")),
                new EnumOption<ContinueDto>(ContinueDto.AutoFollow, L.T("bulk.continue_follow")),
            },
            DisplayMemberPath = nameof(EnumOption<ContinueDto>.Label),
            SelectedIndex = 0,
        };

        var preWaitBox = new NumberBox
        {
            Header = $"{L.T("bulk.prewait_label")} ({L.T("common.seconds_short")})",
            Value = 0.0,
            Minimum = 0.0,
            Maximum = 600.0,
            SmallChange = 0.5,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
        };

        var postWaitBox = new NumberBox
        {
            Header = $"{L.T("bulk.postwait_label")} ({L.T("common.seconds_short")})",
            Value = 0.0,
            Minimum = 0.0,
            Maximum = 600.0,
            SmallChange = 0.5,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
        };

        var prefixBox = new TextBox
        {
            Header = L.T("bulk.name_prefix_label"),
            Text = "Fade",
        };

        var summaryText = new TextBlock
        {
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Margin = new Thickness(0, 6, 0, 0),
        };

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = L.T("bulk.dialog_title"),
            PrimaryButtonText = L.T("bulk.create_button"),
            CloseButtonText = L.T("common.cancel"),
            DefaultButton = ContentDialogButton.Primary,
            FlowDirection = LocalizationService.Instance.IsRightToLeft
                ? FlowDirection.RightToLeft
                : FlowDirection.LeftToRight,
        };

        void UpdateSummary()
        {
            var count = selectedRadio.IsChecked == true ? selectedAudioIds.Length : allAudioIds.Length;
            summaryText.Text = count > 0
                ? L.F("bulk.summary_count", count)
                : L.T("bulk.no_audio_warning");
            dialog.IsPrimaryButtonEnabled = count > 0;
        }

        selectedRadio.Checked += (_, _) => UpdateSummary();
        allRadio.Checked += (_, _) => UpdateSummary();
        UpdateSummary();

        var timingGrid = new Grid { ColumnSpacing = 12 };
        timingGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        timingGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(preWaitBox, 0);
        Grid.SetColumn(postWaitBox, 1);
        timingGrid.Children.Add(preWaitBox);
        timingGrid.Children.Add(postWaitBox);

        var body = new StackPanel { Spacing = 10, MinWidth = 420 };
        body.Children.Add(subtitle);
        body.Children.Add(scopeLabel);
        body.Children.Add(selectedRadio);
        body.Children.Add(allRadio);
        body.Children.Add(durationBox);
        body.Children.Add(levelBox);
        body.Children.Add(presetRow);
        body.Children.Add(curveCombo);
        body.Children.Add(relativeCheck);
        body.Children.Add(stopCheck);
        body.Children.Add(timingGrid);
        body.Children.Add(continueCombo);
        body.Children.Add(prefixBox);
        body.Children.Add(summaryText);

        dialog.Content = new ScrollViewer
        {
            Content = body,
            MaxHeight = 520,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };

        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary)
        {
            return 0;
        }

        var targets = selectedRadio.IsChecked == true ? selectedAudioIds : allAudioIds;
        var curve = (curveCombo.SelectedItem as EnumOption<CurveDto>)?.Value ?? CurveDto.Linear;
        var continueMode = (continueCombo.SelectedItem as EnumOption<ContinueDto>)?.Value ?? ContinueDto.DoNotContinue;

        var options = new BulkFadeOptions(
            DurationSecs: double.IsFinite(durationBox.Value) ? Math.Max(0.0, durationBox.Value) : 3.0,
            FadeToDb: double.IsFinite(levelBox.Value) ? (float)levelBox.Value : -60f,
            Curve: curve,
            Relative: relativeCheck.IsChecked == true,
            StopTargetWhenDone: stopCheck.IsChecked == true,
            PreWaitSecs: double.IsFinite(preWaitBox.Value) ? Math.Max(0.0, preWaitBox.Value) : 0.0,
            PostWaitSecs: double.IsFinite(postWaitBox.Value) ? Math.Max(0.0, postWaitBox.Value) : 0.0,
            ContinueMode: continueMode,
            NamePrefix: prefixBox.Text ?? string.Empty);

        return workspace.AddFadeCuesForAudio(targets, options);
    }

    private sealed record EnumOption<T>(T Value, string Label)
    {
        public override string ToString() => Label;
    }
}
