#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace FineQ.Windows.Services;

/// <summary>
/// Small, structured application log under <c>%LOCALAPPDATA%\FineQ\logs</c>.
///
/// A line is a UTC timestamp, a level, an allow-listed uppercase code and an optional
/// cue-kind token. It never contains an exception message, file path, show or cue name,
/// URL or user name: the detail argument only accepts the fixed cue-kind tokens and the
/// code is reduced to <c>[A-Z0-9_]</c>.
///
/// <see cref="ReadExcerpt"/> returns only lines that still match the exact write format,
/// so a hand-edited or foreign line cannot leak into the redacted excerpt shown by the
/// error and crash report windows. The newest five daily files are kept for seven days.
/// </summary>
internal static class AppLog
{
    private const int MaxExcerptLines = 40;
    private const int MaxExcerptChars = 4000;
    private const int MaxLineLength = 160;
    private const int MaxDetailLength = 40;
    private const long MaxFileBytes = 2 * 1024 * 1024;
    private const int RetainDays = 7;
    private const int MaxFiles = 5;
    private const int DuplicateSeconds = 5;

    private static readonly object Gate = new();
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly string RootDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FineQ");

    // The only detail values a caller may attach. They are cue-kind tokens, never names.
    private static readonly HashSet<string> AllowedDetails = new(StringComparer.Ordinal)
    {
        "audio",
        "fade",
        "group",
        "wait",
        "control",
        "network",
        "midi",
        "memo",
        "other",
    };

    // The only shape ReadExcerpt accepts. Keep in sync with Write.
    private static readonly Regex LinePattern = new(
        @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z (INFO|WARN|ERROR) [A-Z][A-Z0-9_]{0,47}( [A-Za-z0-9_-]{1,40})?$",
        RegexOptions.CultureInvariant);

    private static string? _lastSignature;
    private static DateTime _lastWriteUtc = DateTime.MinValue;

    /// <summary>Folder that holds the daily log files. Created on first write.</summary>
    internal static string LogsDirectory { get; } = Path.Combine(RootDirectory, "logs");

    internal static void Info(string code, string? detail = null) => Write("INFO", code, detail);

    internal static void Warn(string code, string? detail = null) => Write("WARN", code, detail);

    internal static void Error(string code, string? detail = null) => Write("ERROR", code, detail);

    /// <summary>
    /// Appends one structured line. Failures are swallowed: logging must never break the
    /// running app, and a full disk or locked file is not something the operator can fix
    /// from a cue list.
    /// </summary>
    internal static void Write(string level, string code, string? detail = null)
    {
        try
        {
            var normalizedLevel = NormalizeLevel(level);
            var normalizedCode = CrashReporter.NormalizeErrorCode(code);
            var normalizedDetail = NormalizeDetail(detail);
            var now = DateTime.UtcNow;

            // Collapse a burst of the same event. A device that keeps failing must not fill
            // the log or push the useful lines out of the excerpt.
            var signature = normalizedLevel + "|" + normalizedCode + "|" + normalizedDetail;
            lock (Gate)
            {
                if (string.Equals(signature, _lastSignature, StringComparison.Ordinal)
                    && now - _lastWriteUtc < TimeSpan.FromSeconds(DuplicateSeconds))
                {
                    return;
                }

                _lastSignature = signature;
                _lastWriteUtc = now;

                Directory.CreateDirectory(LogsDirectory);
                var path = Path.Combine(LogsDirectory, FileName(now));
                if (File.Exists(path) && new FileInfo(path).Length > MaxFileBytes)
                {
                    return;
                }

                var line = now.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)
                           + " " + normalizedLevel
                           + " " + normalizedCode
                           + (normalizedDetail.Length == 0 ? "" : " " + normalizedDetail)
                           + Environment.NewLine;

                File.AppendAllText(path, line, Utf8);
                PruneLocked(now);
            }
        }
        catch (Exception error)
        {
            Debug.WriteLine("Could not write the app log: " + error.Message);
        }
    }

    /// <summary>
    /// The most recent redacted log lines, oldest first, or a plain message when the log is
    /// empty. Only lines that match the structured write format are returned.
    /// </summary>
    internal static string ReadExcerpt(int maxLines = 30)
    {
        var limit = Math.Clamp(maxLines, 1, MaxExcerptLines);

        try
        {
            if (!Directory.Exists(LogsDirectory))
            {
                return "No recent log entries.";
            }

            var files = Directory.GetFiles(LogsDirectory, "app-*.log")
                .OrderByDescending(path => Path.GetFileName(path), StringComparer.Ordinal)
                .Take(3)
                .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal)
                .ToList();

            var lines = new List<string>();
            foreach (var path in files)
            {
                try
                {
                    foreach (var line in File.ReadLines(path))
                    {
                        if (line.Length > MaxLineLength || !LinePattern.IsMatch(line))
                        {
                            continue;
                        }

                        lines.Add(line);
                        if (lines.Count > limit)
                        {
                            lines.RemoveAt(0);
                        }
                    }
                }
                catch (Exception)
                {
                    // A locked or unreadable file is skipped; the other days still count.
                }
            }

            if (lines.Count == 0)
            {
                return "No recent log entries.";
            }

            var text = string.Join(Environment.NewLine, lines);
            while (text.Length > MaxExcerptChars && lines.Count > 1)
            {
                lines.RemoveAt(0);
                text = string.Join(Environment.NewLine, lines);
            }

            return text;
        }
        catch (Exception error)
        {
            Debug.WriteLine("Could not read the app log: " + error.Message);
            return "The app log could not be read.";
        }
    }

    /// <summary>
    /// Opens the logs folder in the file manager. Returns false when the shell cannot start;
    /// callers show a short message rather than throwing from a button click.
    /// </summary>
    internal static bool TryOpenLogsFolder()
    {
        try
        {
            Directory.CreateDirectory(LogsDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = LogsDirectory,
                UseShellExecute = true,
            });

            return true;
        }
        catch (Exception error)
        {
            Debug.WriteLine("Could not open the logs folder: " + error.Message);
            return false;
        }
    }

    private static string NormalizeLevel(string? level)
    {
        return level switch
        {
            "ERROR" => "ERROR",
            "WARN" => "WARN",
            _ => "INFO",
        };
    }

    /// <summary>
    /// A detail is a token, never prose. Only the fixed cue-kind tokens are accepted, so a
    /// caller cannot pass a path, show name, cue name, URL or user name into the log.
    /// </summary>
    private static string NormalizeDetail(string? detail)
    {
        if (string.IsNullOrWhiteSpace(detail))
        {
            return "";
        }

        var token = detail.Trim();
        return token.Length <= MaxDetailLength && AllowedDetails.Contains(token) ? token : "";
    }

    private static string FileName(DateTime utcNow) =>
        "app-" + utcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".log";

    private static void PruneLocked(DateTime utcNow)
    {
        try
        {
            var cutoff = utcNow.AddDays(-RetainDays);
            var files = Directory.GetFiles(LogsDirectory, "app-*.log")
                .Select(path => new
                {
                    Path = path,
                    Name = Path.GetFileName(path),
                    Written = SafeLastWriteTimeUtc(path),
                })
                .OrderByDescending(entry => entry.Name, StringComparer.Ordinal)
                .ToList();

            for (var index = 0; index < files.Count; index++)
            {
                if (index >= MaxFiles || files[index].Written < cutoff)
                {
                    TryDelete(files[index].Path);
                }
            }
        }
        catch (Exception error)
        {
            Debug.WriteLine("Could not prune the app log: " + error.Message);
        }
    }

    private static DateTime SafeLastWriteTimeUtc(string path)
    {
        try
        {
            return File.GetLastWriteTimeUtc(path);
        }
        catch (Exception)
        {
            return DateTime.MinValue;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception)
        {
            // Cleanup is best-effort.
        }
    }
}
