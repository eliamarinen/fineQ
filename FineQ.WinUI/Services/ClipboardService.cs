#nullable enable

using System;
using System.Threading.Tasks;
using FineQ_WinUI;
using Windows.ApplicationModel.DataTransfer;

namespace FineQ.Windows.Services;

/// <summary>
/// <see cref="IClipboardService"/> backed by the WinRT clipboard.
/// </summary>
internal sealed class ClipboardService : IClipboardService
{
    public Task SetTextAsync(string text)
    {
        var dispatcher = App.UIDispatcher;
        if (dispatcher is null || dispatcher.HasThreadAccess)
        {
            SetText(text);
            return Task.CompletedTask;
        }

        var completion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        if (!dispatcher.TryEnqueue(() =>
            {
                try
                {
                    SetText(text);
                    completion.TrySetResult();
                }
                catch (Exception ex)
                {
                    completion.TrySetException(ex);
                }
            }))
        {
            completion.TrySetCanceled();
        }

        return completion.Task;
    }

    private static void SetText(string text)
    {
        var package = new DataPackage();
        package.SetText(text ?? string.Empty);
        Clipboard.SetContent(package);
    }
}
