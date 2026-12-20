# Windows parity map

This document maps the macOS fineQ frontend (`apps/macos/`) to the Windows frontend and
records what is implemented, planned or blocked.

The Windows frontend being ported is **WinUI 3** ([`FineQ.WinUI/`](https://github.com/eliamarinen/fineQ/tree/main/FineQ.WinUI),
.NET 10, unpackaged, Windows App SDK shipped app-local). The WPF app under `apps/windows/`
is the **frozen reference** during the migration: it still owns the generated bindings, the
UI-agnostic platform layer and the shared services that the WinUI project compiles
directly, and it is where each surface was first implemented.

It is a **status report, not a promise**. The WPF reference was written on macOS, where
there is no .NET SDK, no Windows runtime, no Windows audio device and no QLab. The WinUI
project takes the same contract into a supported Windows toolchain, but its shell is still
being assembled and the cue surfaces are only partly ported. Nothing in this document is a
substitute for compiling and running the app on Windows.

- Last reviewed: 2026-12-13, against the Windows reference tree at that revision.
  The tree is being written in parallel, so `bash apps/windows/tests/verify-port.sh`
  is the authoritative check for what exists in the reference today.
- WinUI project: [`FineQ.WinUI/FineQ.WinUI.csproj`](https://github.com/eliamarinen/fineQ/blob/main/FineQ.WinUI/FineQ.WinUI.csproj),
  with build and packaging notes in [`FineQ.WinUI/README.md`](https://github.com/eliamarinen/fineQ/blob/main/FineQ.WinUI/README.md).
- Source of truth for the Windows public surface: [`apps/windows/CONTRACT.md`](https://github.com/eliamarinen/fineQ/blob/main/apps/windows/CONTRACT.md).
- Static checks: [`apps/windows/tests/verify-port.sh`](https://github.com/eliamarinen/fineQ/blob/main/apps/windows/tests/verify-port.sh).
- Runtime smoke test (compile on Windows):
  [`FineQ.WinUI/tests/SmokeTests.cs`](https://github.com/eliamarinen/fineQ/blob/main/FineQ.WinUI/tests/SmokeTests.cs)
  (direct compile-time checks against the WinUI app; see
  [`FineQ.WinUI/tests/README.md`](https://github.com/eliamarinen/fineQ/blob/main/FineQ.WinUI/tests/README.md)).
  The frozen WPF reference probe remains at
  [`apps/windows/tests/SmokeTests.cs`](https://github.com/eliamarinen/fineQ/blob/main/apps/windows/tests/SmokeTests.cs).

## Status vocabulary

| Status | Meaning |
| --- | --- |
| **Core** | Implemented in the shared Rust engine/model and reachable through the generated bindings. The Windows UI may not exist yet. |
| **Planned** | Required by the contract, but no Windows implementation was present when this map was reviewed. |
| **Partial** | A Windows implementation exists but does not yet cover every macOS behavior listed. |
| **Blocked** | Cannot be implemented or verified in this environment (macOS-only tooling, Windows hardware, QLab). |
| **N/A** | macOS-specific concept with no Windows equivalent. |

Windows paths below are the locations named by `CONTRACT.md` and
`apps/windows/README.md` in the reference tree. The WinUI port keeps the same public
surface but lives under `FineQ.WinUI/`. If a path does not exist yet, the status is
**Planned**.

## Frontend migration

| Concern | Now | Status |
| --- | --- | --- |
| Shell | WinUI 3 `FineQ.WinUI/App.xaml.cs`, `MainWindow.xaml`, `MainPage.xaml` | **In progress**: window, title bar, transport, cue toolbox and inline notices exist; remaining cue surfaces still being ported |
| Generated bindings | `apps/windows/bindings/fineq_ffi.cs`, linked by both projects | **Shared** unchanged |
| Platform layer | `apps/windows/Platform/*.cs`, linked into `FineQ.WinUI` | **Shared** unchanged, no WPF dependency |
| Services | `FineQCoreService`, `AppLog`, `CrashReporter`, `RecentShows` from `apps/windows/Services/`, linked into `FineQ.WinUI` | **Shared** unchanged |
| Views, view models, keyboard dispatch | WPF `apps/windows/Views`, `ViewModels`, `MainWindow` key handling | **Frozen reference**; the WinUI port re-authors the XAML and uses `KeyboardAccelerator` and WinRT pickers/drag-drop. View models and key chord types are already moving into `FineQ.WinUI/` |
| Installer and updater | Velopack, unpackaged, app-local Windows App SDK | **Target** for the WinUI app; see [Windows release](windows-release.md) |

## Architecture at a glance

| Layer | macOS | Windows | Status |
| --- | --- | --- | --- |
| Cue model, transport, groups, undo, persistence | `crates/fineq-*` via `Core` | same Rust crates via `uniffi.fineq_ffi` | **Core** |
| Generated bindings | `target/macos/bindings/fineq_ffi.swift` | `apps/windows/bindings/fineq_ffi.cs` | **Core** (generated; not compiled here) |
| Application shell | SwiftUI `FineQApp.swift` | WinUI 3 `FineQ.WinUI/App.xaml.cs`, `MainWindow.xaml`, `MainPage.xaml`, `Views/` (WPF reference: `apps/windows/Views/MainWindow.xaml`) | **In progress** (WinUI views and view models are being ported; the WPF reference has source for every contract view) |
| Workspace state and commands | `ShowWorkspace`, `RunningModel` | `FineQ.WinUI/ViewModels/WorkspaceViewModel.cs`, `FineQ.WinUI/ViewModels/CueRowViewModel.cs` | **Partial** (ported into WinUI; not yet compiled or verified on Windows) |
| Output | `ShowOutput` (AVFoundation/CoreMIDI/Network) | `Platform/WindowsOutputSink.cs`, `AudioOutput.cs`, `MidiOutput.cs`, `OscOutput.cs` (shared into `FineQ.WinUI`) | **Partial** (NAudio/WinMM source present; no hardware run) |
| Input | `ShowInput` (UDP OSC + CoreMIDI) | `Services/OscInput.cs`, `Services/MidiInput.cs` | **Planned** (no listener source yet; `Core.HandleOscPacket` is unused) |
| Remappable shortcuts | `KeyboardBindings.swift` | `Services/KeyboardBindings.cs` | **Partial** (store and reference UI; `MainWindow` key dispatch wired, several commands still unimplemented) |
| Settings | `ShowSettings.swift` | `Views/SettingsView.xaml`, `Views/KeyboardSettingsView.xaml` | **Partial** (source present; MIDI hooks fall back to reflection) |
| Show files (.fineq) | UTType package | folder/package path handled by core | **Core** model; Windows pickers/recent list **Partial**; shell association **Planned** |

The most important parity fact: **all show semantics already live in the Rust core**.
The Windows port is a re-implementation of the frontend, not of cue timing, cue
persistence, undo, group modes or transport rules. A missing Windows feature here is
usually a missing view / command / device adapter, not missing business logic.

## Cue types

| Cue type | macOS model and editor | Windows target | Status |
| --- | --- | --- | --- |
| Audio | `CueEditor.swift` Basics, Triggers, I/O, Time & Loops, Levels | `CueEditorView` tabs hosted by `InspectorView`; `Platform/AudioOutput` | **Core** model; editor **Partial**; playback **Partial** (NAudio/WinMM, unverified) |
| Fade | Basics, Triggers, Curve, Levels | same | **Core** model; editor **Partial**; fade application **Partial** |
| Group | Mode, Timeline / Playlist / Children | `CueEditorView` group pages, `GroupModeGrid` equivalent | **Core** model; editor **Partial** |
| Wait | Basics (duration, pre-wait, continue) | `CueEditorView` | **Core** model; editor **Partial** |
| Control | Basics plus action-specific settings | `CueEditorView`, transport-cue commands | **Core** model; editor **Partial** |
| Network (OSC) | Destination, address, typed arguments | `CueEditorView` OSC page; `Platform/OscOutput` | **Core** codec/model; sender **Partial**; listener **Planned** |
| MIDI | Note/CC/Program/Show Control fields | `CueEditorView` MIDI page; `Platform/MidiOutput` | **Core** codec/model; sender **Partial**; input **Planned** |
| Memo | Basics only | `CueEditorView` | **Core** model; editor **Partial** |

### Group modes (all five)

`GroupModeDto` is already in the bindings: Timeline, Start First & Enter,
Start First & Go To Next, Playlist, Random. The macOS `GroupModeGrid.swift`
describes each mode; the Windows equivalent belongs in a shared control, not in
five separate views. Playlist extras (shuffle, loop, crossfade time/curves, active
shuffle order, fading-out children) are model fields surfaced by `CueDto`,
`Snapshot.ShuffleOrders` and `RunningDto.PlaylistOrder/FadingOut`.

Status: **Core** model, editor **Partial** (source present, uncompiled).

## Transport and cue actions

`Core` exposes every action listed below. The table records the macOS entry point,
the Windows contract command (where one exists) and the real Windows status.

| Action | macOS | Windows contract command | Status / note |
| --- | --- | --- | --- |
| GO (standby-safe) | `ShowWorkspace.keyGo` → `KeyGoIfOnStandby`; button uses `GoIfOnStandby` | `GoCommand` | **Partial**; uses the standby-safe core calls, not blind `Go` |
| Re-arm after GO release | `core.rearmGo()` | none (keyboard service) | **Partial**; `WorkspaceViewModel.RearmGo` and the core setting exist, but no window key handler calls it yet |
| Panic (fade out) | `panic()` → `Core.Panic` | `PanicCommand` | **Partial**; double-Panic hard stop is in the view model |
| Panic selected cue | keyboard `S`, `PanicCue` | none | **Partial** (`PanicCue` method; no keyboard dispatch) |
| Stop All (hard) | `stopAll()` → `Core.StopAll` | `StopAllCommand` | **Partial** |
| Pause All | `pauseAll()` | `PauseAllCommand` | **Partial** |
| Resume All | `resumeAll()` | `ResumeAllCommand` | **Partial** |
| Reset All | `resetAll()` → hard stop, rewind/load first cues | `ResetAllCommand` | **Partial** |
| Preview selected | `preview()`, skips pre-wait/continuation | `PreviewCommand` | **Partial**; guarded like macOS (armed, not broken, not panicking) |
| Audition selected audio | `audition()` on audition device | `AuditionCommand`, `AuditionDevice` | **Partial**; device routing unverified |
| Start cue | `startCue()` / Cue menu | `StartSelectedCommand` | **Partial** |
| Pause / resume cue | `pause` / `resume`, `TogglePause` | `PauseSelectedCommand` | **Partial** |
| Stop cue | `stopCue()` | `StopSelectedCommand` | **Partial** |
| Set as Standby | `standby()` → `SetPlayhead` | `SetStandbyCommand` | **Partial** |
| Load cue / Load last selected | `load`, `loadLastSelected` | none | **Partial** (`LoadSelectedCue`, `LoadCue`; no contract command) |
| Reset cue | `resetCue()` | none | **Partial** (`ResetCue`, row context menu) |
| Go to cue | `gotoCue()` | none | **Partial** (`GotoCue`; no contract command) |
| Move playhead next/previous | `playheadNext/Prev`, `KeyGo` navigation | none | **Planned** |
| Next/previous sequence | `playheadNextSequence/PrevSequence` | none | **Partial** (`PlayheadNextSequence/PreviousSequence` methods; no command/UI) |
| Undo / Redo | `Core.Undo/Redo` + File menu | none | **Planned**; contract gap |
| Add cue (8 kinds) | cue toolbox + context menu | `AddCueCommand(KindDto)` | **Partial** |
| Add Control cue preset | `TransportCueActions.swift`; `Core.AddControlCue` | `AddTransportCueCommand(ControlActionDto)` | **Partial**; all ten presets exposed |
| Edit selected name | `edit()` focuses the name field | `EditSelectedCommand`, `EditingCue` | **Partial** |
| Delete selected | guarded by Show Mode and running cues | `DeleteSelectedCommand` | **Partial** |
| Move cue up/down | `Core.MoveCue(±1)` | `MoveCueUpCommand`, `MoveCueDownCommand` | **Partial** |
| Duplicate cue | `duplicate()` | none in contract | **Partial** (`DuplicateSelectedCommand`, `DuplicateCue`) |
| Save / Open / New | File menu, recent shows | `SaveCommand`, `OpenCommand`, `NewCommand` | **Partial**; Save As and unsaved-change prompt are incomplete |
| Show Settings / Warnings | sheets | `ShowSettingsCommand`, `ShowWarningsCommand` | **Partial**; events are wired; Settings opens a window and Cue Warnings a dialog; warnings content still being ported |
| Toggle Show Mode | read-only performance mode, persisted | `ToggleShowModeCommand` | **Partial**; persistence planned |
| Double-GO protection | `Snapshot.GoBlocked`, colored GO border | `Snapshot.GoBlocked` | **Core** state; UI **Partial** (`TransportBar`: green armed, orange broken, red blocked/panicking, gray idle) |
| Engine fault / recovery notice | `Snapshot.EngineFaulted`, `RecoveryNotice` | same | **Core** state; UI **Partial** (inline banners in `MainPage.xaml`) |

### Contract gaps found while mapping

These macOS features have no matching member in the contract ViewModel API. They can
still be implemented through `core` directly from views/code-behind, but that breaks
the “views bind only to `WorkspaceViewModel`” rule. Add commands/properties to the
contract before relying on them:

1. Undo / Redo (`Core.Undo`, `Core.Redo`, `Snapshot.CanUndo/CanRedo`).
2. Load cue and Load Last Selected.
3. Reset cue, Go To cue, Playhead Next/Previous, Next/Previous Sequence.
4. Save As (the contract only has `SaveCommand`).
5. Recent show list / forget / clear (Welcome has New/Open/Recent, but no VM members).
6. Flag selected, Cycle Continue, Panic selected, Reveal standby (keyboard commands).
7. Text-size and elapsed/remaining display preferences.
8. Active-cues pause/resume/stop per row (the VM commands act on selection).

## Cue editor parity

The "Windows target" names in this section and the next are the WPF reference views. The
WinUI port keeps the same view-model contract but re-authors the XAML, so treat a
reference view's status as "model and behaviour defined, UI to be ported".

| macOS page (by kind) | Contents | Windows target | Status |
| --- | --- | --- | --- |
| Basics (all) | number, duration, pre/post wait, continue, name, target, notes, color, flags, armed, auto-load, skip-if-disarmed | `CueEditorView` Basics | **Partial** (source present; Inspector host missing) |
| Triggers (all) | hotkey capture, OSC trigger, MIDI trigger/channel/CC, second trigger + on-release | `CueEditorView` Triggers | **Partial** |
| I/O (Audio) | audio patch, device override, refresh devices | `CueEditorView` I/O | **Partial** |
| Time & Loops (Audio) | waveform trim, start/end, loop, play count, rate, preserve pitch, integrated fade | `CueEditorView`; `Controls/WaveformControl` | **Partial**; media-length decoding has no subscriber yet |
| Levels (Audio) | master dB, pan, level matrix, silent/diagonal presets, post-mix meters | `CueEditorView` Levels | **Partial**; meters require `ReportOutputLevels` |
| Curve (Fade) | duration, curve, stop target when done | `CueEditorView` Curve | **Partial** |
| Levels (Fade) | relative, gain, stop target | `CueEditorView` Levels | **Partial** |
| Mode (Group) | five-mode grid + explanation | `CueEditorView` group page | **Partial** |
| Timeline (Group) | timeline strip + children, add child, reorder, child pre-wait | `CueEditorView` group pages | **Partial** |
| Playlist (Group) | shuffle, loop, crossfade, curves, active order, crossfade validation, reset defaults | `CueEditorView` Playlist | **Partial** |
| Settings (Control) | action picker; load-time or assigned number | `CueEditorView` Settings | **Partial** |
| Settings (Network) | host, port, OSC address, typed arguments (int/float/string/bool) | `CueEditorView` | **Partial** |
| Settings (MIDI) | destination, command, channel/bytes, MSC number | `CueEditorView` | **Partial** |
| Wait / Memo | no extra pages | `CueEditorView` | **Partial** |
| Read-only in Show Mode | lock banner, disabled fields | `CueEditorView` | **Partial** |

Second-trigger choices are model values: do nothing, panic, stop, hard stop, hard
stop & restart, devamp, plus play next/previous for Playlist groups.

## Cue list parity

| macOS feature | Windows target | Status |
| --- | --- | --- |
| Columns: status, number, name, target, pre-wait, duration, continue, post-wait | `CueListView` | **Partial** (source present; no remaining-time mode) |
| Standby arrow, running/paused/audition glyph, loaded indicator | `CueRowViewModel` glyphs (`StatusGlyph`, `IsStandby`, `IsRunning`, `IsPaused`) | **Partial** |
| Broken/warning badges, flag, color, group-mode badge, hotkey label | `CueRowViewModel.ColorBrush`, `IsBroken` | **Partial**; warnings text is model-provided |
| Tree/depth indentation for groups | `CueDto.Depth`/`ParentId` | **Partial** (depth-to-margin converter) |
| Selection + playhead locking | `SelectedCue`, `SetStandbyCommand` | **Partial** |
| Context menu (start/pause/stop, edit/duplicate, standby, load/reset, move, delete) | `CueListView` context menu | **Partial**; go-to/missing-target actions incomplete |
| Drag/drop audio onto list or Group row | `ImportFiles`, drag/drop in the WPF reference | **Partial** in the reference; the WinUI port needs WinRT `DataPackageView` handling instead |
| Double-click names the cue | `EditingCue` | **Partial** |
| Text size small/medium/large, elapsed/remaining toggle | settings/preferences | **Planned** (not in contract) |
| Active Cues popover with per-row pause/resume/stop and progress | `Views/ActiveCuesView.xaml` hosted in the running-count flyout | **Partial** (popover and per-row controls implemented; unverified on Windows) |
| Show Mode banner and disabled editing | `MainWindow`/`TransportBar` | **Partial** (buttons disabled; banner may differ) |
| Search/filter | macOS has none | N/A |

## Show management and welcome

| macOS behavior | Windows target | Status |
| --- | --- | --- |
| Welcome window: New, Browse, recent shows, drop target | `Views/WelcomeView.xaml`, `ShowsWelcome` | **Partial** (source present) |
| Recent show list, forget, clear | `%AppData%\fineQ\recent-shows.json` (`Services/RecentShows.cs`) | **Partial** (source present; not in contract) |
| New/Open/Save with unsaved-changes prompt | `WorkspaceViewModel` + `MainWindow` | **Partial**; Save As missing; `ConfirmDiscardChanges` has no subscriber for New/Open |
| `.fineq` package open/save | core `Open`/`Save` | **Core**; Windows pickers **Partial**; file association **Planned** |
| Drop classification: show / audio / unsupported | `Services/FileImportService.Classify` | **Partial** (source present; smoke-tested on Windows) |
| Batch audio import as one undo step | `Core.AddAudioCuesIn`, `ImportFiles` | **Core** edit; UI **Partial** |
| Import into a Group row as children | `AddAudioCuesIn(parentId, …)` | **Core** edit; UI **Partial** |
| Finder/Dock “Open With” de-duplication | command-line/open handling in the WPF reference; WinUI needs app activation | **Blocked** until a Windows shell integration exists |
| Show Mode remembered across launches | settings persistence | **Planned** |
| Recovery notice banner | `Snapshot.RecoveryNotice` | **Core** state; UI **Partial** (inline banner with Dismiss calling `ClearRecoveryNotice`) |
| Engine fault state | `Snapshot.EngineFaulted` | **Core** state; UI **Partial** (inline banner) |
| Hard stop before quit | `App.OnExit` / window close | **Partial** (`MainWindow.OnWindowClosed` calls `HardStop`; `App.OnExit` does not) |

## Settings parity

| Setting | macOS source | Windows target | Status |
| --- | --- | --- | --- |
| Minimum time between GO (double-GO) | `ShowSettingsView` | `SettingsView` | **Partial** |
| Require key-up before re-arming GO | `ShowSettingsView` | `SettingsView` | **Partial** |
| Panic duration | `ShowSettingsView` | `SettingsView` | **Partial** |
| Auto-number new cues | `ShowSettingsView` | `SettingsView` | **Partial** |
| Auto-load new cues | `ShowSettingsView` | `SettingsView` | **Partial** |
| Lock playhead to selection | `ShowSettingsView` | `SettingsView` | **Partial** |
| OSC listen enable + port (default 53001) | `ShowSettingsView`, `ShowInput` | `SettingsView`; listener **Planned** | **Partial** (core setting and sink loopback guard synced; no socket) |
| MIDI input enable (“fineQ Input”) | `ShowSettingsView`, `ShowInput` | `SettingsView`; `WorkspaceSettings.MidiInputEnabled`; listener **Planned** | **Partial** (persisted switch; no listener) |
| Audition output device | `ShowSettingsView` | `SettingsView` | **Partial** |
| Refresh devices | `ShowOutput.reportDevices` | `Platform/DeviceRegistry` | **Partial** (`WindowsOutputSink.ReportDevices`; not called from App yet) |
| Remappable operator shortcuts | `KeyboardBindings.swift` | `Services/KeyboardBindings.cs`, `KeyboardSettingsView` | **Partial** (store/UI only; no dispatch wiring) |
| Standard File/Edit/Window shortcuts reserved | macOS reserved chord list | Windows reserved list (Ctrl+N/O/S/Z/Y/…, Alt+F4/F10, F1) | **Partial** (`ReservedChords` implemented) |

## Keyboard shortcuts

macOS stores a physical key code plus shortcut modifiers and persists JSON in
`UserDefaults`. Windows cannot reuse key codes: `Services/KeyboardBindings.cs` stores
a key plus modifiers as JSON in `%AppData%\fineQ\keyboard-bindings.json`, with the
Windows-key modifier reserved for the shell. That store is UI-agnostic and is linked into
`FineQ.WinUI`; the reference app binds WPF `Key`/`ModifierKeys`, while a WinUI port binds
`Windows.System.VirtualKey`/`VirtualKeyModifiers`, so the persisted names need a mapping
on the WinUI side. The store, reserved-chord list, reference settings UI and the reference
`MainWindow` key monitor exist; several command cases still return `false` (see the
integration gaps), and none of this has been run on Windows.

The macOS default set (all 35 commands) and its Windows mapping:

| macOS command | Default | Windows intent | Status |
| --- | --- | --- | --- |
| GO | Space | Space | **Partial** |
| Panic | Esc | Esc | **Partial** |
| Stop All | ⌘. | Ctrl+. | **Partial** |
| Pause All | `[` | `[` | **Partial**; unmodified keys need focus guards |
| Resume All | `]` | `]` | **Partial** |
| Reset All | ⇧⌘R | Ctrl+Shift+R | **Partial** |
| Preview selected | V | V | **Partial** |
| Audition selected | ⌥V | Alt+V | **Partial** |
| Load last selected | L | L | **Partial** |
| Pause/resume running cue | P | P | **Partial** |
| Flag selected | F | F | **Partial** |
| Cycle Continue | C | C | **Partial** |
| Panic selected | S | S | **Partial** |
| Start cue | ⌘Return | Ctrl+Enter | **Partial** |
| Pause/resume cue | ⌥⌘P | Ctrl+Alt+P | **Partial** |
| Stop cue | ⌥⌘. | Ctrl+Alt+. | **Partial** |
| Edit cue name | ⌥⌘E | Ctrl+Alt+E | **Partial** |
| Duplicate cue | ⌘D | Ctrl+D | **Partial** |
| Move cue up / down | ⌥⌘↑ / ⌥⌘↓ | Ctrl+Alt+Up/Down | **Partial** |
| Set as Standby | ⌘L | Ctrl+L | **Partial** |
| Reveal Standby | ⇧⌘L | Ctrl+Shift+L | **Partial** |
| Select cue by number | ⌘J | Ctrl+J | **Partial** |
| Move playhead to cue | ⇧⌘J | Ctrl+Shift+J | **Partial** |
| Next / previous sequence | `=` / `-` | OemPlus / OemMinus (`+` / `-` display) | **Partial** |
| Show Warnings | ⌘B | Ctrl+B | **Partial** |
| Enter / exit Show Mode | ⇧⌘] / ⇧⌘[ | Ctrl+Shift+] / [ | **Partial** |
| Show Inspector | ⌘I | Ctrl+I | **Partial** |
| Add Start/Stop/Pause/Load/Reset cue | ⌥⌘1…5 | Ctrl+Alt+1…5 | **Partial** |

Requirements the smoke test checks once the service exists: non-empty defaults,
no duplicate chords, duplicate assignment rejected with a conflict message, and
save/reload preserving bindings. The static script checks that the service file and
declarations exist, not that the mapping is usable.

## Output and input platform mapping

| macOS implementation | Windows replacement | Status |
| --- | --- | --- |
| `AVAudioPlayer` playback | NAudio `WaveOutEvent` (WinMM) | **Partial**, unverified |
| `AVAudioEngine` + `AVAudioUnitTimePitch` preserve-pitch playback | resample + SMB pitch shift (approximate) | **Partial**; phasey at extremes, documented in `AudioOutput` |
| AVAudioPlayer loops/repeats/trim/rate | `LoopingRangeSampleProvider` + WDL resampling | **Partial** |
| Fade application (four curves, relative dB, stop target) | `AudioOutput` volume ramps | **Partial** |
| Per-voice peak taps and post-mix meters | `MeterSampleProvider` → `ReportOutputLevels` | **Partial** |
| CoreAudio device enumeration + device UID routing | WinMM waveOut enumeration (`DeviceRegistry`) | **Partial**; ids are index+name, not macOS UIDs |
| Audio patches/channel routing | model exists; Windows mixer routing | **Partial**; level matrix not applied in `AudioOutput` yet |
| Network.framework UDP OSC | `UdpClient` (`OscOutput`) | **Partial** (send only) |
| CoreMIDI output + destinations | NAudio `MidiOut` (WinMM) | **Partial** |
| CoreMIDI virtual input (“fineQ Input”) | Windows MIDI input or virtual port | **Planned**; may require loopMIDI |
| OSC listener on 127.0.0.1 | UDP listener | **Planned**; `Core.HandleOscPacket` has no caller |
| `OutputSink.Enqueue` dispatches to a background queue and never calls `Core` | `SerialWorker` queues per output | **Partial** (source conforms; static script checks for obvious violations) |

## Platform-specific behavior that will differ

1. **Window model.** macOS uses separate Welcome, cue-list and Inspector windows.
   The contract targets one `MainWindow` hosting `WelcomeView`, `TransportBar`,
   `CueToolsBar`, inline engine-fault/recovery notices, `CueListView` and
   `InspectorView`. That is an intentional layout difference.
2. **Menus and shortcuts.** macOS menu key equivalents reflect remapped bindings.
   The Windows UI must rebuild its `MenuBar` items and `KeyboardAccelerator`
   descriptions from the same store. Implicit Alt mnemonics and access keys can collide
   with operator bindings.
3. **Dialogs and drag/drop.** `NSOpenPanel`/`NSSavePanel` and SwiftUI
   `dropDestination` become WinRT `FileOpenPicker`/`FileSavePicker` (called with
   `InitializeWithWindow` and the app HWND) and WinRT drag/drop. The WPF reference used
   `OpenFileDialog`/`SaveFileDialog` and OLE drag/drop.
4. **Show files.** `.fineq` is a package/folder. Windows Explorer association,
   “Open With”, and directory packages behave differently; the core path API is the
   only guaranteed part.
5. **Paths.** macOS stores `~/…` and expands tildes; Windows should store absolute
   paths and treat a show moved between machines as needing relinking.
6. **Audio devices.** UID formats differ. Device names/UIDs saved on macOS will not
   resolve on Windows; warnings should surface offline devices rather than silently
   choosing the system default.
7. **Panic/GO timing.** The core owns double-GO and key-up rules. The Windows UI
   must not implement its own debounce that masks `Snapshot.GoBlocked`.
8. **Accessibility.** macOS labels/hints are not automatically reproduced by WinUI;
   `AutomationProperties` need to be added deliberately.
9. **Undo scope.** Batch audio import and regular edits are one undo step in the
   core. Windows must call the batch APIs (`AddAudioCues`, `AddAudioCuesIn`) rather
   than looping over `AddCue`.

## What cannot be verified here

Recorded honestly, because a green static check is easy to misread:

- The WPF reference was written on macOS, where there was no `dotnet` or Windows runtime:
  its XAML, bindings and smoke test were never compiled there.
- The WinUI app has not been exercised against a show, an audio device or a MIDI port yet.
- No Windows runtime verification of the reference either: no actual window layout,
  binding failures, focus behavior, keyboard layout, IME, drag/drop, dialogs, DPI or
  accessibility.
- No audio device, WinMM/WASAPI session, MIDI port or OSC socket. Playback, preserve
  pitch, metering, device routing and messages are all untested.
- No QLab. “QLab parity” means parity with fineQ's macOS behavior, not with QLab
  itself; QLab was not available to compare against.
- The generated C# bindings are not compiled here. `Core.Live`, struct layouts and
  callback marshalling are only proven by the macOS Swift binding of the same FFI
  surface plus source inspection.
- `apps/windows/tests/verify-port.sh` is textual. It can prove a declaration exists;
  it cannot prove the command is wired, the binding is reachable, or the screen looks
  right.
- The smoke tests are source only. They must be compiled with the app/bindings and run
  on Windows with `fineq_ffi.dll` present. The WinUI suite
  (`FineQ.WinUI/tests/SmokeTests.cs`) is direct compile-time code against the WinUI
  assembly, but the authoring host is macOS with no `dotnet` SDK or Windows runtime, so
  it has not been compiled or run yet.

## Static verification

Run from the repository root. The script targets the WPF reference tree; it is not a
WinUI build or a check of `FineQ.WinUI/`.

```sh
bash apps/windows/tests/verify-port.sh
VERIFY_PORT_VERBOSE=1 bash apps/windows/tests/verify-port.sh   # list passing checks
```

The script checks:

1. `bindings/fineq_ffi.cs` exists and declares the types used by the app,
   including `Core.Live(OutputSink)`.
2. a `-windows` project and `App.xaml`/`App.xaml.cs` exist in the reference tree, and no
   project references the macOS tree or Swift tooling;
3. every contract `WorkspaceViewModel`/`CueRowViewModel` property, command and
   method has a declaration in `ViewModels/*`;
4. `MainWindow`, `TransportBar`, `WelcomeView`, `CueListView`, `InspectorView`,
   `SettingsView` and `KeyboardSettingsView` exist;
5. `WindowsOutputSink` implements `OutputSink`, implements `Enqueue(OutputEvent)`,
   and does not visibly call back into `Core`; `AudioOutput`, `MidiOutput` and
   `OscOutput` exist;
6. required integration wiring: `AttachCore(core)` is called from App/service, the
   sink is disposed before `Core`, `ConfigureOscListener` has a caller,
   `MidiInputEnabled`, `ShowSettingsRequested` and `ShowWarningsRequested` are
   declared, and `MainWindow` subscribes to both requested events;
7. Windows `.cs`/`.xaml` sources contain no AppKit/SwiftUI/AVFoundation/CoreMIDI/
   CoreAudio/UTType/NS*/Darwin/`.swift` usage unless the line carries a
   `macos-interop: <reason>` marker;
8. the smoke-test source exists, is guarded by `FINEQ_WINDOWS_SMOKE_TEST`, and a
   test project is present.

Exit code 0 means **only** that those textual checks passed. It is not a build.

At the latest 2026-12-13 run the script reported `107 passed, 0 failed`. The earlier
failures were real integration gaps while the tree was being written: a missing
`InspectorView`, `MainWindow` subscriptions that had not landed yet, and a
split-property grep bug. The script now includes explicit integration checks for
`AttachCore`, sink-before-Core disposal, `ConfigureOscListener`, `MidiInputEnabled`,
the two requested events and the `MainWindow` subscriptions.

## Smoke tests

### WinUI port (direct compile-time checks)

`FineQ.WinUI/tests/SmokeTests.cs` is the smoke suite for the WinUI app. It is wrapped in
`#if FINEQ_WINUI_SMOKE_TEST` and excluded from `FineQ.WinUI.csproj`'s compile glob, and
`FineQ.WinUI/tests/FineQ.WinUI.SmokeTests.csproj` references `../FineQ.WinUI.csproj`
directly. `FineQ.WinUI.csproj` grants `InternalsVisibleTo` to the test assembly, so the
tests call internal services, view models and generated DTOs directly instead of using
reflection or linking a second copy of the bindings:

```powershell
dotnet run --project FineQ.WinUI/tests/FineQ.WinUI.SmokeTests.csproj
dotnet run --project FineQ.WinUI/tests/FineQ.WinUI.SmokeTests.csproj -- --verbose
```

`sh FineQ.WinUI/tests/verify-smoke-tests.sh` checks the guard, project wiring and output
routing without building. See
[`FineQ.WinUI/tests/README.md`](https://github.com/eliamarinen/fineQ/blob/main/FineQ.WinUI/tests/README.md)
for assertions and limits. It ports the core lifecycle, all cue kinds, all control-cue
presets, show round-trip, WinUI `KeyboardBindings` (`KeyType`/`KeyModifiers`, not WPF
`Key`), `FileImportService`, the cue-list compile-time/ViewModel contract and a WinUI XAML
scan for accidental WPF `SystemColors`/`System.Windows` references. It still needs the
native `fineq_ffi.dll` beside the test binary for the core tests, and no window, XAML
object tree or audio/MIDI device is created.

### Frozen WPF reference probe

`apps/windows/tests/SmokeTests.cs` is wrapped in
`#if FINEQ_WINDOWS_SMOKE_TEST` so the app's default source glob cannot compile a
second entry point. `apps/windows/tests/FineQ.Windows.SmokeTests.csproj` defines the
symbol, links the generated bindings, and references the app project when
`FineQ.csproj` exists. It remains specific to the WPF reference tree; the WinUI suite
above is the one intended to survive WPF retirement once parity is verified on Windows.

On Windows:

```powershell
dotnet run --project apps/windows/tests/FineQ.Windows.SmokeTests.csproj
```

The test uses no QLab, no audio device and no MIDI hardware:

- constructs `Core.Live` with a recording stub `OutputSink`;
- reads `Snapshot()`/`LiveState()`, sets the playhead and drives safe transport calls;
- creates every `ControlActionDto` preset through `AddControlCue` and every
  `KindDto` through `AddCue`;
- saves, replaces and reopens a temporary show;
- probes `FineQ.Windows.Services.KeyboardBindings` for non-empty defaults, duplicate
  rejection and persistence;
- probes the pure file classifier for show/audio/unsupported results.

The two Windows-only helpers are probed by reflection because their exact API is not
fixed by the contract. The expected minimum surface is documented in
[`apps/windows/tests/README.md`](https://github.com/eliamarinen/fineQ/blob/main/apps/windows/tests/README.md). If the probe fails
because a member is named differently, adapt the helper or the probe rather than
weakening the assertion.

## Required integration wiring

`verify-port.sh` checks these mechanically. A failure here is a stage bug even if every
cue and transport check passes, because the model can be correct while the frontend
never delivers events to it.

| Integration | Required source evidence | Status at review |
| --- | --- | --- |
| `AttachCore(core)` | `App.xaml.cs` or `FineQCoreService.cs` contains `AttachCore(`; the sink defines it | **Pass**: called in `App.xaml.cs` and `FineQCoreService` |
| Sink disposed before Core | Sink `Dispose` line precedes Core `Dispose` in `App.OnExit`/service | **Pass**: `App.OnExit` and `FineQCoreService.Dispose` both stop the sink first |
| `ConfigureOscListener` | Definition plus a call from app code, not only the sink | **Pass**: seeded at startup and re-synced by `WorkspaceViewModel` |
| `MidiInputEnabled` | Declaration in Windows source | **Pass**: `WorkspaceViewModel` property backed by `WorkspaceSettings` |
| `ShowSettingsRequested` | `WorkspaceViewModel` declares the event | **Pass**: raised by `ShowSettingsCommand` |
| `ShowWarningsRequested` | `WorkspaceViewModel` declares the event | **Pass**: raised by `ShowWarningsCommand` |
| MainWindow subscriptions | `ShowSettingsRequested +=` and `ShowWarningsRequested +=` in `MainWindow*.cs` | **Pass**: `MainWindow` subscribes and opens Settings/Cue Warnings tool windows |

The required event flow is:

```text
Settings/Warnings button -> WorkspaceViewModel command -> event
MainWindow (+= handler) -> show SettingsView / Cue Warnings window
```

The subscription is what makes the Settings and Warnings buttons work; without it the
commands raise events with no handler. `AttachCore` must run before the first cue can
start; otherwise `AudioFinished`, meter and device reports never reach the core and
running audio cues never clear.

## Integration gaps observed at review

These are wiring faults visible in the source at this revision, not missing business
logic. They are listed here because a static declaration check cannot catch them:

1. **Keyboard:** `MainWindow` dispatches remapped bindings and re-arms GO on key-up.
   Several commands still return `false` because the view-model APIs do not exist:
   Flag Selected, Cycle Continue, Select Cue, Move Playhead, Next/Previous Sequence and
   Show Inspector.
2. **OSC/MIDI input:** no input service exists; `Core.HandleOscPacket` has no caller.
   `MidiInputEnabled` is persisted and exposed, but no platform listener consumes
   `MidiInputEnabledChanged`.
3. `WorkspaceViewModel.MediaDurationRequested` has no subscriber, so audio cues
   without an explicit end time show the model's placeholder duration rather than
   the decoded media length.
4. `WorkspaceViewModel.ConfirmDiscardChanges` has no subscriber. Closing the main
   window prompts, but New/Open invoked from commands do not.
5. `Save As`, Undo/Redo, playhead next/previous, next/previous sequence, Load Last
   Selected, Reset cue and Go To cue are not in the contract command set (some have
   methods or context-menu handlers, but no shared command).

## Remaining work, in dependency order

The list below was written against the WPF reference. Every item still has to land in
WinUI as well, and the WinUI port adds the packaging step (Velopack hook, startup and
install/update prompt) described in [Windows release](windows-release.md).

1. Compile the full shell (all contract views exist and MainWindow now opens Settings
   and Cue Warnings); verify Warnings/Active Cues surfaces interactively.
2. Connect `MediaDurationRequested`, `ConfirmDiscardChanges` and
   `MidiInputEnabledChanged` in the shell. `AttachCore`, sink-before-Core disposal
   and the Settings/Warnings subscriptions are already in place.
3. Finish the keyboard dispatch cases that currently return `false` (Flag, Continue,
   Select Cue, Move Playhead, sequences, Show Inspector) and add text-focus guards
   where missing.
4. Add OSC and MIDI input services and call `Core.HandleOscPacket` /
   `Core.StartCue`/`ReleaseCue` with the same debounce rules as macOS.
5. Fill contract gaps (Undo/Redo, Save As, playhead/sequence, Load Last Selected)
   or expose them as view-model commands instead of view code-behind.
6. Windows verification: compile, run the smoke test, manual audio/MIDI/OSC pass,
   accessibility and keyboard-layout pass.
