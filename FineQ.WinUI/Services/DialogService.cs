#nullable enable

using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using FineQ_WinUI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FineQ.Windows.Services;

/// <summary>
/// <see cref="IDialogService"/> backed by WinUI <see cref="ContentDialog"/>.
///
/// WinUI allows only one content dialog per <see cref="XamlRoot"/> at a time, so calls are
/// serialized with a per-root gate. Calls made before the window has a XamlRoot resolve to
/// <see cref="DialogResult.None"/> instead of throwing.
/// </summary>
internal sealed class DialogService : IDialogService
{
    private static readonly ConditionalWeakTable<XamlRoot, SemaphoreSlim> Gates = new();

    public async Task<DialogResult> ShowAsync(
        string title,
        string message,
        DialogButtons buttons)
    {
        var dispatcher = App.UIDispatcher;
        if (dispatcher is not null && !dispatcher.HasThreadAccess)
        {
            var completion = new TaskCompletionSource<DialogResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            if (!dispatcher.TryEnqueue(async () =>
                {
                    try
                    {
                        completion.TrySetResult(await ShowAsync(title, message, buttons));
                    }
                    catch (Exception ex)
                    {
                        completion.TrySetException(ex);
                    }
                }))
            {
                return DialogResult.None;
            }

            return await completion.Task;
        }

        var xamlRoot = App.Window?.Content?.XamlRoot;
        if (xamlRoot is null)
        {
            return DialogResult.None;
        }

        var gate = Gates.GetValue(xamlRoot, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            var dialog = CreateDialog(title, message, buttons);
            dialog.XamlRoot = xamlRoot;
            var result = await dialog.ShowAsync();
            return Map(result, buttons);
        }
        finally
        {
            gate.Release();
        }
    }

    private static ContentDialog CreateDialog(
        string title,
        string message,
        DialogButtons buttons)
    {
        var dialog = new ContentDialog
        {
            Content = new TextBlock
            {
                Text = message ?? string.Empty,
                TextWrapping = TextWrapping.Wrap,
            },
        };

        if (!string.IsNullOrWhiteSpace(title))
        {
            dialog.Title = title;
        }

        switch (buttons)
        {
            case DialogButtons.DeleteCancel:
                // DefaultButton = Primary confirms with Enter; CloseButton dismisses with Escape.
                dialog.PrimaryButtonText = "Delete";
                dialog.CloseButtonText = "Cancel";
                dialog.DefaultButton = ContentDialogButton.Primary;
                break;

            case DialogButtons.Ok:
                dialog.CloseButtonText = "OK";
                dialog.DefaultButton = ContentDialogButton.Close;
                break;

            case DialogButtons.YesNo:
                dialog.PrimaryButtonText = "Yes";
                dialog.CloseButtonText = "No";
                dialog.DefaultButton = ContentDialogButton.Primary;
                break;

            case DialogButtons.YesNoCancel:
                dialog.PrimaryButtonText = "Yes";
                dialog.SecondaryButtonText = "No";
                dialog.CloseButtonText = "Cancel";
                dialog.DefaultButton = ContentDialogButton.Primary;
                break;

            case DialogButtons.SaveDontSaveCancel:
                dialog.PrimaryButtonText = "Save";
                dialog.SecondaryButtonText = "Don’t save";
                dialog.CloseButtonText = "Cancel";
                dialog.DefaultButton = ContentDialogButton.Primary;
                break;
        }

        return dialog;
    }

    /// <summary>
    /// Maps the dialog's button back onto WPF <c>MessageBoxResult</c> semantics: a Yes/No
    /// dialog dismissed with Escape counts as No, and an OK dialog always counts as Ok.
    /// </summary>
    private static DialogResult Map(ContentDialogResult result, DialogButtons buttons) =>
        buttons switch
        {
            DialogButtons.Ok => DialogResult.Ok,
            DialogButtons.YesNo => result == ContentDialogResult.Primary
                ? DialogResult.Yes
                : DialogResult.No,
            _ => result switch
            {
                ContentDialogResult.Primary => DialogResult.Yes,
                ContentDialogResult.Secondary => DialogResult.No,
                _ => DialogResult.Cancel,
            },
        };
}
