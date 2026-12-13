# Building fineQ for Windows

The Windows frontend is a WPF application on .NET 8 (`net8.0-windows`, `UseWPF`), with the
root namespace `FineQ.Windows`. It links against the same `fineq-ffi` bridge as the macOS
app through generated C# bindings.

## Status

The project scaffold, startup code and build scripts are checked in, but **they have not
been compiled**. This repository was prepared on macOS, which has no .NET SDK, so no
Windows build, restore or WPF compilation has been run. Treat Windows build verification as
outstanding until it is produced on Windows hardware.

## Prerequisites (Windows)

- Windows 10/11 x64.
- .NET 8 SDK (`dotnet --version` reports 8.x).
- Visual Studio 2022 Build Tools (or VS 2022) with the **.NET desktop development**
  workload: MSVC C++ toolchain and the Windows 10/11 SDK are needed to link the Rust DLL.
- Rust stable with the `x86_64-pc-windows-msvc` target (`rustup target add
  x86_64-pc-windows-msvc`).
- `uniffi-bindgen-cs` **0.12.1** (UniFFI 0.32.2), which must match the generated bindings
  already in `apps/windows/bindings`. Put `uniffi-bindgen-cs.exe` in `.tools\bin`, add it to
  `PATH`, or point `UNIFFI_BINDGEN_CS` at it.

## Build

From the repository root:

```powershell
pwsh apps/windows/scripts/build-windows.ps1
```

The script:

1. Checks for `cargo` and `dotnet`, and installs `x86_64-pc-windows-msvc` through `rustup`
   when needed.
2. Runs `cargo build --locked --release -p fineq-ffi --target x86_64-pc-windows-msvc`.
3. Regenerates `apps/windows/bindings` from
   `target\x86_64-pc-windows-msvc\release\fineq_ffi.dll`.
4. Runs `dotnet build apps\windows\FineQ.csproj -c Release`, or `dotnet publish` when
   `-Publish` is provided.
5. Copies `fineq_ffi.dll` next to `FineQ.exe` in
   `apps\windows\bin\Release\net8.0-windows\` (build mode) or `apps\windows\publish\`
   (publish mode).

Equivalent manual steps:

```powershell
cargo build --locked --release -p fineq-ffi --target x86_64-pc-windows-msvc
uniffi-bindgen-cs --library --no-format -o apps/windows/bindings `
    target/x86_64-pc-windows-msvc/release/fineq_ffi.dll
dotnet build apps/windows/FineQ.csproj -c Release
Copy-Item target/x86_64-pc-windows-msvc/release/fineq_ffi.dll `
    apps/windows/bin/Release/net8.0-windows/ -Force
```

For release packaging, use `./apps/windows/scripts/build-windows.ps1 -Publish -Version 0.1.0`
or add `-Pack` to run `vpk pack` and produce Velopack update artifacts. See
[Windows release](windows-release.md).

`fineq_ffi.dll` **must** sit beside `FineQ.exe`; the bindings load it by name at runtime.

## Regenerating bindings on macOS

The checked-in bindings were generated with:

```sh
cargo build --release -p fineq-ffi
apps/windows/scripts/generate-bindings.sh
```

The script runs `.tools/bin/uniffi-bindgen-cs --library --no-format -o
apps/windows/bindings target/release/libfineq_ffi.dylib` from the repository root.

## Startup composition

`App.xaml.cs` is the only composition root:

1. Creates `FineQ.Windows.Platform.WindowsOutputSink`.
2. Creates the live engine with `uniffi.fineq_ffi.Core.Live(sink)`.
3. Calls `sink.AttachCore(core)` so voice completions, meters and device reports can reach
   the engine; without it a finished voice never clears its running state.
4. Seeds the OSC loopback guard with `sink.ConfigureOscListener(snapshot.OscEnabled,
   snapshot.OscListenPort)` and calls `sink.ReportDevices()`.
5. Creates `FineQ.Windows.ViewModels.WorkspaceViewModel` and assigns it to
   `FineQ.Windows.Views.MainWindow.DataContext`, shows the window and calls
   `StartPolling()`.
6. On exit, stops and disposes the view model, disposes the sink, then disposes the core.
   Sink workers are stopped **before** the core they call back into is freed. Dispatcher,
   AppDomain and unobserved-task exceptions are reported and shutdown is explicit.

`App` only seeds the startup OSC listener state. The view model must call
`sink.ConfigureOscListener(...)` again when the operator changes OSC settings; otherwise the
loopback guard keeps the values captured at startup.

### Integration assumptions

These follow from the shared contract but are not yet enforced by a compiler here:

- `WindowsOutputSink()` has a public/internal parameterless constructor and implements
  `uniffi.fineq_ffi.OutputSink.Enqueue(OutputEvent)` by queueing work.
- `WorkspaceViewModel(Core core, WindowsOutputSink sink)` is the constructor signature used
  by `App.xaml.cs`.
- `MainWindow()` has a parameterless constructor and inherits/binds through `DataContext`.
- Generated binding types are `internal`. Any public app type that exposes them (e.g.
  `WorkspaceViewModel.Core`) must be `internal` as well, or the build will report
  inconsistent accessibility.
- The workspace view model must not dispose the core independently of `App`; `Core.Dispose`
  is idempotent, but ownership stays with the application.

If the ViewModels or Platform agents choose different constructor shapes, update the small
composition block in `App.xaml.cs` (and this document) rather than adding adapters.

## Package dependencies

`NAudio 2.2.1` supplies WASAPI playback, device enumeration and MIDI output for
`FineQ.Windows.Platform`. `Velopack 1.2.161` supplies installer packaging and in-app
updates for the WPF app. No other NuGet packages are added by the application shell.
