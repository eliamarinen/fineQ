using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using FineQ.Windows.Services;

namespace FineQ.Windows.Views
{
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

        public KeyboardSettingsPresenter()
        {
            Rows = new ObservableCollection<KeyboardBindingRow>(BuildRows());
            var view = new CollectionViewSource { Source = Rows };
            view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(KeyboardBindingRow.Group)));
            RowsView = view.View;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public ObservableCollection<KeyboardBindingRow> Rows { get; }

        public ICollectionView RowsView { get; }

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
                Raise(nameof(ConflictVisibility));
            }
        }

        public Visibility ConflictVisibility =>
            string.IsNullOrWhiteSpace(ConflictMessage) ? Visibility.Collapsed : Visibility.Visible;

        public string RecordingHint => _recordingRow == null
            ? string.Empty
            : $"Press the new shortcut for {_recordingRow.Title}. Esc can be recorded; press Cancel to stop.";

        public Visibility RecordingVisibility =>
            _recordingRow == null ? Visibility.Collapsed : Visibility.Visible;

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
                foreach (KeyboardBindingRow row in Rows)
                {
                    row.SetBinding("Off", hasBinding: false);
                    row.CanRecord = false;
                }
                ConflictMessage = null;
                return;
            }

            bool anyRecording = _recordingRow != null;
            foreach (KeyboardBindingRow row in Rows)
            {
                KeyChord? binding = _store.BindingFor(row.Command);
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

            foreach (KeyboardBindingRow other in Rows)
            {
                other.CanRecord = other == row;
            }

            Raise(nameof(RecordingHint));
            Raise(nameof(RecordingVisibility));
        }

        public void EndRecording()
        {
            if (_recordingRow == null)
            {
                return;
            }

            KeyboardBindingRow row = _recordingRow;
            row.SetRecording(false);
            _recordingRow = null;

            foreach (KeyboardBindingRow other in Rows)
            {
                other.CanRecord = true;
            }

            Raise(nameof(RecordingHint));
            Raise(nameof(RecordingVisibility));
            Refresh();
        }

        public void Commit(KeyboardBindingRow row, Key key, ModifierKeys modifiers)
        {
            if (_store == null)
            {
                return;
            }

            KeyChord? chord = KeyChord.FromKey(key, modifiers);
            if (chord == null)
            {
                return;
            }

            _store.Set(chord, row.Command);
            EndRecording();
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

    /// <summary>
    /// Remappable keyboard shortcut table. Shortcuts are stored by
    /// <see cref="KeyboardBindings"/>; this view only records a chord and asks the store to
    /// validate it, so conflict and reserved-shortcut rules stay in one place.
    /// </summary>
    public partial class KeyboardSettingsView : UserControl
    {
        private readonly KeyboardSettingsPresenter _presenter = new();
        private KeyboardBindings? _bindings;

        public KeyboardSettingsView()
        {
            InitializeComponent();
            ContentRoot.DataContext = _presenter;
            Loaded += OnLoaded;
            DataContextChanged += OnDataContextChanged;
            Unloaded += (_, _) => _presenter.EndRecording();
        }

        /// <summary>
        /// The shared bindings store. The settings page injects the application's instance when
        /// it can find one; a standalone instance still reads and writes the same persisted set.
        /// </summary>
        internal KeyboardBindings? Bindings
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
            }
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (Bindings == null)
            {
                Bindings = DataContext as KeyboardBindings ?? new KeyboardBindings();
            }
            else
            {
                _presenter.Refresh();
            }
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (ReferenceEquals(e.NewValue, _bindings))
            {
                return;
            }

            if (e.NewValue is KeyboardBindings store)
            {
                Bindings = store;
            }
        }

        private void OnRecord(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is KeyboardBindingRow row))
            {
                return;
            }

            if (row.IsRecording)
            {
                _presenter.EndRecording();
                return;
            }

            _presenter.BeginRecording(row);
            Keyboard.Focus(this);
            Focus();
        }

        private void OnClear(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is KeyboardBindingRow row)
            {
                _presenter.Clear(row);
            }
        }

        private void OnRestoreDefaults(object sender, RoutedEventArgs e)
        {
            _presenter.ResetToDefaults();
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            KeyboardBindingRow? row = _presenter.RecordingRow;
            if (row == null)
            {
                return;
            }

            e.Handled = true;

            if (e.IsRepeat)
            {
                return;
            }

            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (KeyChord.FromKey(key, Keyboard.Modifiers) == null)
            {
                return;
            }

            _presenter.Commit(row, key, Keyboard.Modifiers);
        }
    }
}
