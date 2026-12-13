#nullable enable

using System;
using System.Buffers;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace FineQ.Windows.Services;

/// <summary>
/// Anonymous, opt-in crash and error reporting for the Windows app.
///
/// The local half of the reporter is always active: a redacted JSON report is written under
/// <c>%LOCALAPPDATA%\FineQ\crashes</c> for unhandled exceptions and for a missed heartbeat.
/// Nothing is sent anywhere until the operator enables consent in Settings. The network half
/// enrolls a P-256 device key, signs requests with the canonical strings from
/// <c>services/fineq-reports/PROTOCOL.md</c>, and posts queued reports to
/// <c>https://reports.fineq.puriteum.com</c>.
///
/// Reports deliberately contain no free-text error message, file path, show title, cue name,
/// URL or username. Stack frames keep only a module name, a type/method symbol and a source
/// file basename. The service caps local reports at ten and seven days.
/// </summary>
internal sealed class CrashReporter
{
    internal const string AppId = "fineq-windows";

    private const string BaseUrl = "https://reports.fineq.puriteum.com";
    private const string CanonicalHost = "reports.fineq.puriteum.com";
    private const int ConsentVersion = 1;
    private const int RetainDays = 7;
    private const int MaxLocalReports = 10;
    private const int MaxStackFrames = 40;
    private const int MaxReportBytes = 32 * 1024;
    private const int MaxSentIds = 300;
    private const int HeartbeatSeconds = 30;
    private const int MaxUploadAttempts = 5;
    private const int MaxEnrollAttempts = 3;

    private static readonly Lazy<CrashReporter> Shared =
        new(() => new CrashReporter(), LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Process-wide reporter used by App and the privacy settings view.</summary>
    internal static CrashReporter Current => Shared.Value;

    private static readonly string RootDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FineQ");

    private static readonly string CrashDirectory = Path.Combine(RootDirectory, "crashes");
    private static readonly string StatePath = Path.Combine(RootDirectory, "reporting.json");
    private static readonly string HeartbeatPath = Path.Combine(RootDirectory, "reporting-heartbeat.json");
    private static readonly string SentPath = Path.Combine(RootDirectory, "reporting-sent.json");
    private static readonly string NotifiedPath = Path.Combine(RootDirectory, "reporting-notified.json");
    private static readonly string FallbackKeyPath = Path.Combine(RootDirectory, "reporting-key.bin");

    private static readonly JsonSerializerOptions ReportJson = new()
    {
        WriteIndented = false,
    };

    private static readonly JsonSerializerOptions StateJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    private static readonly HashSet<string> AllowedCueKinds = new(StringComparer.Ordinal)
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

    private readonly object _gate = new();
    private readonly object _heartbeatGate = new();
    private readonly SemaphoreSlim _flushGate = new(1, 1);
    private readonly HashSet<string> _sentIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _notifiedIds = new(StringComparer.Ordinal);
    private readonly DateTime _processStartedUtc = DateTime.UtcNow;
    private readonly string _sessionId = Guid.NewGuid().ToString("D");
    private readonly Lazy<HttpClient> _http = new(() => new HttpClient
    {
        Timeout = TimeSpan.FromSeconds(20),
    });

    private ReportingState _state = new();
    private Timer? _heartbeatTimer;
    private DateTime? _sessionStartedUtc;
    private int _initialized;
    private int _shutdown;
    private int _flushScheduled;
    private int _generation;

    private CrashReporter()
    {
        try
        {
            EnsureDirectory();
            LoadState();
            LoadSent();
            LoadNotified();
        }
        catch (Exception error)
        {
            Debug.WriteLine("Could not initialize the crash reporter: " + error.Message);
        }
    }

    /// <summary>
    /// Starts the heartbeat and detects a missed heartbeat from the previous run. Safe to call
    /// once from App startup; repeated calls are ignored.
    /// </summary>
    internal void Initialize()
    {
        if (Interlocked.Exchange(ref _initialized, 1) != 0)
        {
            return;
        }

        try
        {
            EnsureDirectory();
            LoadState();
            LoadSent();
            LoadNotified();
            DetectUnexpectedTermination();
            CleanupReports();

            _sessionStartedUtc = DateTime.UtcNow;
            WriteHeartbeat();
            _heartbeatTimer = new Timer(
                _ => WriteHeartbeat(),
                state: null,
                dueTime: TimeSpan.FromSeconds(HeartbeatSeconds),
                period: TimeSpan.FromSeconds(HeartbeatSeconds));

            if (ConsentEnabled)
            {
                ScheduleFlush();
            }
        }
        catch (Exception error)
        {
            Debug.WriteLine("Could not start the crash reporter: " + error.Message);
        }
    }

    /// <summary>
    /// Marks the current run as clean. Deleting the heartbeat stops the next launch from
    /// treating a normal exit as an unexpected termination. Safe to call more than once.
    /// </summary>
    internal void Shutdown()
    {
        if (Volatile.Read(ref _initialized) == 0)
        {
            // Never delete a heartbeat that belongs to a run this process did not start; it
            // may be the evidence the next launch needs.
            return;
        }

        if (Interlocked.Exchange(ref _shutdown, 1) != 0)
        {
            return;
        }

        try
        {
            _heartbeatTimer?.Dispose();
            _heartbeatTimer = null;
        }
        catch (Exception)
        {
            // A timer that is already gone is fine.
        }

        // Timer.Dispose does not wait for an in-flight callback, so the same gate is used by
        // WriteHeartbeat. The delete wins once the callback returns.
        lock (_heartbeatGate)
        {
            TryDelete(HeartbeatPath);
        }
    }

    /// <summary>Whether the operator opted in to uploading anonymous reports.</summary>
    internal bool ConsentEnabled
    {
        get
        {
            lock (_gate)
            {
                return _state.Consent;
            }
        }
    }

    /// <summary>Number of local report files currently kept on this PC.</summary>
    internal int LocalReportCount
    {
        get
        {
            try
            {
                return Directory.Exists(CrashDirectory)
                    ? Directory.GetFiles(CrashDirectory, "report-*.json").Length
                    : 0;
            }
            catch (Exception)
            {
                return 0;
            }
        }
    }

    /// <summary>Current app version, matching the value stored in a report.</summary>
    internal static string AppVersion => AppVersionValue;

    /// <summary>Current app build number, matching the value stored in a report.</summary>
    internal static string AppBuild => AppBuildValue;

    /// <summary>
    /// Maps any caller string to the stable uppercase code used in reports and logs. Shared
    /// by the error window, the crash report window and the app log so a code is spelled the
    /// same everywhere.
    /// </summary>
    internal static string NormalizeErrorCode(string? code) => NormalizeCode(code);

    /// <summary>Short, non-secret enrollment status for the privacy settings page.</summary>
    internal string EnrollmentStatus
    {
        get
        {
            ReportingState state = SnapshotState();
            if (string.IsNullOrWhiteSpace(state.InstallId) || string.IsNullOrWhiteSpace(state.KeyId))
            {
                return "Not enrolled";
            }

            var id = state.InstallId!;
            var shortId = id.Length <= 8 ? id : id.Substring(0, 8) + "\u2026";
            return "Enrolled (" + shortId + ")";
        }
    }

    /// <summary>
    /// Opt in or out. Disabling consent never deletes local reports; it only stops all
    /// enrollment and upload work.
    /// </summary>
    internal void SetConsent(bool enabled)
    {
        try
        {
            lock (_gate)
            {
                _state.Consent = enabled;
                _state.ConsentVersion = ConsentVersion;
                SaveStateLocked();
            }

            if (enabled)
            {
                ScheduleFlush();
            }
        }
        catch (Exception error)
        {
            Debug.WriteLine("Could not change reporting consent: " + error.Message);
        }
    }

    /// <summary>
    /// Records a non-crashing error with an allow-listed code and cue kind. Use
    /// <see cref="CaptureException"/> when a managed exception is available.
    /// </summary>
    internal void Report(string code, string cueKind)
    {
        WriteReport("error", code, cueKind, exception: null);
    }

    /// <summary>Records an error with an explicit protocol kind (crash, error or hang).</summary>
    internal void Report(string code, string cueKind, string kind)
    {
        WriteReport(kind, code, cueKind, exception: null);
    }

    /// <summary>
    /// Records a managed exception. Only the type/method frames are stored; the exception
    /// message and any file paths or URLs are intentionally discarded.
    /// </summary>
    internal void CaptureException(Exception? exception, string kind, string code, string cueKind)
    {
        WriteReport(kind, code, cueKind, exception);
    }

    /// <summary>
    /// Asks for an upload attempt of the queued local reports. Only has an effect when the
    /// operator enabled consent; delivery happens in the background, so callers must not
    /// present this as a completed upload.
    /// </summary>
    internal void RequestSend()
    {
        if (!ConsentEnabled)
        {
            return;
        }

        ScheduleFlush();
    }

    /// <summary>
    /// The newest local crash or hang report from an earlier run that this PC has not shown
    /// yet. Marks every earlier-run crash report as shown so the same report does not open a
    /// window on every launch. Returns null when the current run has no old crash report.
    /// </summary>
    internal CrashReportNotice? TakeCrashReportNotice()
    {
        try
        {
            EnsureDirectory();
            LoadNotified();

            var pending = new List<(string ReportId, CrashReportNotice Notice)>();
            foreach (var path in Directory.GetFiles(CrashDirectory, "report-*.json")
                         .OrderByDescending(path => Path.GetFileName(path), StringComparer.Ordinal))
            {
                try
                {
                    using var stream = File.OpenRead(path);
                    using var document = JsonDocument.Parse(stream);
                    var root = document.RootElement;

                    var reportId = ReadString(root, "report_id") ?? "";
                    if (reportId.Length == 0 || IsNotified(reportId))
                    {
                        continue;
                    }

                    var kind = ReadString(root, "kind") ?? "";
                    if (!string.Equals(kind, "crash", StringComparison.Ordinal)
                        && !string.Equals(kind, "hang", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    // A crash captured by this run is handled by the fatal error window, not
                    // by the next-launch report.
                    var sessionId = ReadString(root, "session_id") ?? "";
                    if (string.Equals(sessionId, _sessionId, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    pending.Add((reportId, new CrashReportNotice(
                        ErrorCode: NormalizeCode(ReadString(root, "error_code")),
                        OccurredAt: Cap(ReadString(root, "occurred_at"), 64),
                        AppVersion: Cap(ReadString(root, "app_version"), 64),
                        AppBuild: Cap(ReadString(root, "app_build"), 32),
                        ReportId: reportId,
                        Kind: kind)));
                }
                catch (Exception)
                {
                    // A partially written or tampered report is skipped.
                }
            }

            foreach (var entry in pending)
            {
                MarkNotified(entry.ReportId);
            }

            return pending.Count == 0 ? null : pending[0].Notice;
        }
        catch (Exception error)
        {
            Debug.WriteLine("Could not read the previous crash report: " + error.Message);
            return null;
        }
    }

    /// <summary>
    /// Returns the newest local report as text for the Settings preview. This is a local file
    /// read only; it never performs a network request.
    /// </summary>
    internal string PreviewLatestReport()
    {
        try
        {
            if (!Directory.Exists(CrashDirectory))
            {
                return "No local reports.";
            }

            var latest = Directory.GetFiles(CrashDirectory, "report-*.json")
                .OrderByDescending(path => Path.GetFileName(path), StringComparer.Ordinal)
                .FirstOrDefault();

            if (latest is null)
            {
                return "No local reports.";
            }

            var info = new FileInfo(latest);
            var text = File.ReadAllText(latest);
            if (text.Length > MaxReportBytes + 2048)
            {
                text = text.Substring(0, MaxReportBytes + 2048) + "\n...";
            }

            return "File: " + Path.GetFileName(latest) + "\n" +
                   "Written: " + info.LastWriteTimeUtc.ToString("u", CultureInfo.InvariantCulture) + "\n\n" +
                   text;
        }
        catch (Exception error)
        {
            return "Could not read local reports: " + error.Message;
        }
    }

    /// <summary>Deletes every local report file and the upload bookkeeping. Returns the count.</summary>
    internal int DeleteLocalReports()
    {
        var deleted = 0;

        try
        {
            if (Directory.Exists(CrashDirectory))
            {
                foreach (var path in Directory.GetFiles(CrashDirectory, "report-*.json"))
                {
                    if (TryDelete(path))
                    {
                        deleted++;
                    }
                }
            }
        }
        catch (Exception error)
        {
            Debug.WriteLine("Could not delete local reports: " + error.Message);
        }

        try
        {
            lock (_gate)
            {
                _sentIds.Clear();
                SaveSentLocked();
            }
        }
        catch (Exception)
        {
            // Upload bookkeeping is best-effort.
        }

        return deleted;
    }

    /// <summary>
    /// Forgets the install ID and device key. A fresh key and install ID are created the next
    /// time the app starts with consent enabled. Local reports are left in place.
    /// </summary>
    internal void ResetInstallId()
    {
        ReportingState old;

        try
        {
            lock (_gate)
            {
                old = SnapshotStateLocked();
                _state.InstallId = null;
                _state.KeyId = null;
                _state.PublicKey = null;
                _state.KeyStore = null;
                _state.KeyName = null;
                _state.EnrolledAt = null;
                _state.Sequence = 0;
                SaveStateLocked();
            }

            Interlocked.Increment(ref _generation);
            DeleteStoredKey(old);
        }
        catch (Exception error)
        {
            Debug.WriteLine("Could not reset the reporting install ID: " + error.Message);
        }
    }

    private void WriteReport(
        string kind,
        string code,
        string cueKind,
        Exception? exception,
        string? occurredAt = null,
        string? sessionId = null,
        double? uptimeSeconds = null)
    {
        try
        {
            EnsureDirectory();
            var payload = BuildPayload(kind, code, cueKind, exception, occurredAt, sessionId, uptimeSeconds);
            var bytes = SerializeCapped(payload);

            var stamp = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture);
            var path = Path.Combine(CrashDirectory, "report-" + stamp + "-" + payload.ReportId + ".json");
            WriteBytesAtomic(path, bytes);
            CleanupReports();

            if (ConsentEnabled)
            {
                ScheduleFlush();
            }
        }
        catch (Exception error)
        {
            Debug.WriteLine("Could not write the local error report: " + error.Message);
        }
    }

    private ReportPayload BuildPayload(
        string kind,
        string code,
        string cueKind,
        Exception? exception,
        string? occurredAt,
        string? sessionId,
        double? uptimeSeconds)
    {
        var now = DateTime.UtcNow;
        var stack = new List<StackFramePayload>();
        AppendFrames(stack, exception, depth: 0);

        var started = _sessionStartedUtc ?? _processStartedUtc;
        var uptime = uptimeSeconds ?? (now - started).TotalSeconds;
        var uptimeRounded = double.IsFinite(uptime)
            ? (int)Math.Clamp(Math.Round(uptime), 0, 315_360_000)
            : 0;

        return new ReportPayload
        {
            SchemaVersion = 1,
            ReportId = Guid.NewGuid().ToString("D"),
            OccurredAt = string.IsNullOrWhiteSpace(occurredAt)
                ? FormatRfc3339(now)
                : occurredAt!,
            Kind = NormalizeKind(kind),
            AppVersion = AppVersionValue,
            AppBuild = AppBuildValue,
            OsName = "windows",
            OsVersion = OperatingSystemVersionValue,
            Arch = ArchitectureValue,
            Locale = LocaleValue,
            CueKind = NormalizeCueKind(cueKind),
            ErrorCode = NormalizeCode(code),
            Stack = stack,
            UptimeSeconds = uptimeRounded,
            SessionId = string.IsNullOrWhiteSpace(sessionId) ? _sessionId : sessionId!,
            ConsentVersion = ConsentVersion,
        };
    }

    private static void AppendFrames(List<StackFramePayload> frames, Exception? exception, int depth)
    {
        if (exception is null || frames.Count >= MaxStackFrames || depth > 3)
        {
            return;
        }

        if (exception is AggregateException aggregate)
        {
            foreach (var inner in aggregate.InnerExceptions)
            {
                AppendFrames(frames, inner, depth + 1);
            }

            return;
        }

        try
        {
            var trace = new StackTrace(exception, fNeedFileInfo: true);
            var traceFrames = trace.GetFrames();
            if (traceFrames is not null)
            {
                foreach (var frame in traceFrames)
                {
                    if (frames.Count >= MaxStackFrames)
                    {
                        break;
                    }

                    frames.Add(ToStackFrame(frame));
                }
            }
        }
        catch (Exception)
        {
            // A stack that cannot be inspected must not prevent the report.
        }

        AppendFrames(frames, exception.InnerException, depth + 1);
    }

    private static StackFramePayload ToStackFrame(StackFrame frame)
    {
        var module = "";
        var symbol = "";
        var inApp = false;

        try
        {
            MethodBase? method = frame.GetMethod();
            if (method is not null)
            {
                var assembly = method.Module.Assembly;
                module = Cap(CleanToken(assembly.GetName().Name ?? "unknown"), 80);
                var typeName = method.DeclaringType?.Name ?? "";
                var methodName = method.Name;
                symbol = Cap(
                    CleanToken(string.IsNullOrEmpty(typeName) ? methodName : typeName + "." + methodName),
                    160);
                inApp = ReferenceEquals(assembly, typeof(CrashReporter).Assembly)
                        || (assembly.GetName().Name?.StartsWith("FineQ", StringComparison.OrdinalIgnoreCase) ?? false);
            }
        }
        catch (Exception)
        {
            // Leave the placeholder values.
        }

        var file = "";
        try
        {
            var raw = frame.GetFileName();
            if (!string.IsNullOrEmpty(raw))
            {
                var name = Path.GetFileName(raw);
                var extension = Path.GetExtension(name);
                if (string.Equals(extension, ".cs", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(extension, ".xaml", StringComparison.OrdinalIgnoreCase))
                {
                    file = Cap(CleanToken(name), 80);
                }
            }
        }
        catch (Exception)
        {
            // File information is optional.
        }

        var line = 1;
        try
        {
            line = Math.Max(1, frame.GetFileLineNumber());
        }
        catch (Exception)
        {
            // Line information is optional.
        }

        return new StackFramePayload
        {
            Module = module.Length == 0 ? "unknown" : module,
            Symbol = symbol.Length == 0 ? "unknown" : symbol,
            File = file,
            Line = line,
            InApp = inApp,
        };
    }

    private static byte[] SerializeCapped(ReportPayload payload)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, ReportJson);
        while (bytes.Length > MaxReportBytes && payload.Stack.Count > 0)
        {
            payload.Stack.RemoveAt(payload.Stack.Count - 1);
            bytes = JsonSerializer.SerializeToUtf8Bytes(payload, ReportJson);
        }

        if (bytes.Length > MaxReportBytes)
        {
            payload.Stack.Clear();
            bytes = JsonSerializer.SerializeToUtf8Bytes(payload, ReportJson);
        }

        return bytes;
    }

    private void DetectUnexpectedTermination()
    {
        try
        {
            if (!File.Exists(HeartbeatPath))
            {
                return;
            }

            HeartbeatRecord? previous = null;
            try
            {
                previous = JsonSerializer.Deserialize<HeartbeatRecord>(
                    File.ReadAllText(HeartbeatPath),
                    StateJson);
            }
            catch (Exception)
            {
                // A corrupt heartbeat is discarded below rather than reported.
            }

            if (previous is not null
                && !previous.Clean
                && !string.IsNullOrWhiteSpace(previous.StartedAt))
            {
                var occurred = DateTimeOffset.UtcNow;
                if (DateTimeOffset.TryParse(
                        previous.LastBeat,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind,
                        out var lastBeat))
                {
                    occurred = lastBeat;
                }

                var uptime = 0.0;
                if (DateTimeOffset.TryParse(
                        previous.StartedAt,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind,
                        out var started))
                {
                    uptime = Math.Max(0, (occurred - started).TotalSeconds);
                }

                string? sessionId = null;
                if (Guid.TryParseExact(previous.SessionId, "D", out var parsedSession))
                {
                    sessionId = parsedSession.ToString("D");
                }

                WriteReport(
                    kind: "crash",
                    code: "UNEXPECTED",
                    cueKind: "other",
                    exception: null,
                    occurredAt: FormatRfc3339(occurred.UtcDateTime),
                    sessionId: sessionId,
                    uptimeSeconds: uptime);
            }

            TryDelete(HeartbeatPath);
        }
        catch (Exception error)
        {
            Debug.WriteLine("Could not check the previous heartbeat: " + error.Message);
        }
    }

    private void WriteHeartbeat()
    {
        if (Volatile.Read(ref _shutdown) != 0)
        {
            return;
        }

        try
        {
            lock (_heartbeatGate)
            {
                // Re-check under the gate: Shutdown may have run between the fast check above
                // and this lock. Without it, a late timer tick could recreate the file after
                // a clean exit and look like a crash on the next launch.
                if (Volatile.Read(ref _shutdown) != 0)
                {
                    return;
                }

                var now = DateTime.UtcNow;
                var record = new HeartbeatRecord
                {
                    SessionId = _sessionId,
                    ProcessId = Environment.ProcessId,
                    StartedAt = (_sessionStartedUtc ?? now).ToString("O", CultureInfo.InvariantCulture),
                    LastBeat = now.ToString("O", CultureInfo.InvariantCulture),
                    Clean = false,
                };

                WriteTextAtomic(HeartbeatPath, JsonSerializer.Serialize(record, StateJson));
            }
        }
        catch (Exception error)
        {
            Debug.WriteLine("Could not write the crash heartbeat: " + error.Message);
        }
    }

    private void CleanupReports()
    {
        try
        {
            if (!Directory.Exists(CrashDirectory))
            {
                return;
            }

            var cutoff = DateTime.UtcNow.AddDays(-RetainDays);
            foreach (var path in Directory.GetFiles(CrashDirectory, "report-*.json"))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(path) < cutoff)
                    {
                        TryDelete(path);
                    }
                }
                catch (Exception)
                {
                    // Keep the file if its timestamp cannot be read.
                }
            }

            var remaining = Directory.GetFiles(CrashDirectory, "report-*.json")
                .Select(path => new
                {
                    Path = path,
                    Name = Path.GetFileName(path),
                    Written = SafeLastWriteTime(path),
                })
                .OrderByDescending(entry => entry.Written)
                .ThenByDescending(entry => entry.Name, StringComparer.Ordinal)
                .ToList();

            for (var index = MaxLocalReports; index < remaining.Count; index++)
            {
                TryDelete(remaining[index].Path);
            }

            TrimSentLocked();
        }
        catch (Exception error)
        {
            Debug.WriteLine("Could not prune local report files: " + error.Message);
        }
    }

    private static DateTime SafeLastWriteTime(string path)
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

    private void TrimSentLocked()
    {
        lock (_gate)
        {
            if (_sentIds.Count <= MaxSentIds)
            {
                return;
            }

            var keep = _sentIds.Take(MaxSentIds).ToArray();
            _sentIds.Clear();
            foreach (var id in keep)
            {
                _sentIds.Add(id);
            }

            SaveSentLocked();
        }
    }

    private void ScheduleFlush()
    {
        if (!ConsentEnabled || Volatile.Read(ref _shutdown) != 0)
        {
            return;
        }

        if (Interlocked.Exchange(ref _flushScheduled, 1) != 0)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await FlushAsync().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                Debug.WriteLine("Could not flush anonymous reports: " + error.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _flushScheduled, 0);
            }
        });
    }

    private async Task FlushAsync()
    {
        if (!ConsentEnabled)
        {
            return;
        }

        try
        {
            if (!await _flushGate.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false))
            {
                return;
            }
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        try
        {
            if (!ConsentEnabled)
            {
                return;
            }

            if (!await EnsureEnrolledAsync().ConfigureAwait(false))
            {
                return;
            }

            foreach (var report in LoadPendingReports())
            {
                if (!ConsentEnabled)
                {
                    return;
                }

                if (IsSent(report.ReportId))
                {
                    continue;
                }

                if (!await SendReportAsync(report).ConfigureAwait(false))
                {
                    break;
                }

                MarkSent(report.ReportId);
            }
        }
        catch (Exception error)
        {
            Debug.WriteLine("Could not upload anonymous reports: " + error.Message);
        }
        finally
        {
            _flushGate.Release();
        }
    }

    private async Task<bool> EnsureEnrolledAsync()
    {
        if (!ConsentEnabled)
        {
            return false;
        }

        ReportingState state = SnapshotState();
        if (!string.IsNullOrWhiteSpace(state.InstallId)
            && !string.IsNullOrWhiteSpace(state.KeyId)
            && !string.IsNullOrWhiteSpace(state.KeyStore))
        {
            if (TryOpenSigner(out var existing))
            {
                existing?.Dispose();
                return true;
            }
        }

        if (!EnsureDeviceKey())
        {
            return false;
        }

        if (!ConsentEnabled)
        {
            return false;
        }

        state = SnapshotState();
        if (string.IsNullOrWhiteSpace(state.PublicKey))
        {
            return false;
        }

        var generation = Volatile.Read(ref _generation);

        var challengeBody = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object?>
        {
            ["app_id"] = AppId,
            ["os_name"] = "windows",
            ["os_version"] = OperatingSystemVersionValue,
            ["arch"] = ArchitectureValue,
        }, ReportJson);

        HttpResult challenge;
        try
        {
            challenge = await PostWithRetryAsync(
                "/v1/enroll/challenge",
                challengeBody,
                headers: null,
                attempts: MaxEnrollAttempts).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            Debug.WriteLine("Enrollment challenge failed: " + error.Message);
            return false;
        }

        if (!challenge.Success)
        {
            return false;
        }

        string challengeId;
        int? difficultyValue;
        try
        {
            using var document = JsonDocument.Parse(challenge.Body);
            var root = UnwrapData(document.RootElement);
            challengeId = ReadString(root, "challenge_id", "challengeId", "id") ?? "";
            difficultyValue = ReadInt32(root, "difficulty");
        }
        catch (Exception)
        {
            return false;
        }

        if (challengeId.Length == 0 || difficultyValue is null)
        {
            return false;
        }

        var difficulty = difficultyValue.Value;
        if (difficulty < 0 || difficulty > 256)
        {
            return false;
        }

        if (IsHex(challengeId))
        {
            challengeId = challengeId.ToLowerInvariant();
        }

        // The service issues a proof-of-work challenge instead of a ready-made candidate:
        // SHA-256("<challenge_id>:<candidate>") must have `difficulty` leading zero bits.
        var candidate = SolveProofOfWork(challengeId, difficulty);
        if (candidate is null
            || !ConsentEnabled
            || generation != Volatile.Read(ref _generation))
        {
            return false;
        }

        var publicKey = state.PublicKey!;
        var proof = "FQ1\n" +
                    "POST\n" +
                    CanonicalHost + "\n" +
                    "/v1/enroll\n" +
                    challengeId + "\n" +
                    candidate + "\n" +
                    publicKey + "\n";

        if (!TrySign(proof, out var signature))
        {
            return false;
        }

        // The enrollment body is a closed schema: exactly these five keys. The signed
        // proof travels in the X-FQ-Sig header.
        var enrollBody = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object?>
        {
            ["challenge_id"] = challengeId,
            ["candidate"] = candidate,
            ["app_id"] = AppId,
            ["public_key"] = publicKey,
            ["alg"] = "p256",
        }, ReportJson);

        var headers = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["X-FQ-Sig"] = signature,
        };

        HttpResult enrollment;
        try
        {
            enrollment = await PostWithRetryAsync(
                "/v1/enroll",
                enrollBody,
                headers,
                attempts: MaxEnrollAttempts).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            Debug.WriteLine("Enrollment request failed: " + error.Message);
            return false;
        }

        if (!enrollment.Success || !ConsentEnabled)
        {
            return false;
        }

        string installId;
        string keyId;
        try
        {
            using var document = JsonDocument.Parse(enrollment.Body);
            var root = UnwrapData(document.RootElement);
            installId = ReadString(root, "install_id", "installId") ?? "";
            keyId = ReadString(root, "key_id", "keyId") ?? "";
        }
        catch (Exception)
        {
            return false;
        }

        if (installId.Length == 0 || keyId.Length == 0)
        {
            return false;
        }

        if (generation != Volatile.Read(ref _generation))
        {
            return false;
        }

        lock (_gate)
        {
            _state.InstallId = Cap(installId, 128);
            _state.KeyId = Cap(keyId, 128);
            _state.EnrolledAt = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            SaveStateLocked();
        }

        return true;
    }

    private async Task<bool> SendReportAsync(LocalReportFile report)
    {
        if (!ConsentEnabled)
        {
            return false;
        }

        ReportingState state = SnapshotState();
        var installId = state.InstallId;
        var keyId = state.KeyId;
        if (string.IsNullOrWhiteSpace(installId) || string.IsNullOrWhiteSpace(keyId))
        {
            return false;
        }

        byte[] body;
        try
        {
            body = await File.ReadAllBytesAsync(report.Path).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return false;
        }

        if (body.Length == 0 || body.Length > MaxReportBytes)
        {
            return false;
        }

        var bodyHash = Base64Url(SHA256.HashData(body));

        for (var attempt = 0; attempt < MaxUploadAttempts; attempt++)
        {
            if (!ConsentEnabled)
            {
                return false;
            }

            var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            var nonce = Base64Url(RandomNumberGenerator.GetBytes(16));

            long sequence;
            lock (_gate)
            {
                _state.Sequence = checked(_state.Sequence + 1);
                sequence = _state.Sequence;
                SaveStateLocked();
            }

            var sequenceText = sequence.ToString(CultureInfo.InvariantCulture);
            var idempotencyKey = report.ReportId;
            var canonical = "FQ1\n" +
                            "POST\n" +
                            CanonicalHost + "\n" +
                            "/v1/reports\n" +
                            bodyHash + "\n" +
                            installId + "\n" +
                            keyId + "\n" +
                            timestamp + "\n" +
                            nonce + "\n" +
                            sequenceText + "\n" +
                            idempotencyKey + "\n";

            if (!TrySign(canonical, out var signature))
            {
                return false;
            }

            var headers = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["X-FQ-Install"] = installId,
                ["X-FQ-Key-Id"] = keyId,
                ["X-FQ-Ts"] = timestamp,
                ["X-FQ-Nonce"] = nonce,
                ["X-FQ-Seq"] = sequenceText,
                ["Idempotency-Key"] = idempotencyKey,
                ["X-FQ-Sig"] = signature,
            };

            var result = await PostOnceAsync("/v1/reports", body, headers).ConfigureAwait(false);
            if (result.Success)
            {
                return true;
            }

            if (!IsRetryable(result.StatusCode) || attempt == MaxUploadAttempts - 1)
            {
                return false;
            }

            await Task.Delay(TimeSpan.FromSeconds(Math.Min(16, 1 << attempt))).ConfigureAwait(false);
        }

        return false;
    }

    private async Task<HttpResult> PostWithRetryAsync(
        string path,
        byte[] body,
        IReadOnlyDictionary<string, string>? headers,
        int attempts)
    {
        var result = new HttpResult(false, 0, "");

        for (var attempt = 0; attempt < attempts; attempt++)
        {
            if (!ConsentEnabled)
            {
                return new HttpResult(false, 0, "");
            }

            result = await PostOnceAsync(path, body, headers).ConfigureAwait(false);
            if (result.Success)
            {
                return result;
            }

            if (!IsRetryable(result.StatusCode) || attempt == attempts - 1)
            {
                return result;
            }

            await Task.Delay(TimeSpan.FromSeconds(Math.Min(8, 1 << attempt))).ConfigureAwait(false);
        }

        return result;
    }

    private async Task<HttpResult> PostOnceAsync(
        string path,
        byte[] body,
        IReadOnlyDictionary<string, string>? headers)
    {
        if (!ConsentEnabled)
        {
            return new HttpResult(false, 0, "");
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, BaseUrl + path);
            var content = new ByteArrayContent(body);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            request.Content = content;

            if (headers is not null)
            {
                foreach (var header in headers)
                {
                    request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
            }

            using var response = await _http.Value.SendAsync(request).ConfigureAwait(false);
            var text = "";
            try
            {
                if (response.Content is not null)
                {
                    text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                // The status code is enough for retry decisions.
            }

            return new HttpResult(response.IsSuccessStatusCode, (int)response.StatusCode, Cap(text, 4096));
        }
        catch (Exception error)
        {
            Debug.WriteLine("Report request failed: " + error.Message);
            return new HttpResult(false, 0, "");
        }
    }

    private static bool IsRetryable(int statusCode)
    {
        return statusCode == 0
               || statusCode == 408
               || statusCode == 429
               || statusCode >= 500;
    }

    private bool EnsureDeviceKey()
    {
        if (TryOpenSigner(out var existing))
        {
            existing?.Dispose();
            return true;
        }

        lock (_gate)
        {
            _state.InstallId = null;
            _state.KeyId = null;
            _state.PublicKey = null;
            _state.KeyStore = null;
            _state.KeyName = null;
            _state.EnrolledAt = null;
            _state.Sequence = 0;
            SaveStateLocked();
        }

        var keyName = "FineQ.Reporting." + Guid.NewGuid().ToString("N");
        if (TryCreateCngKey(keyName, out var publicKey))
        {
            TryDelete(FallbackKeyPath);
            lock (_gate)
            {
                _state.KeyStore = "cng";
                _state.KeyName = keyName;
                _state.PublicKey = publicKey;
                _state.InstallId = null;
                _state.KeyId = null;
                SaveStateLocked();
            }

            return true;
        }

        try
        {
            using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var privateKey = signer.ExportPkcs8PrivateKey();
            var protectedKey = ProtectForCurrentUser(privateKey);
            WriteBytesAtomic(FallbackKeyPath, protectedKey);

            var fallbackPublicKey = ExportPublicKey(signer);
            lock (_gate)
            {
                _state.KeyStore = "dpapi";
                _state.KeyName = null;
                _state.PublicKey = fallbackPublicKey;
                _state.InstallId = null;
                _state.KeyId = null;
                SaveStateLocked();
            }

            return fallbackPublicKey.Length > 0;
        }
        catch (Exception error)
        {
            Debug.WriteLine("Could not create a fallback reporting key: " + error.Message);
            return false;
        }
    }

    private static bool TryCreateCngKey(string keyName, out string publicKey)
    {
        publicKey = "";
        try
        {
            var parameters = new CngKeyCreationParameters
            {
                ExportPolicy = CngExportPolicies.None,
                KeyUsage = CngKeyUsages.Signing,
                Provider = CngProvider.MicrosoftSoftwareKeyStorageProvider,
                KeyCreationOptions = CngKeyCreationOptions.None,
            };

            var key = CngKey.Create(CngAlgorithm.ECDsaP256, keyName, parameters);
            using var signer = new ECDsaCng(key);
            publicKey = ExportPublicKey(signer);
            return publicKey.Length > 0;
        }
        catch (Exception error)
        {
            Debug.WriteLine("CNG reporting key is unavailable: " + error.Message);
            return false;
        }
    }

    private bool TryOpenSigner(out ECDsa? signer)
    {
        signer = null;
        ReportingState state;
        lock (_gate)
        {
            state = SnapshotStateLocked();
        }

        try
        {
            if (string.Equals(state.KeyStore, "cng", StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(state.KeyName))
            {
                var key = CngKey.Open(state.KeyName!, CngProvider.MicrosoftSoftwareKeyStorageProvider);
                signer = new ECDsaCng(key);
                return true;
            }

            if (string.Equals(state.KeyStore, "dpapi", StringComparison.Ordinal)
                && File.Exists(FallbackKeyPath))
            {
                var protectedKey = File.ReadAllBytes(FallbackKeyPath);
                var privateKey = UnprotectForCurrentUser(protectedKey);
                var ecdsa = ECDsa.Create();
                ecdsa.ImportPkcs8PrivateKey(privateKey, out _);
                signer = ecdsa;
                return true;
            }
        }
        catch (Exception error)
        {
            Debug.WriteLine("Could not open the reporting key: " + error.Message);
            try
            {
                signer?.Dispose();
            }
            catch (Exception)
            {
                // Ignore a dispose failure on an unusable key.
            }

            signer = null;
        }

        return false;
    }

    private bool TrySign(string canonical, out string signature)
    {
        signature = "";
        try
        {
            if (!TryOpenSigner(out var signer) || signer is null)
            {
                return false;
            }

            using (signer)
            {
                var bytes = Encoding.UTF8.GetBytes(canonical);
                var raw = signer.SignData(
                    bytes,
                    HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
                signature = Base64Url(raw);
                return signature.Length > 0;
            }
        }
        catch (Exception error)
        {
            Debug.WriteLine("Could not sign a reporting request: " + error.Message);
            return false;
        }
    }

    private static string ExportPublicKey(ECDsa signer)
    {
        var parameters = signer.ExportParameters(includePrivateParameters: false);
        var x = parameters.Q.X;
        var y = parameters.Q.Y;
        if (x is null || y is null || x.Length != 32 || y.Length != 32)
        {
            return "";
        }

        var raw = new byte[65];
        raw[0] = 0x04;
        Buffer.BlockCopy(x, 0, raw, 1, 32);
        Buffer.BlockCopy(y, 0, raw, 33, 32);
        return Base64Url(raw);
    }

    private static void DeleteStoredKey(ReportingState state)
    {
        if (string.Equals(state.KeyStore, "cng", StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(state.KeyName))
        {
            try
            {
                if (CngKey.Exists(state.KeyName!, CngProvider.MicrosoftSoftwareKeyStorageProvider))
                {
                    using var key = CngKey.Open(
                        state.KeyName!,
                        CngProvider.MicrosoftSoftwareKeyStorageProvider);
                    key.Delete();
                }
            }
            catch (Exception error)
            {
                Debug.WriteLine("Could not delete the CNG reporting key: " + error.Message);
            }
        }

        TryDelete(FallbackKeyPath);
    }

    private static byte[] ProtectForCurrentUser(byte[] data)
    {
        var input = new DataBlob
        {
            Size = data.Length,
            Data = Marshal.AllocHGlobal(data.Length),
        };

        try
        {
            Marshal.Copy(data, 0, input.Data, data.Length);
            if (!CryptProtectData(ref input, "fineQ reporting key", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0x1, out var output))
            {
                throw new CryptographicException(
                    "DPAPI could not protect the reporting key (error " +
                    Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture) + ").");
            }

            try
            {
                var protectedBytes = new byte[output.Size];
                Marshal.Copy(output.Data, protectedBytes, 0, output.Size);
                return protectedBytes;
            }
            finally
            {
                if (output.Data != IntPtr.Zero)
                {
                    LocalFree(output.Data);
                }
            }
        }
        finally
        {
            if (input.Data != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(input.Data);
            }
        }
    }

    private static byte[] UnprotectForCurrentUser(byte[] data)
    {
        var input = new DataBlob
        {
            Size = data.Length,
            Data = Marshal.AllocHGlobal(data.Length),
        };

        try
        {
            Marshal.Copy(data, 0, input.Data, data.Length);
            if (!CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0x1, out var output))
            {
                throw new CryptographicException(
                    "DPAPI could not unprotect the reporting key (error " +
                    Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture) + ").");
            }

            try
            {
                var privateKey = new byte[output.Size];
                Marshal.Copy(output.Data, privateKey, 0, output.Size);
                return privateKey;
            }
            finally
            {
                if (output.Data != IntPtr.Zero)
                {
                    LocalFree(output.Data);
                }
            }
        }
        finally
        {
            if (input.Data != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(input.Data);
            }
        }
    }

    private void LoadState()
    {
        try
        {
            if (!File.Exists(StatePath))
            {
                return;
            }

            var state = JsonSerializer.Deserialize<ReportingState>(File.ReadAllText(StatePath), StateJson);
            if (state is null)
            {
                return;
            }

            lock (_gate)
            {
                _state = new ReportingState
                {
                    Consent = state.Consent,
                    ConsentVersion = state.ConsentVersion <= 0 ? ConsentVersion : state.ConsentVersion,
                    InstallId = CapOrNull(state.InstallId, 128),
                    KeyId = CapOrNull(state.KeyId, 128),
                    PublicKey = CapOrNull(state.PublicKey, 256),
                    KeyStore = CapOrNull(state.KeyStore, 16),
                    KeyName = CapOrNull(state.KeyName, 128),
                    Sequence = Math.Max(0, state.Sequence),
                    EnrolledAt = CapOrNull(state.EnrolledAt, 64),
                };
            }
        }
        catch (Exception error)
        {
            Debug.WriteLine("Could not read reporting state: " + error.Message);
        }
    }

    private void LoadSent()
    {
        try
        {
            if (!File.Exists(SentPath))
            {
                return;
            }

            var ids = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(SentPath), StateJson);
            if (ids is null)
            {
                return;
            }

            lock (_gate)
            {
                _sentIds.Clear();
                foreach (var id in ids.Take(MaxSentIds))
                {
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        _sentIds.Add(id);
                    }
                }
            }
        }
        catch (Exception error)
        {
            Debug.WriteLine("Could not read upload bookkeeping: " + error.Message);
        }
    }

    private void LoadNotified()
    {
        try
        {
            if (!File.Exists(NotifiedPath))
            {
                return;
            }

            var ids = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(NotifiedPath), StateJson);
            if (ids is null)
            {
                return;
            }

            lock (_gate)
            {
                _notifiedIds.Clear();
                foreach (var id in ids.Take(MaxSentIds))
                {
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        _notifiedIds.Add(id);
                    }
                }
            }
        }
        catch (Exception error)
        {
            Debug.WriteLine("Could not read the shown-crash bookkeeping: " + error.Message);
        }
    }

    private void SaveStateLocked()
    {
        try
        {
            EnsureDirectory();
            WriteTextAtomic(StatePath, JsonSerializer.Serialize(_state, StateJson));
        }
        catch (Exception error)
        {
            Debug.WriteLine("Could not save reporting state: " + error.Message);
        }
    }

    private void SaveSentLocked()
    {
        try
        {
            EnsureDirectory();
            WriteTextAtomic(SentPath, JsonSerializer.Serialize(_sentIds.Take(MaxSentIds).ToArray(), StateJson));
        }
        catch (Exception error)
        {
            Debug.WriteLine("Could not save upload bookkeeping: " + error.Message);
        }
    }

    private void SaveNotifiedLocked()
    {
        try
        {
            EnsureDirectory();
            WriteTextAtomic(NotifiedPath, JsonSerializer.Serialize(_notifiedIds.Take(MaxSentIds).ToArray(), StateJson));
        }
        catch (Exception error)
        {
            Debug.WriteLine("Could not save the shown-crash bookkeeping: " + error.Message);
        }
    }

    private bool IsSent(string reportId)
    {
        lock (_gate)
        {
            return _sentIds.Contains(reportId);
        }
    }

    private void MarkSent(string reportId)
    {
        lock (_gate)
        {
            if (_sentIds.Add(reportId))
            {
                SaveSentLocked();
            }
        }
    }

    private bool IsNotified(string reportId)
    {
        lock (_gate)
        {
            return _notifiedIds.Contains(reportId);
        }
    }

    private void MarkNotified(string reportId)
    {
        lock (_gate)
        {
            if (_notifiedIds.Add(reportId))
            {
                SaveNotifiedLocked();
            }
        }
    }

    private List<LocalReportFile> LoadPendingReports()
    {
        var reports = new List<LocalReportFile>();

        try
        {
            if (!Directory.Exists(CrashDirectory))
            {
                return reports;
            }

            var paths = Directory.GetFiles(CrashDirectory, "report-*.json")
                .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal);

            foreach (var path in paths)
            {
                if (reports.Count >= MaxLocalReports)
                {
                    break;
                }

                try
                {
                    using var stream = File.OpenRead(path);
                    using var document = JsonDocument.Parse(stream);
                    var root = document.RootElement;
                    if (!root.TryGetProperty("report_id", out var idElement)
                        || idElement.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    var reportId = idElement.GetString();
                    if (string.IsNullOrEmpty(reportId) || IsSent(reportId))
                    {
                        continue;
                    }

                    var occurredAt = "";
                    if (root.TryGetProperty("occurred_at", out var occurredElement)
                        && occurredElement.ValueKind == JsonValueKind.String)
                    {
                        occurredAt = occurredElement.GetString() ?? "";
                    }

                    reports.Add(new LocalReportFile(path, reportId, occurredAt));
                }
                catch (Exception)
                {
                    // A partially written or tampered report is skipped.
                }
            }
        }
        catch (Exception error)
        {
            Debug.WriteLine("Could not enumerate local reports: " + error.Message);
        }

        return reports;
    }

    private ReportingState SnapshotState()
    {
        lock (_gate)
        {
            return SnapshotStateLocked();
        }
    }

    private ReportingState SnapshotStateLocked()
    {
        return new ReportingState
        {
            Consent = _state.Consent,
            ConsentVersion = _state.ConsentVersion,
            InstallId = _state.InstallId,
            KeyId = _state.KeyId,
            PublicKey = _state.PublicKey,
            KeyStore = _state.KeyStore,
            KeyName = _state.KeyName,
            Sequence = _state.Sequence,
            EnrolledAt = _state.EnrolledAt,
        };
    }

    private static JsonElement UnwrapData(JsonElement root)
    {
        return root.ValueKind == JsonValueKind.Object
               && root.TryGetProperty("data", out var data)
               && data.ValueKind == JsonValueKind.Object
            ? data
            : root;
    }

    private static string? ReadString(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (!element.TryGetProperty(name, out var value))
            {
                continue;
            }

            if (value.ValueKind == JsonValueKind.String)
            {
                return value.GetString();
            }

            if (value.ValueKind == JsonValueKind.Number)
            {
                return value.GetRawText();
            }
        }

        return null;
    }

    private static int? ReadInt32(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
        {
            return number;
        }

        if (value.ValueKind == JsonValueKind.String
            && int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number))
        {
            return number;
        }

        return null;
    }

    /// <summary>
    /// Solves the enrollment challenge: SHA-256("&lt;challenge_id&gt;:&lt;candidate&gt;")
    /// must have <paramref name="difficulty"/> leading zero bits. Candidates are lowercase
    /// hex counters, matching the server's 1-64 character candidate rule. The loop runs on
    /// the background flush task and stops if the operator turns consent off.
    /// </summary>
    private string? SolveProofOfWork(string challengeId, int difficulty)
    {
        if (difficulty < 0 || difficulty > 256)
        {
            return null;
        }

        var prefix = Encoding.ASCII.GetBytes(challengeId + ":");
        Span<byte> candidateBuffer = stackalloc byte[32];
        Span<byte> hashBuffer = stackalloc byte[prefix.Length + 32];
        prefix.AsSpan().CopyTo(hashBuffer);

        for (var counter = 0L; counter < long.MaxValue; counter++)
        {
            if ((counter & 0xFFFF) == 0 && !ConsentEnabled)
            {
                return null;
            }

            if (!Utf8Formatter.TryFormat(
                    counter,
                    candidateBuffer,
                    out var written,
                    new StandardFormat('x')))
            {
                return null;
            }

            candidateBuffer.Slice(0, written).CopyTo(hashBuffer.Slice(prefix.Length));
            var digest = SHA256.HashData(hashBuffer.Slice(0, prefix.Length + written));
            if (LeadingZeroBits(digest) >= difficulty)
            {
                return Encoding.ASCII.GetString(candidateBuffer.Slice(0, written).ToArray());
            }
        }

        return null;
    }

    private static int LeadingZeroBits(ReadOnlySpan<byte> digest)
    {
        var bits = 0;
        foreach (var value in digest)
        {
            if (value == 0)
            {
                bits += 8;
                continue;
            }

            var mask = 0x80;
            while ((value & mask) == 0)
            {
                bits++;
                mask >>= 1;
            }

            break;
        }

        return bits;
    }

    private static bool IsHex(string value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        foreach (var character in value)
        {
            if (!Uri.IsHexDigit(character))
            {
                return false;
            }
        }

        return true;
    }

    private static string NormalizeKind(string? kind)
    {
        return kind switch
        {
            "crash" => "crash",
            "hang" => "hang",
            "error" => "error",
            _ => "error",
        };
    }

    private static string NormalizeCueKind(string? cueKind)
    {
        if (string.IsNullOrWhiteSpace(cueKind))
        {
            return "other";
        }

        var normalized = cueKind.Trim().ToLowerInvariant();
        return AllowedCueKinds.Contains(normalized) ? normalized : "other";
    }

    private static string NormalizeCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return "UNEXPECTED";
        }

        var builder = new StringBuilder(48);
        foreach (var character in code.Trim().ToUpperInvariant())
        {
            if ((character >= 'A' && character <= 'Z')
                || (character >= '0' && character <= '9')
                || character == '_')
            {
                builder.Append(character);
            }

            if (builder.Length >= 48)
            {
                break;
            }
        }

        if (builder.Length == 0 || builder[0] < 'A' || builder[0] > 'Z')
        {
            return "UNEXPECTED";
        }

        return builder.ToString();
    }

    private static string AppVersionValue
    {
        get
        {
            try
            {
                var assembly = typeof(CrashReporter).Assembly;
                var informational = assembly
                    .GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), inherit: false)
                    .OfType<AssemblyInformationalVersionAttribute>()
                    .FirstOrDefault()
                    ?.InformationalVersion;

                if (!string.IsNullOrWhiteSpace(informational))
                {
                    var plus = informational.IndexOf('+');
                    if (plus >= 0)
                    {
                        informational = informational.Substring(0, plus);
                    }

                    var cleaned = NormalizeProtocolVersion(informational, 64);
                    if (cleaned.Length > 0)
                    {
                        return cleaned;
                    }
                }

                var version = assembly.GetName().Version;
                if (version is not null)
                {
                    var built = NormalizeProtocolVersion(
                        version.Major + "." + version.Minor + "." + Math.Max(0, version.Build),
                        64);
                    if (built.Length > 0)
                    {
                        return built;
                    }
                }
            }
            catch (Exception)
            {
                // Fall through to the build default.
            }

            return "0.1.0";
        }
    }

    private static string AppBuildValue
    {
        get
        {
            try
            {
                var version = typeof(CrashReporter).Assembly.GetName().Version;
                if (version is not null)
                {
                    var build = version.Build > 0 ? version.Build : version.Revision;
                    if (build > 0)
                    {
                        return build.ToString(CultureInfo.InvariantCulture);
                    }
                }
            }
            catch (Exception)
            {
                // Fall through to the build default.
            }

            return "1";
        }
    }

    private static string OperatingSystemVersionValue
    {
        get
        {
            var version = NormalizeProtocolOsVersion(Environment.OSVersion.Version.ToString());
            return version.Length == 0 ? "10.0" : version;
        }
    }

    private static string ArchitectureValue => RuntimeInformation.ProcessArchitecture switch
    {
        Architecture.Arm64 => "arm64",
        Architecture.X64 => "x86_64",
        Architecture.X86 => "x86_64",
        _ => "x86_64",
    };

    private static string LocaleValue
    {
        get
        {
            var locale = CultureInfo.CurrentUICulture.Name;
            if (string.IsNullOrWhiteSpace(locale))
            {
                locale = CultureInfo.CurrentCulture.Name;
            }

            return NormalizeProtocolLocale(locale);
        }
    }

    private static string NormalizeProtocolVersion(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }

        var builder = new StringBuilder(Math.Min(value.Length, maxLength));
        foreach (var character in value.Trim())
        {
            if (IsAsciiLetterOrDigit(character)
                || character == '.'
                || character == '+'
                || character == '-')
            {
                builder.Append(character);
            }

            if (builder.Length >= maxLength)
            {
                break;
            }
        }

        var normalized = builder.ToString();
        return normalized.Length > 0 && IsAsciiLetterOrDigit(normalized[0])
            ? normalized
            : "";
    }

    private static string NormalizeProtocolOsVersion(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }

        var builder = new StringBuilder(Math.Min(value.Length, 64));
        foreach (var character in value.Trim())
        {
            if (IsAsciiLetterOrDigit(character)
                || character == '.'
                || character == ' '
                || character == '('
                || character == ')'
                || character == '_'
                || character == '+'
                || character == '-')
            {
                builder.Append(character);
            }

            if (builder.Length >= 64)
            {
                break;
            }
        }

        var normalized = builder.ToString();
        return normalized.Length > 0 && IsAsciiLetterOrDigit(normalized[0])
            ? normalized
            : "";
    }

    private static string NormalizeProtocolLocale(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "en-US";
        }

        var candidate = Cap(value.Trim(), 35);
        var parts = candidate.Split('-');
        if (parts.Length < 1 || parts.Length > 4)
        {
            return "en-US";
        }

        if (parts[0].Length < 2 || parts[0].Length > 3)
        {
            return "en-US";
        }

        foreach (var character in parts[0])
        {
            if (!IsAsciiLetter(character))
            {
                return "en-US";
            }
        }

        for (var index = 1; index < parts.Length; index++)
        {
            if (parts[index].Length < 2 || parts[index].Length > 8)
            {
                return "en-US";
            }

            foreach (var character in parts[index])
            {
                if (!IsAsciiLetterOrDigit(character))
                {
                    return "en-US";
                }
            }
        }

        return candidate;
    }

    private static bool IsAsciiLetter(char character) =>
        (character >= 'A' && character <= 'Z') || (character >= 'a' && character <= 'z');

    private static bool IsAsciiLetterOrDigit(char character) =>
        IsAsciiLetter(character) || (character >= '0' && character <= '9');

    private static string FormatRfc3339(DateTime value) =>
        value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string Cap(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed.Substring(0, maxLength);
    }

    private static string? CapOrNull(string? value, int maxLength)
    {
        var capped = Cap(value, maxLength);
        return capped.Length == 0 ? null : capped;
    }

    private static string CleanToken(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (!char.IsControl(character))
            {
                builder.Append(character);
            }
        }

        return builder.ToString().Trim();
    }

    private static void EnsureDirectory()
    {
        Directory.CreateDirectory(RootDirectory);
        Directory.CreateDirectory(CrashDirectory);
    }

    private static void WriteTextAtomic(string path, string text) =>
        WriteBytesAtomic(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text));

    private static void WriteBytesAtomic(string path, byte[] bytes)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporary = path + ".tmp";
        File.WriteAllBytes(temporary, bytes);
        File.Move(temporary, path, overwrite: true);
    }

    private static bool TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
                return true;
            }
        }
        catch (Exception)
        {
            // Cleanup is best-effort.
        }

        return false;
    }

    private sealed class ReportingState
    {
        public ReportingState()
        {
        }

        public bool Consent { get; set; }

        public int ConsentVersion { get; set; } = CrashReporter.ConsentVersion;

        public string? InstallId { get; set; }

        public string? KeyId { get; set; }

        public string? PublicKey { get; set; }

        public string? KeyStore { get; set; }

        public string? KeyName { get; set; }

        public long Sequence { get; set; }

        public string? EnrolledAt { get; set; }
    }

    private sealed class HeartbeatRecord
    {
        public HeartbeatRecord()
        {
        }

        public string SessionId { get; set; } = "";

        public int ProcessId { get; set; }

        public string StartedAt { get; set; } = "";

        public string LastBeat { get; set; } = "";

        public bool Clean { get; set; }
    }

    private sealed class ReportPayload
    {
        public ReportPayload()
        {
        }

        [JsonPropertyName("schema_version")]
        public int SchemaVersion { get; set; }

        [JsonPropertyName("report_id")]
        public string ReportId { get; set; } = "";

        [JsonPropertyName("occurred_at")]
        public string OccurredAt { get; set; } = "";

        [JsonPropertyName("kind")]
        public string Kind { get; set; } = "error";

        [JsonPropertyName("app_version")]
        public string AppVersion { get; set; } = "";

        [JsonPropertyName("app_build")]
        public string AppBuild { get; set; } = "";

        [JsonPropertyName("os_name")]
        public string OsName { get; set; } = "windows";

        [JsonPropertyName("os_version")]
        public string OsVersion { get; set; } = "";

        [JsonPropertyName("arch")]
        public string Arch { get; set; } = "x86_64";

        [JsonPropertyName("locale")]
        public string Locale { get; set; } = "";

        [JsonPropertyName("cue_kind")]
        public string CueKind { get; set; } = "other";

        [JsonPropertyName("error_code")]
        public string ErrorCode { get; set; } = "UNEXPECTED";

        [JsonPropertyName("stack")]
        public List<StackFramePayload> Stack { get; set; } = new();

        [JsonPropertyName("uptime_s")]
        public int UptimeSeconds { get; set; }

        [JsonPropertyName("session_id")]
        public string SessionId { get; set; } = "";

        [JsonPropertyName("consent_version")]
        public int ConsentVersion { get; set; } = CrashReporter.ConsentVersion;
    }

    private sealed class StackFramePayload
    {
        public StackFramePayload()
        {
        }

        [JsonPropertyName("module")]
        public string Module { get; set; } = "unknown";

        [JsonPropertyName("symbol")]
        public string Symbol { get; set; } = "unknown";

        [JsonPropertyName("file")]
        public string File { get; set; } = "";

        [JsonPropertyName("line")]
        public int Line { get; set; }

        [JsonPropertyName("in_app")]
        public bool InApp { get; set; }
    }

    private sealed record LocalReportFile(string Path, string ReportId, string OccurredAt);

    /// <summary>
    /// Redacted summary of a local crash report written by an earlier run. Used by the crash
    /// report window; it holds no path, show name or exception text.
    /// </summary>
    internal sealed record CrashReportNotice(
        string ErrorCode,
        string OccurredAt,
        string AppVersion,
        string AppBuild,
        string ReportId,
        string Kind);

    private sealed record HttpResult(bool Success, int StatusCode, string Body);

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;

        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob dataIn,
        string? dataDescription,
        IntPtr optionalEntropy,
        IntPtr reserved,
        IntPtr promptStructure,
        int flags,
        out DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob dataIn,
        IntPtr dataDescription,
        IntPtr optionalEntropy,
        IntPtr reserved,
        IntPtr promptStructure,
        int flags,
        out DataBlob dataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
