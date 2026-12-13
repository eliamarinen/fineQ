# Windows port shared contract

All Windows agents must follow this contract so files written in parallel integrate cleanly.

## Framework and namespaces

- Framework: WPF on .NET 8, C#.
- Root namespace: `FineQ.Windows`.
- Generated UniFFI C# bindings are at `apps/windows/bindings/fineq_ffi.cs`, namespace `uniffi.fineq_ffi`. The types are `internal` but compile into the same assembly, so app code can use them directly.
- Do not modify the macOS app or the Rust crates unless a task explicitly says so.

## Generated bindings used by the app

Key generated types: `Core`, `CueDto`, `Snapshot`, `LiveState`, `RunningDto`, `OutputEvent`, `OutputSink`, `KindDto`, `ControlActionDto`, `ContinueDto`, `ColorDto`, `CurveDto`, `GroupModeDto`, `Argument`, `MidiCommand`, `PhaseDto`.

`Core.Live(OutputSink sink)` creates the live core. `Core.Snapshot()`, `Core.LiveState()`, `Core.GoIfOnStandby(string)`, `Core.StartCue(string)`, `Core.StopCue(string)`, `Core.TogglePause(string)`, `Core.Panic()`, `Core.HardStop()`, `Core.AddControlCue(...)`, and `Core.Save(...)` are available. Inspect the generated file for exact signatures before coding.

## Shared view model API in `FineQ.Windows.ViewModels.WorkspaceViewModel`

Every view binds to this type through `DataContext`. Use these names.

Properties:
- `Core Core`
- `Snapshot Snapshot`
- `LiveState Live`
- `ObservableCollection<CueRowViewModel> Cues`
- `CueRowViewModel? SelectedCue`
- `CueDto? EditingCue`
- `bool ShowMode`
- `bool ShowsWelcome`
- `string? OutputError`
- `string Title`
- `bool IsDirty`
- `bool IsPanicking`
- `int RunningCount`
- `string? AuditionDevice`

Commands:
- `ICommand GoCommand`
- `ICommand PanicCommand`
- `ICommand StopAllCommand`
- `ICommand PauseAllCommand`
- `ICommand ResumeAllCommand`
- `ICommand ResetAllCommand`
- `ICommand PreviewCommand`
- `ICommand AuditionCommand`
- `ICommand StartSelectedCommand`
- `ICommand PauseSelectedCommand`
- `ICommand StopSelectedCommand`
- `ICommand SetStandbyCommand`
- `ICommand EditSelectedCommand`
- `ICommand DeleteSelectedCommand`
- `ICommand MoveCueUpCommand`
- `ICommand MoveCueDownCommand`
- `ICommand AddCueCommand` (parameter is `KindDto`)
- `ICommand AddTransportCueCommand` (parameter is `ControlActionDto`)
- `ICommand SaveCommand`
- `ICommand OpenCommand`
- `ICommand NewCommand`
- `ICommand ShowSettingsCommand`
- `ICommand ShowWarningsCommand`
- `ICommand ToggleShowModeCommand`

Methods:
- `void Refresh()`
- `void StartPolling()`
- `void StopPolling()`
- `bool OpenShow(string path)`
- `void ImportFiles(IEnumerable<string> paths)`
- `void SetAuditionDevice(string? device)`

`CueRowViewModel` in the same namespace exposes:
- `CueDto Cue`
- `string Number`
- `string Name`
- `string Target`
- `string PreWaitText`
- `string DurationText`
- `string PostWaitText`
- `string ContinueGlyph`
- `System.Windows.Media.Brush ColorBrush`
- `string StatusGlyph`
- `bool IsStandby`
- `bool IsRunning`
- `bool IsPaused`
- `bool IsBroken`

## Views in `FineQ.Windows.Views`

- `MainWindow`: hosts `TransportBar`, `WelcomeView`, `CueListView`, and `InspectorView`; sets `DataContext` to `WorkspaceViewModel`.
- `TransportBar`: toolbar/header, cue creation buttons, GO, transport commands, Show Mode toggle, warnings/settings buttons.
- `WelcomeView`: visible when `ShowsWelcome`; New/Open/Recent and file drop.
- `CueListView`: `DataGrid` or `ListView` bound to `Cues` and `SelectedCue`; context menu and drag/drop.
- `InspectorView`: inline editor bound to `EditingCue` or `SelectedCue`; tabs Basics/Triggers/I/O/Time & Loops/Levels/Group pages where applicable.
- `SettingsView`: application settings, including `KeyboardSettingsView`, OSC/MIDI/audition devices, and Show Settings.

All views use `DataContext` inheritance; avoid view-specific state stores.

## Platform layer in `FineQ.Windows.Platform`

- `WindowsOutputSink : uniffi.fineq_ffi.OutputSink`; implements `Enqueue(OutputEvent)`.
- `AudioOutput`, `MidiOutput`, `OscOutput` implement concrete Windows output using Windows APIs or a minimal, clearly justified NuGet dependency.
- The sink must never call back into `Core` from inside `Enqueue`; dispatch to a UI/background queue.

## Settings and keyboard bindings

- `FineQ.Windows.Services.KeyboardBindings` persists remappable operator bindings to `UserDefaults`-equivalent (`Properties.Settings` or JSON in `%AppData%`).
- Standard Windows/file/edit shortcuts stay reserved.
- WPF `InputBindings` and menu `InputGestureText` must reflect remapped bindings.

## Verification

- macOS has no .NET SDK, so Windows agents should write code/scripts but cannot compile WPF locally. Report that clearly.
- `apps/windows/scripts/generate-bindings.sh` uses `.tools/bin/uniffi-bindgen-cs --library --no-format -o apps/windows/bindings target/release/libfineq_ffi.dylib`.
- Build on Windows will be centralized later; do not claim build success unless actually run.
