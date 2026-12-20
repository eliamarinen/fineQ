#nullable enable

using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;

namespace FineQ.Windows.Services;

/// <summary>
/// Applies the fineQ executable icon to a WinUI 3 window across the title bar,
/// Alt+Tab switcher, and Windows taskbar.
///
/// Unpackaged WinUI 3 apps on Windows 10 and 11 do not always inherit the EXE's
/// <c>ApplicationIcon</c> for the taskbar button, and calling
/// <c>AppWindow.SetIcon("Assets/AppIcon.ico")</c> with a relative path fails
/// silently whenever the working directory differs from the install folder.
/// This helper resolves an absolute path next to the executable, sets the icon
/// through <c>AppWindow.SetIcon</c>, and also assigns <c>WM_SETICON</c>
/// (<c>ICON_BIG</c> and <c>ICON_SMALL</c>) directly on the HWND using
/// <c>LoadImage</c> with a fallback to the embedded EXE icon.
/// </summary>
internal static class WindowIconHelper
{
    private const uint WmSetIcon = 0x0080;
    private const nint IconSmall = 0;
    private const nint IconBig = 1;

    private const uint ImageIcon = 1;
    private const uint LrLoadFromFile = 0x00000010;

    private const int SmCxIcon = 11;
    private const int SmCyIcon = 12;
    private const int SmCxSmIcon = 49;
    private const int SmCySmIcon = 50;

    private static string? IconPath
    {
        get
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
            return File.Exists(path) ? path : null;
        }
    }

    public static void Apply(Window window)
    {
        var path = IconPath;

        if (path is not null)
        {
            try
            {
                window.AppWindow.SetIcon(path);
            }
            catch (Exception)
            {
                // Continue to Win32 WM_SETICON below.
            }
        }

        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
            if (hwnd == 0)
            {
                return;
            }

            nint bigIcon = 0;
            nint smallIcon = 0;

            if (path is not null)
            {
                var cxBig = GetSystemMetrics(SmCxIcon);
                var cyBig = GetSystemMetrics(SmCyIcon);
                var cxSmall = GetSystemMetrics(SmCxSmIcon);
                var cySmall = GetSystemMetrics(SmCySmIcon);

                bigIcon = LoadImageW(0, path, ImageIcon, cxBig, cyBig, LrLoadFromFile);
                smallIcon = LoadImageW(0, path, ImageIcon, cxSmall, cySmall, LrLoadFromFile);
            }

            if (bigIcon == 0 || smallIcon == 0)
            {
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exePath))
                {
                    if (ExtractIconExW(exePath, 0, out var extractedLarge, out var extractedSmall, 1) > 0)
                    {
                        if (bigIcon == 0)
                        {
                            bigIcon = extractedLarge;
                        }
                        if (smallIcon == 0)
                        {
                            smallIcon = extractedSmall;
                        }
                    }
                }
            }

            if (bigIcon != 0)
            {
                SendMessageW(hwnd, WmSetIcon, IconBig, bigIcon);
            }

            if (smallIcon != 0)
            {
                SendMessageW(hwnd, WmSetIcon, IconSmall, smallIcon);
            }
        }
        catch (Exception)
        {
            // Window icon setup is best-effort and must not block window creation.
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint LoadImageW(
        nint hInst,
        string name,
        uint type,
        int cx,
        int cy,
        uint fuLoad);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageW(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(
        string lpszFile,
        int nIconIndex,
        out nint phiconLarge,
        out nint phiconSmall,
        uint nIcons);
}
