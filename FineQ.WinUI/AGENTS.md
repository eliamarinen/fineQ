# Working on this app

This is a WinUI 3 app built with the
[Windows App SDK](https://learn.microsoft.com/windows/apps/windows-app-sdk/).

## Use the WinApp CLI

The [WinApp CLI](https://github.com/microsoft/WinAppCli) handles the
Windows-specific parts of app development. Install it with:

```powershell
winget install Microsoft.winappcli --source winget
```

A sample of the commands it provides:

| Command | Use it to |
|---------|-----------|
| `winapp run` | Build and launch the app with full MSIX package identity |
| `winapp find-ui "<query>"` | Find a working WinUI code example before writing a control from scratch |
| `winapp ui inspect -a <app>` | Inspect the running app's UI element tree |
| `winapp ui invoke\|set-value\|send-keys` | Drive the UI to verify a change works |
| `winapp ui screenshot -a <app>` | Capture the window as a PNG |
| `winapp manifest` | Create and modify `Package.appxmanifest` |
| `winapp package` / `winapp sign` | Build and code-sign an MSIX for distribution |
| `winapp cert` | Create a development signing certificate |

Prefer these over hand-rolled scripts for packaging, signing, and UI verification.

## Development workflow

1. From the project directory, run `dotnet build` and fix any build errors.
2. Launch with `dotnet run`. Keep the app running and use another terminal
   for UI verification.
3. Run `winapp ui inspect -a <app> --interactive`, replacing `<app>` with
   the app's process name or PID. Use the reported selectors with
   `winapp ui invoke` or `winapp ui set-value` to exercise the changed UI,
   then inspect again to confirm the expected result. For visual changes,
   capture a screenshot with `winapp ui screenshot -a <app> -o screenshot.png`.

## Discovering commands

The list above is only a sample. Every command documents itself — check the
help before guessing at syntax:

```powershell
winapp --help
winapp <command> --help
winapp --cli-schema      # full command tree as JSON, for tooling
```

## Release CI and shared code

- Releases build on GitHub Actions `windows-latest` via `.github/workflows/windows-release.yml` (`net10.0-windows10.0.26100.0`, unpackaged WinUI 3, Velopack channel `win`).
- Shared services (`AppLog.cs`, `CrashReporter.cs`, `RecentShows.cs`, `FineQCoreService.cs`) and `Platform/*.cs` are linked from `..\apps\windows\` in `FineQ.WinUI.csproj`.
- Crash alerts use the external Win32 `TaskDialogIndirect` dialog (`Services/NativeCrashDialog.cs`, equivalent of macOS `NSAlert`), falling back to `Views/CrashReportWindow.xaml` if unavailable, and reactivate `App.Window` on dismissal.
- Keep `Views/CueToolsBar.xaml` (`ShowModeButton` Edit/View sliding toggle), `Views/CueListView.xaml` (`EmptyStatePanel`), and `Views/CueEditorView.xaml` (QLab two-column tabs) in parity with `apps/macos/`.

## Code style and comments

- **Comments explain *why*, never *what***: comment only non-obvious invariants, Win32/WinUI workarounds, ownership/lifetime rules, or encoding boundaries. Delete comments that narrate code, duplicate XAML section headers, or go stale after edits.
- **Doc comments**: keep concise XML `///` summaries on shared/public contracts; omit redundant prose on self-explanatory private helpers.
- **Control flow**: prefer early returns and small helpers over deep nesting or `goto`. Extract local helpers to collapse repeated lookups (such as `Application.Current.Resources.TryGetValue(...)`).
- **Constants and native interop**: use `const` for compile-time literals. Keep one-line comments on non-obvious P/Invoke invariants (`Pack = 1`, `GC.KeepAlive` on native callbacks, `SetClipboardData` memory ownership). Because Release sets `PublishTrimmed=True`, verify any `[DllImport]` / `[LibraryImport]` change with a Windows Release build.
- **No speculative cleanup**: avoid single-use abstractions, unused imports, dead code, and edits outside the task scope. Keep alert/launch paths bounded (tail-only log reads).

## WinUI skills

The [WinUI plugin](https://github.com/microsoft/WinAppCli/tree/main/plugins/winui)
provides skills for design, development, UI testing, and packaging.
Install it for GitHub Copilot CLI with:

```powershell
copilot plugin marketplace add microsoft/WinAppCli
copilot plugin install winui@winappcli
```

For Claude Code or Codex, follow the
[installation instructions](https://github.com/microsoft/WinAppCli#-using-with-ai-coding-agents).
