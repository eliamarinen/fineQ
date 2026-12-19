#nullable enable

using System;
using System.Diagnostics;
using System.Reflection;
using BugSplatDotNet;

namespace FineQ.Windows.Services;

/// <summary>
/// Optional BugSplat crash-reporting bridge for WinUI 3.
///
/// Stays inactive unless a BugSplat database name is configured (either by
/// setting <see cref="ConfiguredDatabase"/> at build time or the
/// <c>FINEQ_BUGSPLAT_DB</c> environment variable) AND the operator has opted in
/// via <see cref="CrashReporter.ConsentEnabled"/>.
///
/// Note: WinUI 3 turns unhandled XAML/native exceptions into fast-fail exits
/// that bypass managed handlers. Full fail-fast capture additionally requires
/// registering BugSplat's <c>BugSplatWer.dll</c> with Windows Error Reporting
/// in the installer/packaging pipeline.
/// </summary>
internal static class BugSplatCrashService
{
    private const string DatabaseEnvVar = "FINEQ_BUGSPLAT_DB";
    private const string ConfiguredDatabase = "";
    private const string ApplicationName = "fineQ";

    private static BugSplat? _client;

    internal static bool IsActive => _client is not null;

    internal static bool TryInitialize()
    {
        if (_client is not null)
        {
            return true;
        }

        if (!CrashReporter.Current.ConsentEnabled)
        {
            return false;
        }

        var database = ResolveDatabase();
        if (string.IsNullOrWhiteSpace(database))
        {
            return false;
        }

        try
        {
            _client = new BugSplat(database, ApplicationName, ResolveVersion());
            return true;
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Could not initialize BugSplat: {error}");
            _client = null;
            return false;
        }
    }

    internal static void CaptureException(Exception exception)
    {
        if (_client is null || !CrashReporter.Current.ConsentEnabled)
        {
            return;
        }

        try
        {
            _ = _client.Post(exception);
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Could not post exception to BugSplat: {error}");
        }
    }

    private static string ResolveDatabase()
    {
        var env = Environment.GetEnvironmentVariable(DatabaseEnvVar);
        return !string.IsNullOrWhiteSpace(env) ? env.Trim() : ConfiguredDatabase;
    }

    private static string ResolveVersion()
    {
        var version = typeof(BugSplatCrashService).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(version))
        {
            var plus = version.IndexOf('+');
            return plus >= 0 ? version.Substring(0, plus) : version;
        }

        return typeof(BugSplatCrashService).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";
    }
}
