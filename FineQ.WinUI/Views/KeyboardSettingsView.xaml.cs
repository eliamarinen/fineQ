using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;
using FineQ.Windows.Services;
using FineQ.Windows.ViewModels;

namespace FineQ.Windows.Views;

/// <summary>One remappable command row projected for the settings list.</summary>
public sealed class ShortcutRowAdapter : INotifyPropertyChanged
{
    private readonly KeyboardBindingRow _row;

    internal ShortcutRowAdapter(KeyboardBindingRow row)
    {
        _row = row;
        _row.PropertyChanged += OnRowPropertyChanged;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal KeyboardBindingRow Row => _row;

    public string Title => _row.Title;

    public string Display => _row.Display;

    public bool HasBinding => _row.HasBinding;

    public bool IsRecording => _row.IsRecording;

    public bool CanRecord => _row.CanRecord;

    public string RecordLabel => _row.RecordLabel;

    public string ClearAutomationName => _row.ClearAutomationName;

    /// <summary>Dims the shortcut text while the command has no binding.</summary>
    public double DisplayOpacity => HasBinding ? 1.0 : 0.55;

    internal void Detach()
    {
        _row.PropertyChanged -= OnRowPropertyChanged;
    }

    private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
}

/// <summary>
/// One command group in the shortcut list. Rows are already ordered by group by the
/// presenter, so the view only partitions them.
/// </summary>
public sealed class ShortcutGroup
{
    public ShortcutGroup(string name)
    {
        Name = name;
    }

    public string Name { get; }

    public List<ShortcutRowAdapter> Rows { get; } = new();
}

/// <summary>
/// Remappable keyboard shortcut table. Shortcuts are stored by <see cref="KeyboardBindings"/>;
/// this view only records a chord and asks the presenter to validate it, so conflict and
/// reserved-shortcut rules stay in one place.
///
/// App hosts this view in the Settings page, which may inject the shared bindings store via
/// <see cref="KeyBindings"/>. Without an injected store, the view creates one and still reads
/// and writes the same persisted set.
/// </summary>
public sealed partial class KeyboardSettingsView : UserControl
{
    private readonly KeyboardSettingsPresenter _presenter = new();
    private readonly List<ShortcutRowAdapter> _adapters = new();

    private KeyboardBindings? _bindings;

    public KeyboardSettingsView()
    {
        InitializeComponent();

        _presenter.PropertyChanged += OnPresenterPropertyChanged;

        Loaded += OnLoaded;
        Unloaded += (_, _) => _presenter.EndRecording();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is KeyboardBindings store)
            {
                KeyBindings = store;
            }
        };

        // Capture chords before focused children consume them.
        AddHandler(KeyDownEvent, new KeyEventHandler(OnPreviewKeyDown), handledEventsToo: true);
    }

    /// <summary>
    /// The shared bindings store. The settings page injects the application's instance when
    /// it can find one; a standalone instance still reads and writes the same persisted set.
    /// </summary>
    internal KeyboardBindings? KeyBindings
    {
        get => _bindings;
        set
        {
            if (ReferenceEquals(_bindings, value))
            {
                return;
            }

            _bindings = value;
            _presenter.Attach(value);
            RebuildRows();
            UpdateDerivedState();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (KeyBindings == null)
        {
            KeyBindings = DataContext as KeyboardBindings ?? new KeyboardBindings();
        }
        else
        {
            _presenter.Refresh();
            RebuildRows();
            UpdateDerivedState();
        }
    }

    private void OnPresenterPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        UpdateDerivedState();
    }

    private void RebuildRows()
    {
        foreach (ShortcutRowAdapter adapter in _adapters)
        {
            adapter.Detach();
        }

        _adapters.Clear();

        var groups = new List<ShortcutGroup>();
        foreach (KeyboardBindingRow row in _presenter.Rows.Cast<KeyboardBindingRow>())
        {
            ShortcutGroup? group = groups.FirstOrDefault(candidate => candidate.Name == row.Group);
            if (group is null)
            {
                group = new ShortcutGroup(row.Group);
                groups.Add(group);
            }

            var adapter = new ShortcutRowAdapter(row);
            _adapters.Add(adapter);
            group.Rows.Add(adapter);
        }

        ShortcutList.ItemsSource = groups;
    }

    private void UpdateDerivedState()
    {
        string? conflict = _presenter.ConflictMessage;
        ConflictMessage.Text = conflict ?? string.Empty;
        ConflictBanner.Visibility = string.IsNullOrWhiteSpace(conflict)
            ? Visibility.Collapsed
            : Visibility.Visible;

        string hint = _presenter.RecordingHint ?? string.Empty;
        RecordingHint.Text = hint;
        RecordingHint.Visibility = string.IsNullOrWhiteSpace(hint)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void OnRecord(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ShortcutRowAdapter adapter)
        {
            return;
        }

        KeyboardBindingRow row = adapter.Row;
        if (row.IsRecording)
        {
            _presenter.EndRecording();
            return;
        }

        _presenter.BeginRecording(row);
        Focus(FocusState.Programmatic);
    }

    private void OnClear(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ShortcutRowAdapter adapter)
        {
            _presenter.Clear(adapter.Row);
        }
    }

    private void OnRestoreDefaults(object sender, RoutedEventArgs e)
    {
        _presenter.ResetToDefaults();
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        KeyboardBindingRow? row = _presenter.RecordingRow;
        if (row == null)
        {
            return;
        }

        // Let the modifier keys themselves arrive so the chord can include them.
        if (e.Key is VirtualKey.Control or VirtualKey.Shift or VirtualKey.Menu
            or VirtualKey.LeftWindows or VirtualKey.RightWindows
            or VirtualKey.LeftControl or VirtualKey.RightControl
            or VirtualKey.LeftShift or VirtualKey.RightShift
            or VirtualKey.None)
        {
            return;
        }

        e.Handled = true;
        _presenter.Commit(row, e.Key, CurrentModifiers());
    }

    private static VirtualKeyModifiers CurrentModifiers()
    {
        var modifiers = VirtualKeyModifiers.None;

        if (IsDown(VirtualKey.Control))
        {
            modifiers |= VirtualKeyModifiers.Control;
        }

        if (IsDown(VirtualKey.Menu))
        {
            modifiers |= VirtualKeyModifiers.Menu;
        }

        if (IsDown(VirtualKey.Shift))
        {
            modifiers |= VirtualKeyModifiers.Shift;
        }

        if (IsDown(VirtualKey.LeftWindows) || IsDown(VirtualKey.RightWindows))
        {
            modifiers |= VirtualKeyModifiers.Windows;
        }

        return modifiers;
    }

    private static bool IsDown(VirtualKey key)
    {
        CoreVirtualKeyStates state = InputKeyboardSource.GetKeyStateForCurrentThread(key);
        return (state & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
    }
}
