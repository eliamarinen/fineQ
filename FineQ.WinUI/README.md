# fineQ for Windows (WinUI 3)

The Windows frontend for fineQ, built with **WinUI 3** on **.NET 10**
(`net10.0-windows10.0.26100.0`) using the Windows App SDK. The assembly is named `FineQ`
and the root namespace is `FineQ_WinUI`.

The app ships **unpackaged**: `WindowsPackageType=None` and
`WindowsAppSDKSelfContained=true`, so there is no MSIX identity and no separate Windows App
SDK runtime install. [Velopack](https://velopack.io/) remains the installer and updater,
the same way it was for the WPF app.

This project is mid-migration. The WPF app in [`../apps/windows`](../apps/windows) is the
frozen reference: the generated bindings, the UI-agnostic platform layer and the shared
services are compiled from there, and each cue surface is being re-authored in WinUI from
that reference.

## Layout

| Path | Contents |
| --- | --- |
| `App.xaml`, `App.xaml.cs` | WinUI `Application`, static `Window` / `DispatcherQueue` / `WindowHandle` accessors |
| `MainWindow.xaml`, `MainWindow.xaml.cs` | Window, title bar, icon and root `Frame` |
| `MainPage.xaml`, `MainPage.xaml.cs` | Page hosted by the root `Frame` |
| `Views/` | WinUI views as they are ported (transport, cue toolbox, cue list, editor, inspector, settings, dialogs, launch screen) |
| `ViewModels/` | WinUI view models, ported from the reference |
| `Services/` | WinUI-specific services: dispatcher, dialogs, pickers, clipboard, keyboard chords, keyboard bindings and file import |
| `Controls/` | WinUI controls (`CueDurationBar`, `WaveformControl`) |
| `Resources/` | WinUI resource dictionaries (`Brushes.xaml`, `Styles.xaml`, `Icons.xaml`) |
| `tests/` | Direct compile-time smoke tests for the WinUI app (no WPF, no reflection) |
| `Assets/` | App icon, tile and splash images |
| `app.manifest` | Unpackaged application manifest |
| `Package.appxmanifest` | Kept for MSIX tooling; unused while the app is unpackaged |

## Shared and legacy paths

`FineQ.WinUI.csproj` links only the still-shared sources from the frozen WPF tree:

- `..\apps\windows\bindings\fineq_ffi.cs` (generated UniFFI bindings; do not keep a
  second copy),
- `..\apps\windows\Platform\*.cs` (audio, MIDI, OSC and the output sink),
- `..\apps\windows\Services\{FineQCoreService,AppLog,CrashReporter,RecentShows}.cs`.

The other services, view models, views, controls and resources are WinUI-owned under
`FineQ.WinUI/`; the remaining files under `apps/windows/` (including its WPF views,
`FineQ.csproj` and reflection-based `tests/`) are the frozen reference. Keep the WPF
reference tree until WinUI parity is actually built and verified on Windows.

## Smoke tests

`FineQ.WinUI/tests/SmokeTests.cs` exercises the same core, keyboard-binding and
file-classification behaviour as the legacy WPF probe, plus the cue-list
view-model/control contract. It references `FineQ.WinUI.csproj` and uses
`InternalsVisibleTo` instead of reflection. See
[`tests/README.md`](tests/README.md) for assertions and limits.

```powershell
dotnet run --project FineQ.WinUI/tests/FineQ.WinUI.SmokeTests.csproj
sh FineQ.WinUI/tests/verify-smoke-tests.sh   # static wiring checks, no build
```

## Requirements

- Windows 10 1809 or later / Windows 11, x64.
- .NET 10 SDK.
- Visual Studio 2022 or Build Tools with the .NET desktop and C++ (MSVC) workloads, plus the
  Windows SDK.
- Rust stable with the `x86_64-pc-windows-msvc` target, and `uniffi-bindgen-cs` 0.12.1
  (UniFFI 0.32.2) if you need to regenerate the bindings.
- Optional: WinApp CLI (`winget install Microsoft.winappcli --source winget`) for UI
  inspection and packaging commands.

Full prerequisites, including the macOS binding workflow, are in
[`../docs/windows-build.md`](../docs/windows-build.md).

## The native DLL is required

The app talks to the Rust core through `fineq_ffi.dll`, a cdylib built for
`x86_64-pc-windows-msvc`. The generated bindings load it **by name** from the folder that
contains `FineQ.exe`, so:

- the DLL must sit beside the executable, otherwise the app starts and immediately fails;
- the DLL for a given run must match the C# bindings in `apps/windows/bindings`, so
  rebuild both together;
- `VCRUNTIME140.dll` must be available, because `fineq_ffi.dll` links the MSVC C runtime.
  Velopack handles this with `--framework vcredist143-x64`; for local runs the project
  carries a copy in this folder.

`FineqNativeLibrary` (an MSBuild property) tells the project where the freshly built DLL
lives:

```powershell
cargo build --locked --release -p fineq-ffi --target x86_64-pc-windows-msvc
uniffi-bindgen-cs --library --no-format -o apps/windows/bindings `
    target/x86_64-pc-windows-msvc/release/fineq_ffi.dll

$native = (Resolve-Path target/x86_64-pc-windows-msvc/release/fineq_ffi.dll)
dotnet build FineQ.WinUI/FineQ.WinUI.csproj -c Debug -p:Platform=x64 `
    --property:FineqNativeLibrary=$native
```

Both `fineq_ffi.dll` and `VCRUNTIME140.dll` in this folder are gitignored: in CI they come
from the Rust build and the VC++ redistributable bootstrap, not from the repository.

## Build and run

From this directory, in an **x64** shell:

```powershell
dotnet build
dotnet run
```

`dotnet run` launches the unpackaged app directly from `bin/`. Pass
`--property:FineqNativeLibrary=<absolute path to fineq_ffi.dll>` when you want the project
to place a freshly built DLL next to the exe.

### WinApp CLI

`winapp run . --detach --json` registers a debug MSIX identity and launches the app with
package identity. That is the right tool for a **packaged** WinUI app, but **this project is
unpackaged** on purpose to match the Velopack deployment, so use `dotnet run` (or the
published `FineQ.exe`) to start it. The WinApp CLI is still useful against that process:

```powershell
winapp ui inspect -a FineQ --interactive   # element tree and selectors
winapp ui screenshot -a FineQ -o shot.png  # capture the window
winapp ui invoke -a FineQ ...              # drive a control
winapp find-ui "cue list table"            # find a working WinUI sample first
```

## Publish and package with Velopack

```powershell
dotnet publish FineQ.WinUI.csproj -c Release -p:Platform=x64 `
    --self-contained true -p:WindowsAppSDKSelfContained=true `
    -p:FineqNativeLibrary=$native -p:Version=0.1.0 -o publish
Copy-Item $native publish/ -Force

vpk pack --packId FineQ --packVersion 0.1.0 --packDir publish `
    --mainExe FineQ.exe --framework vcredist143-x64 --channel win `
    --outputDir Releases
```

`--self-contained true` bundles the .NET runtime and `WindowsAppSDKSelfContained=true`
bundles the Windows App SDK runtime; an unpackaged app gets neither from a framework
package. `PublishSingleFile` stays off: Velopack and the native DLL need loose files, and
the Windows App SDK runtime is deployed as a set of files beside the exe. The installer,
the portable zip, the `.nupkg` and the `releases.win.json` feed land in `Releases/`.

The release workflow does exactly this and uploads to the tag's GitHub release. See
[`../docs/windows-release.md`](../docs/windows-release.md) for versioning, channel `win`,
delta behaviour and the auto-update flow, and
[`../docs/windows-parity.md`](../docs/windows-parity.md) for what is ported so far.
