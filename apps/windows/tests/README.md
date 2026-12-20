# Smoke tests for the frozen WPF reference

> This suite targets the WPF reference under `apps/windows/` only. The WinUI port has its
> own direct compile-time suite in
> [`FineQ.WinUI/tests`](../../../FineQ.WinUI/tests/README.md). Keep this probe until WinUI
> parity is verified on Windows; do not treat it as the retirement check for WPF.

`SmokeTests.cs` is a console test harness that compiles on Windows only. It requires
no QLab, no audio device and no MIDI hardware: it constructs the live core with a
stub `OutputSink`, drives the model/transport API, and probes the two frontend helpers
that the static script cannot execute.

The file is wrapped in `#if FINEQ_WINDOWS_SMOKE_TEST` so the app project's default
source glob compiles nothing from it. Only the test project defines the symbol.

## Run

From the repository root on Windows:

```powershell
dotnet run --project apps/windows/tests/FineQ.Windows.SmokeTests.csproj
dotnet run --project apps/windows/tests/FineQ.Windows.SmokeTests.csproj -- --verbose
```

The native library (`fineq_ffi.dll`) must be next to the built test binary, exactly as
for the app. Copy it from the Rust release/debug output if it is not already there.

## What the project does

`FineQ.Windows.SmokeTests.csproj`:

- targets `net8.0-windows` with WPF enabled (for `Key`/`ModifierKeys`),
- links `../bindings/fineq_ffi.cs` into the test assembly, so the bindings' `internal`
  types are directly usable,
- references `../FineQ.csproj` when it exists, so the app assembly is available for
  reflection; without the app project the core tests still run and the two helper
  probes fail with an explicit message,
- writes its `obj/` and `bin/` under `target/windows-smoke/`, not under
  `apps/windows/`, so generated assembly files cannot be picked up by the app
  project's default Compile glob.

The app project must not be built with `FINEQ_WINDOWS_SMOKE_TEST` defined: that would
create a second entry point (`FineQ.Windows.Smoke.Program`).

## Assertions

1. `Core.Live(stub sink)` constructs; `Snapshot()` and `LiveState()` return usable data.
2. Setting the playhead/title and calling transport methods does not throw.
3. `AddControlCue` creates all ten `ControlActionDto` presets with the right action,
   and honors `afterId`.
4. `AddCue` creates all eight `KindDto` kinds.
5. `Save` → `NewShow` → `Open` round-trips a temporary show.
6. `FineQ.Windows.Services.KeyboardBindings`:
   - default set is non-empty and has no duplicate chords;
   - `Set` rejects a chord already used by another command and sets `ConflictMessage`;
   - `Set` rejects a Windows-reserved chord;
   - a free chord is accepted, written to disk, and restored by a new instance.
7. `FineQ.Windows.Services.FileImportService`:
   - `IsAudioFile`/`IsShowPackage` classify extensions case-insensitively;
   - `Classify` splits show/audio/unsupported inputs without touching a core.
8. Cue list selection/move surface and `CueListView.xaml` wiring (text assertions only).
9. Every `SystemColors.*` name in the Windows XAML exists on .NET 8
   `System.Windows.SystemColors`. An `x:Key="{x:Static ...}"` is resolved at load
   time, so a nonexistent member builds cleanly and then aborts
   `App.InitializeComponent()` before any window opens.

## Expected helper surface

These are internal implementation details, but the smoke test needs stable names:

- `FineQ.Windows.Services.KeyboardBindings`
  - `KeyboardBindings(string? storagePath = null)`
  - `IReadOnlyDictionary<KeyboardCommand, KeyChord> Bindings`
  - `bool Set(KeyChord? binding, KeyboardCommand command)`
  - `void ResetToDefaults()`
  - `string? ConflictMessage`
  - `FineQ.Windows.Services.KeyChord(Key key, ModifierKeys modifiers)` with `Display`
  - `FineQ.Windows.Services.KeyboardCommand` enum
- `FineQ.Windows.Services.FileImportService`
  - `static bool IsAudioFile(string path)`
  - `static bool IsShowPackage(string path)`
  - `static ClassifiedFiles Classify(IEnumerable<string> paths)`
  - `ClassifiedFiles.Shows`, `.Audio`, `.Unsupported`

If an implementation renames these members, update the probe deliberately. Do not
weaken the assertions to make a missing feature green.

## Limits

This is a smoke test, not a WPF test: it never creates a window, instantiates a XAML
object tree, opens an audio device or sends MIDI. It scans XAML files as text, so the
SystemColors check catches nonexistent static keys but not every resource-loading
error. UI binding errors, device failures and keyboard focus behavior must be verified
interactively on Windows.
