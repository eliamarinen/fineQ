#nullable enable

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace FineQ.Windows.ViewModels;

/// <summary>
/// Minimal MVVM base type. The Windows port deliberately avoids a NuGet MVVM dependency;
/// <see cref="INotifyPropertyChanged"/> plus <see cref="RelayCommand"/> are all the views need.
/// </summary>
internal abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetProperty<T>(
        ref T field,
        T value,
        [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    protected void OnPropertyChanged(params string[] propertyNames)
    {
        foreach (var propertyName in propertyNames)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}

/// <summary>
/// Synchronous <see cref="ICommand"/>. Can-execute is queried on demand; the owning view model
/// calls <see cref="RaiseCanExecuteChanged"/> when the selection, show mode or running set moves.
/// </summary>
internal sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _execute;
    private readonly Func<object?, bool>? _canExecute;

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute is null ? null : _ => canExecute())
    {
    }

    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;

    public void Execute(object? parameter)
    {
        if (CanExecute(parameter))
        {
            _execute(parameter);
        }
    }

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>
/// Converts XAML <c>CommandParameter</c> values to the enums used by generated bindings.
/// XAML may pass a boxed enum, its numeric value or its name, so all three are accepted.
/// </summary>
internal static class CommandParameters
{
    public static TEnum? AsEnum<TEnum>(object? value)
        where TEnum : struct, Enum
    {
        switch (value)
        {
            case null:
                return null;
            case TEnum typed:
                return typed;
            case string text:
                return Enum.TryParse<TEnum>(text, ignoreCase: true, out var parsed)
                       && Enum.IsDefined(parsed)
                    ? parsed
                    : null;
            case Enum other:
                return Enum.TryParse<TEnum>(other.ToString(), ignoreCase: true, out var converted)
                       && Enum.IsDefined(converted)
                    ? converted
                    : null;
            default:
                return null;
        }
    }
}
