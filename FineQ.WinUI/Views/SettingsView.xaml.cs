using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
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
        AttachToDataContext();
        LoadEverything();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        DetachFromDataContext();
    }

    private void LoadEverything()
    {
        EnsureKeyboardStore();
        EnableMidiControlsIfAvailable();
        RefreshAuditionDevices();
        LoadFromSnapshot(force: true);
        ReportConsent.Refresh();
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

    /// <summary>
    /// Uses the workspace's bindings store when it exposes one. The contract does not
    /// require that hook yet, so a standalone store is still correct: it persists to and
    /// loads from the same per-user file.
    /// </summary>
    private void EnsureKeyboardStore()
    {
        KeyboardBindings? found = FindBindingsStore(DataContext);
        if (found != null)
        {
            KeyboardSettings.KeyBindings = found;
            return;
        }

        if (KeyboardSettings.KeyBindings != null)
        {
            return;
        }

        KeyboardSettings.KeyBindings = new KeyboardBindings();
    }

    private static KeyboardBindings? FindBindingsStore(object? dataContext)
    {
        if (dataContext is KeyboardBindings direct)
        {
            return direct;
        }

        if (dataContext == null)
        {
            return null;
        }

        foreach (PropertyInfo property in dataContext.GetType()
                     .GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.PropertyType != typeof(KeyboardBindings)
                || property.GetIndexParameters().Length != 0)
            {
                continue;
            }

            try
            {
                if (property.GetValue(dataContext) is KeyboardBindings store)
                {
                    return store;
                }
            }
            catch (Exception)
            {
                // A throwing getter is not a usable settings source.
            }
        }

        return null;
    }

    private void EnableMidiControlsIfAvailable()
    {
        bool hasSetter = HasWorkspaceBoolMethod(
            "SetMidiInputEnabled", "SetMidiEnabled", "SetMIDIInputEnabled", "SetMIDIEnabled");
        MidiEnabledCheck.IsEnabled = hasSetter;
        MidiNote.Text = hasSetter
            ? "MIDI input switches are session-only; cue trigger assignments are saved with the show."
            : "MIDI input is managed by the platform input service.";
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
                MidiEnabledCheck.IsChecked = ReadWorkspaceBool(
                    "MidiInputEnabled", "MidiEnabled", "MIDIInputEnabled", "MIDIEnabled");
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
        ApplySetting(() => InvokeWorkspaceBool(
            enabled,
            "SetMidiInputEnabled", "SetMidiEnabled", "SetMIDIInputEnabled", "SetMIDIEnabled"));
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
    /// Runs a workspace setting change, refreshes the snapshot and restores the fields when
    /// the engine rejects the value.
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
            _viewModel.Refresh();
            ClearError();
            LoadFromSnapshot(force: true);
        }
        catch (TargetInvocationException exception)
        {
            ShowError(exception.InnerException?.Message ?? exception.Message);
            LoadFromSnapshot(force: true);
        }
        catch (Exception exception)
        {
            ShowError(exception.Message);
            LoadFromSnapshot(force: true);
        }
    }

    private void InvokeWorkspaceBool(bool value, params string[] methodNames)
    {
        if (_viewModel == null)
        {
            return;
        }

        foreach (string name in methodNames)
        {
            MethodInfo? method = _viewModel.GetType().GetMethod(
                name,
                BindingFlags.Public | BindingFlags.Instance,
                binder: null,
                types: new[] { typeof(bool) },
                modifiers: null);
            if (method == null)
            {
                continue;
            }

            method.Invoke(_viewModel, new object[] { value });
            return;
        }
    }

    private bool HasWorkspaceBoolMethod(params string[] methodNames)
    {
        if (_viewModel == null)
        {
            return false;
        }

        return methodNames.Any(name => _viewModel.GetType()
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Any(method => method.Name == name
                           && method.GetParameters() is { Length: 1 } parameters
                           && parameters[0].ParameterType == typeof(bool)));
    }

    private bool ReadWorkspaceBool(params string[] propertyNames)
    {
        if (_viewModel == null)
        {
            return false;
        }

        foreach (string name in propertyNames)
        {
            PropertyInfo? property = _viewModel.GetType()
                .GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (property?.PropertyType != typeof(bool))
            {
                continue;
            }

            try
            {
                return property.GetValue(_viewModel) is true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        return false;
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
