using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using FineQ.Windows.Platform;
using FineQ.Windows.Services;
using FineQ.Windows.ViewModels;

namespace FineQ.Windows.Views;

/// <summary>
/// Show-scoped settings: transport guards, OSC/MIDI remote control, audition output, and
/// the remappable keyboard table. Values are read from <c>WorkspaceViewModel.Snapshot</c>
/// and written through the workspace setters, which already refresh snapshots.
/// </summary>
public sealed partial class SettingsView : UserControl
{
    private const string SameAuditionKey = "\u0000same-as-cue";

    private readonly List<AuditionDeviceOption> _auditionOptions = new();

    private WorkspaceViewModel? _viewModel;
    private bool _loading;

    /// <summary>Controls the internal "Settings" title; disabled when hosted inside BackstageView.</summary>
    public bool ShowHeader
    {
        get => HeaderTitle.Visibility == Visibility.Visible;
        set => HeaderTitle.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public SettingsView()
    {
        InitializeComponent();

        DataContextChanged += (_, _) =>
        {
            DetachFromDataContext();
            AttachToDataContext();
            LoadEverything();
        };
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        AttachToDataContext();
        LoadEverything();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        DetachFromDataContext();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        ApplyLocalizedStrings();
        RefreshLanguageOptions();
    }

    private void LoadEverything()
    {
        RefreshLanguageOptions();
        ApplyLocalizedStrings();
        KeyboardSettings.KeyBindings = _viewModel?.Keyboard;
        EnableMidiControls();
        RefreshAuditionDevices();
        LoadFromSnapshot(force: true);
        ReportConsent.Refresh();
    }

    private void RefreshLanguageOptions()
    {
        var loc = LocalizationService.Instance;
        var items = LocalizationService.SupportedLanguages
            .Select(lang => new LanguageOption(lang.Code, loc.DisplayNameFor(lang)))
            .ToList();
        var prevLoading = _loading;
        _loading = true;
        try
        {
            LanguageCombo.ItemsSource = items;
            LanguageCombo.SelectedValue = loc.SelectedCode;
        }
        finally
        {
            _loading = prevLoading;
        }
    }

    private void ApplyLocalizedStrings()
    {
        HeaderTitle.Text = L.T("settings.title");
        GeneralTabItem.Header = L.T("settings.tab_general");
        ShowTabItem.Header = L.T("settings.tab_show");
        KeyboardTabItem.Header = L.T("settings.tab_keyboard");
        PrivacyTabItem.Header = L.T("settings.tab_privacy");
        LanguageExpander.Header = L.T("settings.language_section");
        LanguageLabelText.Text = L.T("lang.label");
        LanguageHintText.Text = L.T("settings.language_hint");
        OnboardingExpander.Header = L.T("settings.onboarding_section");
        OnboardingHintText.Text = L.T("settings.onboarding_hint");
        ReplayOnboardingButton.Content = L.T("settings.replay_onboarding");
    }

    private void OnLanguageSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || LanguageCombo.SelectedValue is not string code)
        {
            return;
        }

        if (!string.Equals(code, LocalizationService.Instance.SelectedCode, StringComparison.OrdinalIgnoreCase))
        {
            LocalizationService.Instance.SetLanguage(code);
        }
    }

    private void OnReplayOnboardingClick(object sender, RoutedEventArgs e)
    {
        OnboardingService.RequestReplay();
    }

    private void AttachToDataContext()
    {
        if (_viewModel != null)
        {
            return;
        }

        var viewModel = DataContext as WorkspaceViewModel ?? FineQ_WinUI.App.Workspace;
        if (viewModel == null)
        {
            return;
        }

        _viewModel = viewModel;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void DetachFromDataContext()
    {
        if (_viewModel == null)
        {
            return;
        }

        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel = null;
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(WorkspaceViewModel.Snapshot))
        {
            LoadFromSnapshot(force: false);
        }
    }

    private void EnableMidiControls()
    {
        MidiEnabledCheck.IsEnabled = _viewModel != null;
    }

    private void LoadFromSnapshot(bool force)
    {
        if (_viewModel == null || _loading)
        {
            return;
        }

        var snapshot = _viewModel.Snapshot;
        if (snapshot == null)
        {
            return;
        }

        string? audition = _viewModel.AuditionDevice ?? snapshot.AuditionDevice;

        _loading = true;
        try
        {
            if (force || MinGoBox.FocusState == FocusState.Unfocused)
            {
                MinGoBox.Text = FormatSeconds(snapshot.MinGoIntervalSecs);
            }

            if (force || PanicBox.FocusState == FocusState.Unfocused)
            {
                PanicBox.Text = FormatSeconds(snapshot.PanicDurationSecs);
            }

            if (force || OscPortBox.FocusState == FocusState.Unfocused)
            {
                OscPortBox.Text = snapshot.OscListenPort.ToString(CultureInfo.CurrentCulture);
            }

            if (force || AuditionCombo.FocusState == FocusState.Unfocused)
            {
                string key = string.IsNullOrEmpty(audition) ? SameAuditionKey : audition;
                if (!Equals(AuditionCombo.SelectedValue, key))
                {
                    AuditionCombo.SelectedValue = key;
                }
            }

            OscEnabledCheck.IsChecked = snapshot.OscEnabled;
            RequireKeyUpCheck.IsChecked = snapshot.RequireKeyUpBeforeRearm;
            AutoNumberCheck.IsChecked = snapshot.AutoNumberNewCues;
            AutoLoadCheck.IsChecked = snapshot.AutoLoadNewCues;
            LockPlayheadCheck.IsChecked = snapshot.LockPlayheadToSelection;

            CurrentAuditionText.Text = string.IsNullOrEmpty(audition)
                ? "Same as cue output"
                : audition;

            if (MidiEnabledCheck.IsEnabled)
            {
                MidiEnabledCheck.IsChecked = _viewModel.MidiInputEnabled;
            }
        }
        finally
        {
            _loading = false;
        }
    }

    private static string FormatSeconds(double seconds) =>
        seconds.ToString("0.##", CultureInfo.CurrentCulture);

    private void OnMinGoLostFocus(object sender, RoutedEventArgs e) => CommitMinGo();

    private void OnMinGoKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            CommitMinGo();
            e.Handled = true;
        }
    }

    private void CommitMinGo()
    {
        if (_loading || _viewModel == null)
        {
            return;
        }

        if (!TryParseDouble(MinGoBox.Text, out double seconds))
        {
            LoadFromSnapshot(force: true);
            return;
        }

        seconds = Math.Clamp(seconds, 0, 60);
        MinGoBox.Text = FormatSeconds(seconds);
        ApplySetting(() => _viewModel.SetMinGoInterval(seconds));
    }

    private void OnPanicLostFocus(object sender, RoutedEventArgs e) => CommitPanicDuration();

    private void OnPanicKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            CommitPanicDuration();
            e.Handled = true;
        }
    }

    private void CommitPanicDuration()
    {
        if (_loading || _viewModel == null)
        {
            return;
        }

        if (!TryParseDouble(PanicBox.Text, out double seconds))
        {
            LoadFromSnapshot(force: true);
            return;
        }

        seconds = Math.Clamp(seconds, 0, 60);
        PanicBox.Text = FormatSeconds(seconds);
        ApplySetting(() => _viewModel.SetPanicDuration(seconds));
    }

    private void OnOscPortLostFocus(object sender, RoutedEventArgs e) => CommitOscPort();

    private void OnOscPortKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            CommitOscPort();
            e.Handled = true;
        }
    }

    private void OnApplyOscPort(object sender, RoutedEventArgs e) => CommitOscPort();

    private void CommitOscPort()
    {
        if (_loading || _viewModel == null)
        {
            return;
        }

        if (!int.TryParse(OscPortBox.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int port)
            && !int.TryParse(OscPortBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out port))
        {
            LoadFromSnapshot(force: true);
            return;
        }

        port = Math.Clamp(port, 1024, 65535);
        OscPortBox.Text = port.ToString(CultureInfo.CurrentCulture);
        ushort value = (ushort)port;
        ApplySetting(() => _viewModel.SetOscListenPort(value));
    }

    private void OnOscEnabledClick(object sender, RoutedEventArgs e)
    {
        if (_loading || _viewModel == null)
        {
            return;
        }

        bool enabled = OscEnabledCheck.IsChecked == true;
        ApplySetting(() => _viewModel.SetOscEnabled(enabled));
    }

    private void OnRequireKeyUpClick(object sender, RoutedEventArgs e)
    {
        if (_loading || _viewModel == null)
        {
            return;
        }

        bool required = RequireKeyUpCheck.IsChecked == true;
        ApplySetting(() => _viewModel.SetRequireKeyUpBeforeRearm(required));
    }

    private void OnMidiEnabledClick(object sender, RoutedEventArgs e)
    {
        if (_loading || _viewModel == null)
        {
            return;
        }

        bool enabled = MidiEnabledCheck.IsChecked == true;
        ApplySetting(() => _viewModel.SetMidiInputEnabled(enabled));
    }

    private void OnAutoNumberClick(object sender, RoutedEventArgs e)
    {
        if (_loading || _viewModel == null)
        {
            return;
        }

        bool enabled = AutoNumberCheck.IsChecked == true;
        ApplySetting(() => _viewModel.SetAutoNumberNewCues(enabled));
    }

    private void OnAutoLoadClick(object sender, RoutedEventArgs e)
    {
        if (_loading || _viewModel == null)
        {
            return;
        }

        bool enabled = AutoLoadCheck.IsChecked == true;
        ApplySetting(() => _viewModel.SetAutoLoadNewCues(enabled));
    }

    private void OnLockPlayheadClick(object sender, RoutedEventArgs e)
    {
        if (_loading || _viewModel == null)
        {
            return;
        }

        bool locked = LockPlayheadCheck.IsChecked == true;
        ApplySetting(() => _viewModel.SetLockPlayheadToSelection(locked));
    }

    private void RefreshAuditionDevices()
    {
        string? current = _viewModel?.AuditionDevice ?? _viewModel?.Snapshot?.AuditionDevice;
        _auditionOptions.Clear();
        _auditionOptions.Add(new AuditionDeviceOption(SameAuditionKey, "Same as cue output"));

        try
        {
            foreach (AudioDeviceInfo device in DeviceRegistry.AudioDevices())
            {
                // The empty id is the system-default fallback, which the workspace stores as
                // "same as cue output"; keep one unambiguous null option instead.
                if (string.IsNullOrEmpty(device.Id)
                    || _auditionOptions.Any(option => option.Key == device.Id))
                {
                    continue;
                }

                _auditionOptions.Add(new AuditionDeviceOption(device.Id, device.Name));
            }
        }
        catch (Exception)
        {
            // Audio enumeration is best-effort; the cue-output option stays available.
        }

        if (!string.IsNullOrEmpty(current)
            && !_auditionOptions.Any(option => option.Key == current))
        {
            _auditionOptions.Add(new AuditionDeviceOption(current, $"Offline: {current}"));
        }

        _loading = true;
        try
        {
            AuditionCombo.ItemsSource = null;
            AuditionCombo.ItemsSource = _auditionOptions;
            AuditionCombo.SelectedValue = string.IsNullOrEmpty(current) ? SameAuditionKey : current;
        }
        finally
        {
            _loading = false;
        }
    }

    private void OnRefreshDevices(object sender, RoutedEventArgs e)
    {
        RefreshAuditionDevices();
    }

    private void OnAuditionSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _viewModel == null || AuditionCombo.SelectedValue is not string key)
        {
            return;
        }

        try
        {
            _viewModel.SetAuditionDevice(key == SameAuditionKey ? null : key);
            _viewModel.Refresh();
            ClearError();
            LoadFromSnapshot(force: true);
        }
        catch (Exception exception)
        {
            ShowError(exception.Message);
        }
    }

    /// <summary>
    /// Applies a workspace setting and restores the fields from the resulting snapshot.
    /// </summary>
    private void ApplySetting(Action apply)
    {
        if (_viewModel == null)
        {
            return;
        }

        try
        {
            apply();
            ClearError();
            LoadFromSnapshot(force: true);
        }
        catch (Exception exception)
        {
            ShowError(exception.Message);
            LoadFromSnapshot(force: true);
        }
    }

    private static bool TryParseDouble(string text, out double value)
    {
        return double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
               || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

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

/// <summary>Display row for the audition-device picker; Key is the persisted device id.</summary>
public sealed class AuditionDeviceOption
{
    public AuditionDeviceOption(string key, string label)
    {
        Key = key;
        Label = label;
    }

    public string Key { get; }

    public string Label { get; }
}

/// <summary>Display row for the UI language picker.</summary>
public sealed class LanguageOption
{
    public LanguageOption(string code, string label)
    {
        Code = code;
        Label = label;
    }

    public string Code { get; }

    public string Label { get; }
}
