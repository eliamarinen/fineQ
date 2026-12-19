#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace FineQ.Windows.Services;

/// <summary>
/// True external OS crash-report dialog using Win32 <c>TaskDialogIndirect</c>
/// (<c>comctl32.dll</c>), the Windows equivalent of macOS <c>NSAlert</c>.
///
/// Runs outside the WinUI window so it is never clipped, expands the redacted log
/// excerpt natively, and handles Copy Details / Send Report in place via callback
/// without restarting the modal dialog.
/// </summary>
internal static class NativeCrashDialog
{
    private const int ContinueButtonId = 1001;
    private const int CopyButtonId = 1002;
    private const int OpenLogsButtonId = 1003;
    private const int SendButtonId = 1004;

    private const uint TDF_ALLOW_DIALOG_CANCELLATION = 0x0008;
    private const uint TDF_SIZE_TO_CONTENT = 0x01000000;
    private const uint TDN_BUTTON_CLICKED = 2;
    private const uint TDM_SET_ELEMENT_TEXT = 0x0400 + 108;
    private const int TDE_FOOTER = 2;
    private const int S_OK = 0;
    private const int S_FALSE = 1;
    private const uint CF_UNICODETEXT = 13;
    private const uint GMEM_MOVEABLE = 0x0002;

    // TD_WARNING_ICON = MAKEINTRESOURCEW(-1) = 0xFFFF
    private static readonly IntPtr WarningIcon = unchecked((IntPtr)(ushort)0xFFFF);

    private const int ExcerptLines = 40;

    /// <summary>
    /// Shows the native task dialog. Returns <c>true</c> if shown and dismissed,
    /// or <c>false</c> if the caller should fall back to <c>CrashReportWindow</c>.
    /// </summary>
    internal static bool TryShow(CrashReporter.CrashReportNotice notice, IntPtr ownerHwnd)
    {
        try
        {
            var code = CrashReporter.NormalizeErrorCode(notice.ErrorCode);
            var when = FormatWhen(notice.OccurredAt);
            var version = FormatVersion(notice);
            var reportLabel = string.Equals(notice.Kind, "hang", StringComparison.Ordinal)
                ? "Local hang report kept on this PC"
                : "Local crash report kept on this PC";
            var excerpt = AppLog.ReadExcerpt(ExcerptLines);
            var consent = CrashReporter.Current.ConsentEnabled;
            var privacy = consent
                ? "Anonymous reporting is on. Uploads happen in the background; this alert cannot confirm delivery."
                : "Anonymous reporting is off. Nothing is uploaded. The report and log files stay on this PC.";

            var metadata = new StringBuilder()
                .Append("Code: ").AppendLine(code)
                .Append("When: ").AppendLine(when)
                .Append("Version: ").AppendLine(version)
                .Append("Report: ").AppendLine(reportLabel)
                .ToString();

            var content = new StringBuilder()
                .AppendLine("The last session ended without shutting down. A redacted report was kept on this PC for this launch.")
                .AppendLine()
                .Append(metadata)
                .ToString();

            var details = new StringBuilder()
                .AppendLine("fineQ crash report")
                .Append(metadata)
                .Append("Reporting: ").AppendLine(consent ? "on" : "off")
                .AppendLine()
                .AppendLine("Recent events (redacted):")
                .AppendLine(excerpt)
                .ToString();

            var allocations = new List<IntPtr>();
            IntPtr AllocString(string text)
            {
                var ptr = Marshal.StringToHGlobalUni(text);
                allocations.Add(ptr);
                return ptr;
            }

            try
            {
                var buttonList = new List<TASKDIALOG_BUTTON>
                {
                    new() { nButtonID = ContinueButtonId, pszButtonText = AllocString("Continue") },
                    new() { nButtonID = CopyButtonId, pszButtonText = AllocString("Copy Details") },
                    new() { nButtonID = OpenLogsButtonId, pszButtonText = AllocString("Show Logs in Explorer") },
                };
                if (consent)
                {
                    buttonList.Add(new TASKDIALOG_BUTTON
                    {
                        nButtonID = SendButtonId,
                        pszButtonText = AllocString("Send Report"),
                    });
                }

                var buttonsSize = Marshal.SizeOf<TASKDIALOG_BUTTON>() * buttonList.Count;
                var buttonsPtr = Marshal.AllocHGlobal(buttonsSize);
                allocations.Add(buttonsPtr);
                for (var i = 0; i < buttonList.Count; i++)
                {
                    Marshal.StructureToPtr(
                        buttonList[i],
                        IntPtr.Add(buttonsPtr, i * Marshal.SizeOf<TASKDIALOG_BUTTON>()),
                        fDeleteOld: false);
                }

                TaskDialogCallback callback = (hwnd, msg, wParam, _, _) =>
                {
                    if (msg != TDN_BUTTON_CLICKED)
                    {
                        return S_OK;
                    }

                    var buttonId = (int)wParam;
                    if (buttonId == CopyButtonId)
                    {
                        SetFooter(hwnd, TryCopyToClipboard(details)
                            ? "Details copied to the clipboard."
                            : "Could not copy the details to the clipboard.");
                        return S_FALSE;
                    }

                    if (buttonId == OpenLogsButtonId)
                    {
                        if (AppLog.TryOpenLogsFolder())
                        {
                            return S_OK;
                        }

                        SetFooter(hwnd, "Could not open the logs folder.");
                        return S_FALSE;
                    }

                    if (buttonId == SendButtonId)
                    {
                        if (!CrashReporter.Current.ConsentEnabled)
                        {
                            SetFooter(hwnd, "Anonymous reporting is off, so nothing was sent.");
                            return S_FALSE;
                        }

                        CrashReporter.Current.RequestSend();
                        SetFooter(hwnd, "Upload requested. The report is queued and sent in the background.");
                        return S_FALSE;
                    }

                    return S_OK;
                };

                var config = new TASKDIALOGCONFIG
                {
                    cbSize = (uint)Marshal.SizeOf<TASKDIALOGCONFIG>(),
                    hwndParent = ownerHwnd,
                    dwFlags = TDF_ALLOW_DIALOG_CANCELLATION | TDF_SIZE_TO_CONTENT,
                    pszWindowTitle = AllocString("fineQ crash report"),
                    hMainIcon = WarningIcon,
                    pszMainInstruction = AllocString("fineQ closed unexpectedly"),
                    pszContent = AllocString(content),
                    cButtons = (uint)buttonList.Count,
                    pButtons = buttonsPtr,
                    nDefaultButton = ContinueButtonId,
                    pszExpandedInformation = AllocString(excerpt),
                    pszExpandedControlText = AllocString("Hide recent events"),
                    pszCollapsedControlText = AllocString("Show recent events (redacted)"),
                    pszFooter = AllocString(privacy),
                    pfCallback = callback,
                };

                var hr = TaskDialogIndirect(ref config, out _, out _, out _);
                // Keep callback delegate alive until the native call returns.
                GC.KeepAlive(callback);
                return hr == S_OK;
            }
            finally
            {
                foreach (var ptr in allocations)
                {
                    Marshal.FreeHGlobal(ptr);
                }
            }
        }
        catch (Exception error)
        {
            Debug.WriteLine("TaskDialogIndirect failed; falling back to CrashReportWindow: " + error.Message);
            return false;
        }
    }

    private static void SetFooter(IntPtr hwnd, string text)
    {
        var ptr = Marshal.StringToHGlobalUni(text);
        try
        {
            SendMessage(hwnd, TDM_SET_ELEMENT_TEXT, (IntPtr)TDE_FOOTER, ptr);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private static bool TryCopyToClipboard(string text)
    {
        if (!OpenClipboard(IntPtr.Zero))
        {
            return false;
        }

        try
        {
            if (!EmptyClipboard())
            {
                return false;
            }

            var bytes = (text.Length + 1) * sizeof(char);
            var hMem = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)bytes);
            if (hMem == IntPtr.Zero)
            {
                return false;
            }

            var target = GlobalLock(hMem);
            if (target == IntPtr.Zero)
            {
                GlobalFree(hMem);
                return false;
            }

            try
            {
                Marshal.Copy(text.ToCharArray(), 0, target, text.Length);
                Marshal.WriteInt16(target, text.Length * sizeof(char), 0);
            }
            finally
            {
                GlobalUnlock(hMem);
            }

            // Windows takes ownership of hMem once SetClipboardData succeeds; free only on failure.
            if (SetClipboardData(CF_UNICODETEXT, hMem) == IntPtr.Zero)
            {
                GlobalFree(hMem);
                return false;
            }

            return true;
        }
        finally
        {
            CloseClipboard();
        }
    }

    private static string FormatWhen(string? occurredAt)
    {
        if (DateTimeOffset.TryParse(
                occurredAt,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var parsed))
        {
            return parsed.ToLocalTime().ToString("f", CultureInfo.CurrentCulture);
        }

        return "Unknown";
    }

    private static string FormatVersion(CrashReporter.CrashReportNotice notice)
    {
        var version = string.IsNullOrWhiteSpace(notice.AppVersion)
            ? CrashReporter.AppVersion
            : notice.AppVersion;
        var build = string.IsNullOrWhiteSpace(notice.AppBuild)
            ? CrashReporter.AppBuild
            : notice.AppBuild;

        return "fineQ " + version + " (build " + build + ")";
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int TaskDialogCallback(
        IntPtr hwnd,
        uint msg,
        UIntPtr wParam,
        IntPtr lParam,
        IntPtr lpRefData);

    // Win32 commctrl.h defines TASKDIALOG structs with 1-byte packing.
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct TASKDIALOG_BUTTON
    {
        public int nButtonID;
        public IntPtr pszButtonText;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct TASKDIALOGCONFIG
    {
        public uint cbSize;
        public IntPtr hwndParent;
        public IntPtr hInstance;
        public uint dwFlags;
        public uint dwCommonButtons;
        public IntPtr pszWindowTitle;
        public IntPtr hMainIcon;
        public IntPtr pszMainInstruction;
        public IntPtr pszContent;
        public uint cButtons;
        public IntPtr pButtons;
        public int nDefaultButton;
        public uint cRadioButtons;
        public IntPtr pRadioButtons;
        public int nDefaultRadioButton;
        public IntPtr pszVerificationText;
        public IntPtr pszExpandedInformation;
        public IntPtr pszExpandedControlText;
        public IntPtr pszCollapsedControlText;
        public IntPtr hFooterIcon;
        public IntPtr pszFooter;
        public TaskDialogCallback? pfCallback;
        public IntPtr lpCallbackData;
        public uint cxWidth;
    }

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern int TaskDialogIndirect(
        ref TASKDIALOGCONFIG pTaskConfig,
        out int pnButton,
        out int pnRadioButton,
        [MarshalAs(UnmanagedType.Bool)] out bool pfVerificationFlagChecked);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);
}
