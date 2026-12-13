#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using FineQ_WinUI;
using Microsoft.UI;
using Microsoft.Windows.Storage.Pickers;

namespace FineQ.Windows.Services;

/// <summary>
/// <see cref="IFilePickerService"/> backed by the Windows App SDK pickers
/// (<see cref="Microsoft.Windows.Storage.Pickers"/>), which are the supported replacement for
/// the legacy <c>Windows.Storage.Pickers</c> classes in unpackaged WinUI 3 apps.
///
/// Each picker is created on the UI thread and parented to the main window through its
/// <see cref="WindowId"/>. The file type filters mirror the WPF reference app: a <c>.fineq</c>
/// show is a bundle directory, so opening one uses the folder picker, and saving uses a
/// file-name picker that lets the Rust core create the bundle.
/// </summary>
internal sealed class FilePickerService : IFilePickerService
{
    private const uint ErrorCancelled = 0x800704C7u;

    private static readonly string[] AudioExtensions =
    {
        ".wav", ".wave", ".aif", ".aiff", ".aifc", ".mp3", ".m4a", ".m4b", ".aac",
        ".flac", ".caf", ".au", ".snd", ".opus", ".ogg", ".oga",
    };

    private readonly nint _windowHandle;

    /// <summary>Uses the main window handle from <see cref="App.WindowHandle"/>.</summary>
    public FilePickerService()
    {
    }

    /// <summary>Uses an explicit parent window handle, for example in tests.</summary>
    public FilePickerService(nint windowHandle)
    {
        _windowHandle = windowHandle;
    }

    private nint WindowHandle => _windowHandle != 0 ? _windowHandle : App.WindowHandle;

    private WindowId WindowId => Win32Interop.GetWindowIdFromWindow(WindowHandle);

    public Task<string?> PickShowToOpenAsync(string? initialDirectory) =>
        RunOnUiThreadAsync<string?>(async () =>
        {
            try
            {
                var picker = new FolderPicker(WindowId)
                {
                    Title = "Open a fineQ show",
                    CommitButtonText = "Open",
                };

                if (ExistingDirectory(initialDirectory) is { } folder)
                {
                    picker.SuggestedStartFolder = folder;
                }

                var result = await picker.PickSingleFolderAsync();
                return string.IsNullOrWhiteSpace(result?.Path) ? null : result.Path;
            }
            catch (Exception ex) when (IsCancellation(ex))
            {
                return null;
            }
        });

    public Task<string?> PickShowToSaveAsync(string suggestedName, string? initialDirectory) =>
        RunOnUiThreadAsync<string?>(async () =>
        {
            try
            {
                var picker = new FileSavePicker(WindowId)
                {
                    Title = "Save fineQ show",
                    DefaultFileExtension = ".fineq",
                    ShowOverwritePrompt = true,
                    SuggestedFileName = SuggestedShowName(suggestedName),
                };
                picker.FileTypeChoices.Add("fineQ show", new List<string> { ".fineq" });

                if (ExistingDirectory(initialDirectory) is { } folder)
                {
                    picker.SuggestedStartFolder = folder;
                }

                var result = await picker.PickSaveFileAsync();
                return string.IsNullOrWhiteSpace(result?.Path) ? null : result.Path;
            }
            catch (Exception ex) when (IsCancellation(ex))
            {
                return null;
            }
        });

    public Task<IReadOnlyList<string>> PickAudioFilesAsync() =>
        RunOnUiThreadAsync<IReadOnlyList<string>>(async () =>
        {
            try
            {
                var picker = new FileOpenPicker(WindowId)
                {
                    Title = "Add audio files",
                    ViewMode = PickerViewMode.List,
                };
                AddAudioFilters(picker);

                var results = await picker.PickMultipleFilesAsync();
                return results is null
                    ? Array.Empty<string>()
                    : results
                        .Select(result => result.Path)
                        .Where(path => !string.IsNullOrWhiteSpace(path))
                        .ToArray();
            }
            catch (Exception ex) when (IsCancellation(ex))
            {
                return Array.Empty<string>();
            }
        });

    public Task<string?> PickFolderAsync() =>
        RunOnUiThreadAsync<string?>(async () =>
        {
            try
            {
                var picker = new FolderPicker(WindowId)
                {
                    Title = "Choose a folder",
                    CommitButtonText = "Select Folder",
                };

                var result = await picker.PickSingleFolderAsync();
                return string.IsNullOrWhiteSpace(result?.Path) ? null : result.Path;
            }
            catch (Exception ex) when (IsCancellation(ex))
            {
                return null;
            }
        });

    public Task<string?> PickAudioFileAsync() =>
        RunOnUiThreadAsync<string?>(async () =>
        {
            try
            {
                var picker = new FileOpenPicker(WindowId)
                {
                    Title = "Choose an audio file",
                    ViewMode = PickerViewMode.List,
                };
                AddAudioFilters(picker);

                var result = await picker.PickSingleFileAsync();
                return string.IsNullOrWhiteSpace(result?.Path) ? null : result.Path;
            }
            catch (Exception ex) when (IsCancellation(ex))
            {
                return null;
            }
        });

    private static void AddAudioFilters(FileOpenPicker picker)
    {
        foreach (var extension in AudioExtensions)
        {
            picker.FileTypeFilter.Add(extension);
        }

        // The WPF dialog offered an "All files" group after the audio group. WinRT spells
        // that wildcard as "*".
        picker.FileTypeFilter.Add("*");
    }

    /// <summary>
    /// The save picker appends <c>.fineq</c> itself, so the suggested name is shown without
    /// it. The caller's name may already carry the extension (the WPF flow included it).
    /// </summary>
    private static string SuggestedShowName(string suggestedName)
    {
        const string extension = ".fineq";
        var name = string.IsNullOrWhiteSpace(suggestedName)
            ? "Untitled Show"
            : suggestedName.Trim();

        if (name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^extension.Length];
        }

        return string.IsNullOrWhiteSpace(name) ? "Untitled Show" : name;
    }

    private static string? ExistingDirectory(string? path) =>
        !string.IsNullOrWhiteSpace(path) && Directory.Exists(path) ? path : null;

    private static bool IsCancellation(Exception exception) =>
        exception is OperationCanceledException
        || (exception is COMException com && (uint)com.HResult == ErrorCancelled);

    private static async Task<T> RunOnUiThreadAsync<T>(Func<Task<T>> action)
    {
        var dispatcher = App.UIDispatcher;
        if (dispatcher is null || dispatcher.HasThreadAccess)
        {
            return await action();
        }

        var completion = new TaskCompletionSource<T>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        if (!dispatcher.TryEnqueue(async () =>
            {
                try
                {
                    completion.TrySetResult(await action());
                }
                catch (Exception ex)
                {
                    completion.TrySetException(ex);
                }
            }))
        {
            throw new InvalidOperationException("The UI thread is shutting down.");
        }

        return await completion.Task;
    }
}
