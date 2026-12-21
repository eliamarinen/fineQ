#nullable enable

using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace FineQ.Windows.Services;

/// <summary>
/// UI-framework-neutral seams used by the WinUI port. Implementations live in
/// FineQ.WinUI/Services and are injected by App. The WPF reference app is frozen.
/// </summary>

internal enum DialogButtons
{
    Ok,
    YesNo,
    YesNoCancel,
    SaveDontSaveCancel,
    DeleteCancel,
}

internal enum DialogResult
{
    None,
    Ok,
    Yes,
    No,
    Cancel,
}

internal interface IDialogService
{
    Task<DialogResult> ShowAsync(string title, string message, DialogButtons buttons);
}

internal interface IFilePickerService
{
    /// <summary>Returns null when the operator cancels.</summary>
    Task<string?> PickShowToOpenAsync(string? initialDirectory);

    /// <summary>Returns null when the operator cancels.</summary>
    Task<string?> PickShowToSaveAsync(string suggestedName, string? initialDirectory);

    /// <summary>Returns an empty list when the operator cancels.</summary>
    Task<IReadOnlyList<string>> PickAudioFilesAsync();

    /// <summary>Returns null when the operator cancels.</summary>
    Task<string?> PickFolderAsync();

    /// <summary>Returns null when the operator cancels.</summary>
    Task<string?> PickAudioFileAsync();
}

internal interface IUiDispatcher
{
    bool HasThreadAccess { get; }

    /// <summary>Queues work on the UI thread. Returns false when the queue is shutting down.</summary>
    bool TryEnqueue(Action action);

    /// <summary>Creates a repeating UI-thread timer. Dispose stops it.</summary>
    IDisposable CreateTimer(TimeSpan interval, Action callback);
}

internal interface IClipboardService
{
    Task SetTextAsync(string text);
}
