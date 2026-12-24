#nullable enable

using System;
using System.IO;

namespace FineQ.Windows.Services;

/// <summary>
/// Persists whether the Windows onboarding popover tour has been completed,
/// and raises a replay signal when requested from Settings.
/// </summary>
public static class OnboardingService
{
    public const string DocsUrl = "https://eliamarinen.github.io/fineQ/";

    public static event EventHandler? ReplayRequested;

    public static bool IsCompleted()
    {
        try
        {
            var path = StateFilePath();
            return File.Exists(path)
                && string.Equals(File.ReadAllText(path).Trim(), "done", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static void MarkCompleted()
    {
        try
        {
            var path = StateFilePath();
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(path, "done");
        }
        catch (Exception)
        {
        }
    }

    public static void RequestReplay() => ReplayRequested?.Invoke(null, EventArgs.Empty);

    private static string StateFilePath()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "fineQ");
        return Path.Combine(dir, "onboarding-complete.txt");
    }
}
