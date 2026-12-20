# Smoke tests for the WinUI port

`SmokeTests.cs` is a console test harness for `FineQ.WinUI`, written to compile on Windows
only. Unlike the frozen WPF reference probe in
[`../../apps/windows/tests`](../../apps/windows/tests/README.md), it calls the app's
internal services, view models and generated DTOs directly. A renamed member fails the
build instead of failing a reflection probe at runtime.

The file is wrapped in `#if FINEQ_WINUI_SMOKE_TEST`, and `FineQ.WinUI.csproj` also excludes
`tests/**/*.cs` from the app compile glob. Only `FineQ.WinUI.SmokeTests.csproj` defines
the symbol. The app project grants `InternalsVisibleTo` to the test assembly, so the test
does not link the generated bindings into a second assembly.

## Run

From the repository root on Windows with the .NET 10 SDK:

```powershell
dotnet run --project FineQ.WinUI/tests/FineQ.WinUI.SmokeTests.csproj
dotnet run --project FineQ.WinUI/tests/FineQ.WinUI.SmokeTests.csproj -- --verbose
```

The native library (`fineq_ffi.dll`) must be next to the built test binary, exactly as for
the app. Copy it from the Rust release/debug output if it is not already there. The core
tests need it; the pure keyboard, file-classification and XAML checks do not.

## What the project does

`FineQ.WinUI.SmokeTests.csproj`:

- targets `net10.0-windows10.0.26100.0`, matching `FineQ.WinUI.csproj`;
- references `../FineQ.WinUI.csproj` directly;
- compiles only `SmokeTests.cs` and writes its `obj/` and `bin/` under
  `target/windows-winui-smoke/`, not under `FineQ.WinUI/`.

`verify-smoke-tests.sh` runs static checks on the guard, direct references, project wiring
and output routing without needing a Windows build:

```sh
sh FineQ.WinUI/tests/verify-smoke-tests.sh
```

## Assertions

1. `Core.Live(stub sink)` constructs; `Snapshot()` and `LiveState()` return usable data.
2. Setting the playhead/title and calling transport methods does not throw.
3. `AddControlCue` creates all ten `ControlActionDto` presets with the right action, and
   honors `afterId`.
4. `AddCue` creates all eight `KindDto` kinds.
5. `Save` → `NewShow` → `Open` round-trips a temporary show.
6. WinUI `FineQ.Windows.Services.KeyboardBindings` (not the WPF `Key`/`ModifierKeys`
   types):
   - default set is non-empty and has no duplicate chords;
   - GO defaults to Space and Panic to Esc;
   - `Set` rejects a chord already used by another command and sets `ConflictMessage`;
   - `Set` rejects a Windows-reserved chord;
   - `KeyChord.Display` formats a free chord as `Ctrl+Alt+Shift+F12`;
   - a free chord is accepted, written to disk, and restored by a new instance;
   - modifier-only keys are rejected by `KeyChord.FromKey`.
7. WinUI `FineQ.Windows.Services.FileImportService`:
   - `IsAudioFile`/`IsShowPackage` classify extensions case-insensitively;
   - `Classify` splits show/audio/unsupported inputs without touching a core.
8. Cue list compile-time contract and XAML wiring:
   - `WorkspaceViewModel.SelectedCues`, `SelectedCue`, `SetSelection`, `MoveCues` and
     `CanReorderCues`; `CueRowViewModel.Cue`; `CueDurationBar` properties and
     `CueListView.CueRowDataFormat` are type-checked by compiling a contract method;
   - `CueListView.xaml` enables extended selection, selection/drop/drag/context handlers,
     the duration bar and the empty-state panel, and does not regress to a WPF DataGrid.
9. WinUI `.xaml` files contain no WPF `SystemColors.*` or `System.Windows` namespace
   references (the WinUI replacement for the legacy SystemColors load-time check).

## Shared and legacy paths

- WinUI-owned sources live under `FineQ.WinUI/` (`Services/KeyboardBindings.cs`,
  `Services/FileImportService.cs`, `Services/KeyChord.cs`, `Services/KeyType.cs`,
  `ViewModels/`, `Views/`, `Controls/`).
- Shared sources still live under `apps/windows/` and are linked by `FineQ.WinUI.csproj`:
  `bindings/fineq_ffi.cs` (generated; do not duplicate), `Platform/*.cs`, and
  `Services/{AppLog,CrashReporter,RecentShows,FineQCoreService}.cs`.
- The rest of `apps/windows/` (WPF app, views, controls, resources, and its
  reflection-based smoke tests) is the frozen reference. It stays in the tree until WinUI
  parity is verified on Windows; do not remove it based on these uncompiled tests.

## Limits

This is a smoke test, not a UI test: it never creates a WinUI window, instantiates XAML,
opens an audio device or sends MIDI. XAML checks scan files as text, so they catch missing
handler names and obvious WPF copy-paste but not XAML compile errors, resource lookup
failures, binding errors, focus behavior or layout. Those need a Windows build and
interactive verification. The suite has not been compiled or run on macOS.
