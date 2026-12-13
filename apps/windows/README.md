# fineQ for Windows

Native WPF frontend for fineQ, built on .NET 8 (`net8.0-windows`) and the shared
`fineq-ffi` UniFFI bindings.

## Layout

```
apps/windows/
  FineQ.csproj        WPF project (root namespace FineQ.Windows)
  App.xaml(.cs)       startup composition root
  AssemblyInfo.cs     WPF ThemeInfo attribute
  bindings/           generated C# bindings (namespace uniffi.fineq_ffi)
  Platform/           WindowsOutputSink plus audio/MIDI/OSC output
  Services/           application services (e.g. keyboard bindings)
  ViewModels/         WorkspaceViewModel, CueRowViewModel, ...
  Views/              MainWindow, TransportBar, WelcomeView, ...
  Controls/           shared WPF controls
  Resources/          dictionaries and assets
  Assets/             bundled files
  scripts/            binding generation and Windows build scripts
```

The generated bindings and the folders above are compiled by the SDK project. See
[`docs/windows-build.md`](../../docs/windows-build.md) for prerequisites and build steps.

`NAudio 2.2.1` is the only NuGet dependency; it provides WASAPI playback/device
enumeration and MIDI output for the platform layer.

## Build status

This scaffold was written on macOS, which has no .NET SDK, so the WPF project could not be
compiled or run here. Bindings are generated with `uniffi-bindgen-cs`; the Windows build is
performed by `scripts/build-windows.ps1` on a Windows machine.
