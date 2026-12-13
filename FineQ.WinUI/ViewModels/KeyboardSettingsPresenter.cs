#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using FineQ.Windows.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using Windows.System;

namespace FineQ.Windows.ViewModels;

/// <summary>One remappable command row in the keyboard settings list.</summary>
internal sealed class KeyboardBindingRow : INotifyPropertyChanged
{
    private string _display = "Off";
    private bool _hasBinding;
    private bool _isRecording;
    private bool _canRecord = true;

    public KeyboardBindingRow(KeyboardCommand command)
    {
        Command = command;
        Title = command.Title();
        Group = command.Group();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public KeyboardCommand Command { get; }

    public string Title { get; }

    public string Group { get; }

    public string Display
    {
        get => _display;
        private set
        {
            if (_display == value)
            {
                return;
            }

            _display = value;
            Raise(nameof(Display));
            Raise(nameof(DisplayName));
        }
    }

    public bool HasBinding
    {
        get => _hasBinding;
        private set
        {
            if (_hasBinding == value)
            {
                return;
            }

            _hasBinding = value;
            Raise(nameof(HasBinding));
        }
    }

    public bool IsRecording
    {
        get => _isRecording;
        private set
        {
            if (_isRecording == value)
            {
                return;
            }

            _isRecording = value;
            Raise(nameof(IsRecording));
            Raise(nameof(RecordLabel));
            Raise(nameof(DisplayName));
        }
    }

    public bool CanRecord
    {
        get => _canRecord;
        set
        {
            if (_canRecord == value)
            {
                return;
            }

            _canRecord = value;
            Raise(nameof(CanRecord));
        }
    }

    public string RecordLabel => IsRecording ? "Cancel" : "Record";

    public string DisplayName => $"{Title}: {Display}";

    public string ClearAutomationName => $"Clear shortcut for {Title}";

    public void SetBinding(string display, bool hasBinding)
    {
        Display = display;
        HasBinding = hasBinding;
    }

    public void SetRecording(bool recording)
    {
        IsRecording = recording;
        if (recording)
        {
            Display = "Press a key…";
        }
    }

    private void Raise(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

/// <summary>One display group of keyboard settings rows, in <see cref="KeyboardBindings"/> order.</summary>
internal sealed class KeyboardBindingGroup
{
    public KeyboardBindingGroup(string name, IEnumerable<KeyboardBindingRow> rows)
    {
        Name = name;
        Entries = new ObservableCollection<KeyboardBindingRow>(rows);
    }

    public string Name { get; }

    /// <summary>Group items for a grouped WinUI CollectionViewSource (ItemsPath "Entries").</summary>
    public ObservableCollection<KeyboardBindingRow> Entries { get; }
}

/// <summary>
/// View model behind the keyboard settings list. It projects the persisted
/// <see cref="KeyboardBindings"/> store into grouped rows and owns the record/cancel
/// state for the single shortcut being captured.
/// </summary>
internal sealed class KeyboardSettingsPresenter : INotifyPropertyChanged
{
    private KeyboardBindings? _store;
    private KeyboardBindingRow? _recordingRow;
    private string? _conflictMessage;
    private CollectionViewSource? _rowsSource;

    public KeyboardSettingsPresenter()
    {
        var rows = BuildRows().ToList();
        Rows = new ObservableCollection<KeyboardBindingRow>(rows);
        Groups = new ObservableCollection<KeyboardBindingGroup>(
            KeyboardCommandInfo.GroupOrder.Select(group => new KeyboardBindingGroup(
                group,
                rows.Where(row => row.Group == group))));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<KeyboardBindingRow> Rows { get; }

    /// <summary>Rows grouped in display order, ready for a grouped ItemsSource.</summary>
    public ObservableCollection<KeyboardBindingGroup> Groups { get; }

    /// <summary>
    /// Grouped view over <see cref="Groups"/>. Bind a ListView/ItemsRepeater to
    /// <c>RowsSource.View</c>; each group exposes its rows through <c>Entries</c>.
    /// </summary>
    public CollectionViewSource RowsSource => _rowsSource ??= new CollectionViewSource
    {
        Source = Groups,
        IsSourceGrouped = true,
        ItemsPath = new PropertyPath(nameof(KeyboardBindingGroup.Entries)),
    };

    public string? ConflictMessage
    {
        get => _conflictMessage;
        private set
        {
            if (_conflictMessage == value)
            {
                return;
            }

            _conflictMessage = value;
            Raise(nameof(ConflictMessage));
            Raise(nameof(HasConflict));
            Raise(nameof(ConflictVisibility));
        }
    }

    public bool HasConflict => !string.IsNullOrWhiteSpace(ConflictMessage);

    /// <summary>Ready-to-bind visibility for the conflict banner.</summary>
    public Visibility ConflictVisibility =>
        HasConflict ? Visibility.Visible : Visibility.Collapsed;

    public string RecordingHint => _recordingRow == null
        ? string.Empty
        : $"Press the new shortcut for {_recordingRow.Title}. Esc can be recorded; press Cancel to stop.";

    public bool IsRecording => _recordingRow != null;

    /// <summary>Ready-to-bind visibility for the recording hint.</summary>
    public Visibility RecordingVisibility =>
        IsRecording ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The grouped view, for bindings written against the WPF presenter shape.</summary>
    public ICollectionView RowsView => RowsSource.View;

    public KeyboardBindingRow? RecordingRow => _recordingRow;

    public void Attach(KeyboardBindings? store)
    {
        if (ReferenceEquals(_store, store))
        {
            return;
        }

        if (_store != null)
        {
            _store.PropertyChanged -= OnStorePropertyChanged;
        }

        _store = store;

        if (_store != null)
        {
            _store.PropertyChanged += OnStorePropertyChanged;
        }

        EndRecording();
        Refresh();
    }

    public void Refresh()
    {
        if (_store == null)
        {
            foreach (var row in Rows)
            {
                row.SetBinding("Off", hasBinding: false);
                row.CanRecord = false;
            }

            ConflictMessage = null;
            return;
        }

        var anyRecording = _recordingRow != null;
        foreach (var row in Rows)
        {
            var binding = _store.BindingFor(row.Command);
            if (!row.IsRecording)
            {
                row.SetBinding(binding?.Display ?? "Off", binding != null);
            }

            row.CanRecord = !anyRecording || row.IsRecording;
        }

        ConflictMessage = _store.ConflictMessage;
    }

    public void BeginRecording(KeyboardBindingRow row)
    {
        if (_store == null)
        {
            return;
        }

        if (_recordingRow != null)
        {
            EndRecording();
        }

        _store.ClearMessage();
        _recordingRow = row;
        row.CanRecord = true;
        row.SetRecording(true);

        foreach (var other in Rows)
        {
            other.CanRecord = other == row;
        }

        Raise(nameof(RecordingHint));
        Raise(nameof(IsRecording));
        Raise(nameof(RecordingRow));
        Raise(nameof(RecordingVisibility));
    }

    public void EndRecording()
    {
        if (_recordingRow == null)
        {
            return;
        }

        var row = _recordingRow;
        row.SetRecording(false);
        _recordingRow = null;

        foreach (var other in Rows)
        {
            other.CanRecord = true;
        }

        Raise(nameof(RecordingHint));
        Raise(nameof(IsRecording));
        Raise(nameof(RecordingRow));
        Raise(nameof(RecordingVisibility));
        Refresh();
    }

    public void Commit(KeyboardBindingRow row, KeyType key, KeyModifiers modifiers)
    {
        if (_store == null)
        {
            return;
        }

        var chord = KeyChord.FromKey(key, modifiers);
        if (chord == null)
        {
            return;
        }

        _store.Set(chord, row.Command);
        EndRecording();
    }

    /// <summary>WinUI key events report VirtualKey; map it to the app-owned KeyType first.</summary>
    public void Commit(KeyboardBindingRow row, VirtualKey key, VirtualKeyModifiers modifiers)
    {
        Commit(row, KeyTypeMap.FromVirtualKey(key), KeyTypeMap.FromKeyModifiers(modifiers));
    }

    public void Clear(KeyboardBindingRow row)
    {
        if (_store == null)
        {
            return;
        }

        if (_recordingRow == row)
        {
            EndRecording();
        }

        _store.Clear(row.Command);
        Refresh();
    }

    public void ResetToDefaults()
    {
        if (_store == null)
        {
            return;
        }

        EndRecording();
        _store.ResetToDefaults();
        Refresh();
    }

    private void OnStorePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(KeyboardBindings.ConflictMessage))
        {
            ConflictMessage = _store?.ConflictMessage;
            return;
        }

        Refresh();
    }

    private static IEnumerable<KeyboardBindingRow> BuildRows()
    {
        var groupOrder = KeyboardCommandInfo.GroupOrder;
        return Enum.GetValues<KeyboardCommand>()
            .Select((command, index) => new
            {
                Row = new KeyboardBindingRow(command),
                Index = index,
                GroupOrder = Math.Max(0, Array.IndexOf(groupOrder, command.Group())),
            })
            .OrderBy(entry => entry.GroupOrder)
            .ThenBy(entry => entry.Index)
            .Select(entry => entry.Row);
    }

    private void Raise(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
