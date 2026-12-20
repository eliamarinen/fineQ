# Building fineQ for Windows

The Windows frontend is a **WinUI 3** application on .NET 10
(`net10.0-windows10.0.26100.0`, `UseWinUI`), with the assembly name `FineQ` and the root
namespace `FineQ_WinUI`. The project lives in [`FineQ.WinUI/`](https://github.com/eliamarinen/fineQ/tree/main/FineQ.WinUI)
and links against the same `fineq-ffi` bridge as the macOS app through generated C#
bindings.

It is built as an **unpackaged** app (`WindowsPackageType=None`) with the Windows App SDK
runtime shipped app-local (`WindowsAppSDKSelfContained=true`). There is no MSIX identity
and no separate Windows App SDK runtime install: an installed copy only needs the files
Velopack lays down. Velopack remains the installer and updater.

The WPF frontend under [`apps/windows/`](https://github.com/eliamarinen/fineQ/tree/main/apps/windows)
is kept as a **frozen reference** during the migration. It is not built or released any
more, but it still owns the generated bindings, the UI-agnostic platform layer
(`apps/windows/Platform/`) and the shared services (`apps/windows/Services/`) that the
WinUI project compiles directly. Only `bindings/fineq_ffi.cs`, `Platform/*.cs` and
`Services/{AppLog,CrashReporter,RecentShows,FineQCoreService}.cs` are linked from that
tree; WinUI-owned services, view models, views, controls and resources live under
`FineQ.WinUI/`. Do not remove the WPF reference until WinUI parity is built and verified
on Windows.

## Status

The WinUI project, its unpackaged self-contained configuration and the shared core service
are checked in. Building it on Windows needs the .NET 10 toolchain plus the MSVC and Windows
SDK components listed below. The shell is still being ported: view models and platform
services are moving into `FineQ.WinUI/`, while the cue list, inspector, transport bar and
settings views and the Velopack startup hook are still being wired. Treat interactive
parity as outstanding; see the [parity map](windows-parity.md) for the per-surface status.

## Prerequisites (Windows)

- Windows 10 1809 or later / Windows 11, x64.
- .NET 10 SDK (`dotnet --version` reports 10.x). The project targets `net10.0-windows`.
- Visual Studio 2022 or the Build Tools with the **.NET desktop development** and
  **Desktop development with C++** workloads: the MSVC toolchain and the Windows 10/11 SDK
  are needed to link the Rust DLL.
- Rust stable with the `x86_64-pc-windows-msvc` target
  (`rustup target add x86_64-pc-windows-msvc`).
- `uniffi-bindgen-cs` **0.12.1** (UniFFI 0.32.2), which must match the `uniffi 0.32.2`
  dependency in `Cargo.toml`. Put `uniffi-bindgen-cs.exe` in `.tools\bin`, add it to
  `PATH`, or point `UNIFFI_BINDGEN_CS` at it.
- Optional: the [WinApp CLI](https://github.com/microsoft/WinAppCli)
  (`winget install Microsoft.winappcli --source winget`) for `winapp ui inspect`,
  screenshots and UI driving against the running unpackaged app.

## Native bridge

Two artifacts must exist before the app can start:

1. `fineq_ffi.dll`, the Rust cdylib built for `x86_64-pc-windows-msvc`.
2. `apps/windows/bindings/fineq_ffi.cs`, the UniFFI-generated C# bindings for that DLL.

The WinUI project does not keep its own copy of the bindings. `FineQ.WinUI.csproj` links
`..\apps\windows\bindings\fineq_ffi.cs`, so the binding file generated for the WPF
reference app is also the binding file used by the WinUI app. Regenerating it changes both,
which is why the reference app stays on the tree until the port is finished.

The project reads the MSBuild property `FineqNativeLibrary` to locate the built DLL. CI
passes an absolute path. If the property is empty, the build still succeeds but you must
copy the DLL by hand.

`fineq_ffi.dll` **must** sit beside `FineQ.exe`: the bindings load it by name at runtime,
and a missing DLL produces an app that installs but never starts. `fineq_ffi.dll` is an
MSVC cdylib, so it also needs `VCRUNTIME140.dll`. Velopack's `vcredist143-x64` framework
installs the VC++ redistributable with the app; the project folder carries a local copy of
`VCRUNTIME140.dll` for running straight from `bin/`.

## Build and run locally

From the repository root, in an **x64** shell (the project defaults `RuntimeIdentifier` to
the current process architecture):

```powershell
cargo build --locked --release -p fineq-ffi --target x86_64-pc-windows-msvc

uniffi-bindgen-cs --library --no-format -o apps/windows/bindings `
    target/x86_64-pc-windows-msvc/release/fineq_ffi.dll

dotnet build FineQ.WinUI/FineQ.WinUI.csproj -c Debug -p:Platform=x64

$native = (Resolve-Path target/x86_64-pc-windows-msvc/release/fineq_ffi.dll)
dotnet run --project FineQ.WinUI/FineQ.WinUI.csproj --property:FineqNativeLibrary=$native
```

`winapp run . --detach --json` is the WinApp CLI path for a **packaged** WinUI app: it
registers a debug MSIX identity and launches the app through it. This project is
unpackaged on purpose, matching the Velopack deployment, so use `dotnet run` (or the
published `FineQ.exe`) to start it. The WinApp CLI is still useful against that process:

```powershell
winapp ui inspect -a FineQ --interactive
winapp ui screenshot -a FineQ -o screenshot.png
```

## Publish

The publish output is what Velopack packs, so it must contain `FineQ.exe`,
`fineq_ffi.dll`, the app-local Windows App SDK files and the bundled .NET runtime:

```powershell
dotnet publish FineQ.WinUI/FineQ.WinUI.csproj `
    -c Release `
    -p:Platform=x64 `
    --self-contained true `
    -p:WindowsAppSDKSelfContained=true `
    -p:FineqNativeLibrary="<repo>\target\x86_64-pc-windows-msvc\release\fineq_ffi.dll" `
    -p:Version=0.1.0 `
    -o FineQ.WinUI/publish

Copy-Item target/x86_64-pc-windows-msvc/release/fineq_ffi.dll FineQ.WinUI/publish/ -Force
```

Then pack and upload, exactly as the release workflow does:

```powershell
dotnet tool install --global vpk --version 1.2.161

vpk pack --packId FineQ --packVersion 0.1.0 --packDir FineQ.WinUI/publish `
    --mainExe FineQ.exe --framework vcredist143-x64 --channel win `
    --outputDir FineQ.WinUI/Releases
```

`PublishSingleFile` stays **off**: Velopack and the native DLL need loose files, and the
Windows App SDK runtime is deployed as a set of files beside the exe. See
[Windows release](windows-release.md) for the full pipeline, versioning and update flow.

## Startup composition

`FineQ.WinUI/App.xaml.cs` is the composition root for the WinUI app:

1. `App` derives from `Microsoft.UI.Xaml.Application`; `OnLaunched` creates `MainWindow`,
   captures `DispatcherQueue` and activates the window.
2. `App.Window`, `App.DispatcherQueue` and `App.WindowHandle` expose the window, the UI
   thread dispatcher and the HWND that WinRT interop (file pickers, `DataTransferManager`)
   needs through `InitializeWithWindow`. UI updates from the core's callbacks must be
   marshalled through `App.DispatcherQueue`.
3. The engine is reached through `FineQ.Windows.Services.FineQCoreService`, compiled from
   `apps/windows/Services/FineQCoreService.cs`. It owns `Core.Live(sink)`, calls
   `sink.AttachCore(_core)` so voice completions, meters and device reports reach the
   engine, and disposes the sink **before** the core.
4. `WindowsOutputSink.ConfigureOscListener(...)` seeds the OSC loopback guard at startup;
   the view model must call it again whenever the operator changes OSC settings.
5. Velopack must run before any WinUI type is touched. The project defines
   `DISABLE_XAML_GENERATED_MAIN` so the app supplies its own entry point, which calls
   `VelopackApp.Build().Run()` and then starts the WinUI application. Without that
   ordering Velopack cannot handle install and update hooks.

### Integration assumptions

These follow from the shared contract and the WPF reference, and are not enforced by a
WinUI compiler:

- `WindowsOutputSink()` has a public/internal parameterless constructor and implements
  `uniffi.fineq_ffi.OutputSink.Enqueue(OutputEvent)` by queueing work.
- Generated binding types are `internal`. Any public app type that exposes them must be
  `internal` as well, or the build reports inconsistent accessibility.
- Ownership of `Core` stays with `FineQCoreService` / `App`. Views and view models must not
  dispose it independently; `Core.Dispose` is idempotent.

## Regenerating bindings on macOS

The checked-in bindings were generated with:

```sh
cargo build --release -p fineq-ffi
apps/windows/scripts/generate-bindings.sh
```

The script runs `.tools/bin/uniffi-bindgen-cs --library --no-format -o
apps/windows/bindings target/release/libfineq_ffi.dylib` from the repository root. The
Windows DLL and the macOS dylib expose the same FFI surface, so either build can regenerate
the C# file.

## Package dependencies

`FineQ.WinUI.csproj` references `Microsoft.WindowsAppSDK 2.7.2` (WinUI 3 and the app-local
runtime), `Microsoft.Windows.SDK.BuildTools` and
`Microsoft.Windows.SDK.BuildTools.WinApp` (WinApp CLI support), `NAudio 2.2.1` for WASAPI
playback, device enumeration and MIDI output,
`WinUI.TableView 1.5.2` for the cue list control and `Velopack 1.2.161` for installer
packaging and in-app updates.
