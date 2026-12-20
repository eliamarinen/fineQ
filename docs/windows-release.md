# Releasing fineQ for Windows

This document describes the Windows build, the Velopack installer, and the auto-update
path for the **WinUI 3** app in [`FineQ.WinUI/`](https://github.com/eliamarinen/fineQ/tree/main/FineQ.WinUI).
It complements [`docs/windows-build.md`](windows-build.md), which covers the prerequisites
and the local developer build.

The Windows app ships **unpackaged**. There is no MSIX, no package identity and no
Windows App SDK runtime installer to distribute: the Windows App SDK is published
app-local, and Velopack produces the installer and updater that operators use. The WPF app
under `apps/windows/` is kept as a frozen reference during the migration and is no longer
built or released.

**Status:** this pipeline is live and publishes the WinUI 3 app to GitHub Releases
(`v0.3.0` and subsequent `v0.4.0-alpha.x` pre-releases). Builds are currently unsigned,
and the in-app `CheckForUpdatesAsync` check still needs to be wired into
`FineQ.WinUI/App.xaml.cs` (see [Auto-update behaviour](#auto-update-behaviour)).

## Versions and tags

The Windows app uses three-part semver. `FineQ.WinUI/FineQ.WinUI.csproj` does not pin a
version, so a plain local build reports `1.0.0`; the release workflow passes
`-p:Version=<version>` to `dotnet publish` and the same value to `vpk pack`.

The release workflow accepts either tag spelling for the first release:

| Git tag | Velopack / assembly version | Release tag used for upload |
| --- | --- | --- |
| `v0.1` | `0.1.0` | `v0.1` (verbatim) |
| `v0.1.0` | `0.1.0` | `v0.1.0` (verbatim) |
| `v0.2.0-beta.1` | `0.2.0-beta.1` | `v0.2.0-beta.1` (verbatim) |

Four-part versions such as `0.1.0.0` are rejected: Velopack does not support them. A
`workflow_dispatch` run takes the version from its `version` input (default `0.1.0`) and
creates the tag `v<version>`; the optional `tag` input attaches to an existing release tag
instead.

The tag is deliberately kept verbatim so `vpk upload --merge` lands on the existing
release for the tag that triggered the run. Only the numeric version is normalised.

## Workflow

[`../.github/workflows/windows-release.yml`](https://github.com/eliamarinen/fineQ/blob/main/.github/workflows/windows-release.yml)
runs on `windows-latest` and is triggered by:

- a pushed tag matching `v*` (hyphenated semver tags like `v0.4.0-alpha.8` are marked as
  pre-releases automatically);
- `workflow_dispatch` with optional `version`, `tag`, `build_only`, and `prerelease`
  inputs.

It requests `permissions: contents: write` because Velopack creates or updates a GitHub
release. The `GITHUB_TOKEN` is passed to `vpk` through the `VPK_TOKEN` environment
variable, never on the command line. Concurrent runs of the same ref are queued.

Steps, in order:

1. Check out the triggering commit; install the .NET 10 SDK with
   `actions/setup-dotnet@v4`, which is what the `net10.0-windows` target needs.
2. Install stable Rust with the `x86_64-pc-windows-msvc` target
   (`dtolnay/rust-toolchain@stable`).
3. Resolve and validate the version/tag.
4. Install `uniffi-bindgen-cs` from the `v0.12.1+v0.32.2` git tag with `cargo install`.
   This must match the `uniffi 0.32.2` dependency in `Cargo.toml`.
5. `cargo build --locked --release -p fineq-ffi --target x86_64-pc-windows-msvc`.
6. Regenerate `apps/windows/bindings` from the freshly built
   `target/x86_64-pc-windows-msvc/release/fineq_ffi.dll`. The WinUI project links that
   same binding file, so this step feeds the release build.
7. Publish the WinUI app:

   ```sh
   dotnet publish FineQ.WinUI/FineQ.WinUI.csproj \
       -c Release \
       -p:Platform=x64 \
       --self-contained true \
       -p:WindowsAppSDKSelfContained=true \
       -p:FineqNativeLibrary="<absolute path to fineq_ffi.dll>" \
       -p:Version=<version> \
       -o FineQ.WinUI/publish
   ```

   `WindowsAppSDKSelfContained=true` puts the Windows App SDK runtime beside the exe and
   `--self-contained true` does the same for the .NET runtime, so the machine running
   fineQ needs neither installed and the unpackaged app needs no bootstrap identity.
   `FineqNativeLibrary` points at the DLL built in step 5 by absolute path.
   `PublishSingleFile` stays off; Velopack and the native DLL need loose files. The step
   copies `fineq_ffi.dll` into `FineQ.WinUI/publish` and fails if either `FineQ.exe` or
   `fineq_ffi.dll` is missing.
8. Install the pinned CLI: `dotnet tool install --global vpk --version 1.2.161`.
9. Try to download the previous published release into `FineQ.WinUI/Releases` so `vpk`
   can generate a delta. This step has `continue-on-error: true`: the first release has
   no feed yet, and a missing previous release only means a full package is uploaded.
10. Pack with pack id `FineQ`, main executable `FineQ.exe`, channel `win`, and
    `--framework vcredist143-x64`. The framework is required because `fineq_ffi.dll` is
    an MSVC cdylib that needs `VCRUNTIME140.dll`; Velopack bootstraps the VC++
    redistributable so a clean install does not depend on the operator already having it.
    The installer icon comes from the main executable, which embeds
    `FineQ.WinUI/Assets/AppIcon.ico` through `ApplicationIcon`.
11. Upload with `--merge --publish` to the release for the triggering tag. `--merge`
    attaches the new assets to that release instead of creating a second one;
    `--publish` makes it live immediately.

Artifacts are written to `FineQ.WinUI/Releases`: the installer (`FineQ-win-Setup.exe`),
the portable zip, the full `.nupkg` and the `releases.win.json` feed that the app reads.
Exact file names embed the pack id and version; list the directory after a local pack
rather than assuming them.

### First release

There is no previous feed, so expect the download step to fail (ignored) and the upload
to contain only a full package. Install that `Setup.exe` once by hand; subsequent
releases can then use deltas and the in-app updater starts from an installed copy.

## Building and packing locally

On Windows x64, from the repository root:

```powershell
# Build the Rust bridge and refresh the generated bindings
cargo build --locked --release -p fineq-ffi --target x86_64-pc-windows-msvc
uniffi-bindgen-cs --library --no-format -o apps/windows/bindings `
    target/x86_64-pc-windows-msvc/release/fineq_ffi.dll

# Debug build and run (unpackaged, no MSIX identity)
$native = (Resolve-Path target/x86_64-pc-windows-msvc/release/fineq_ffi.dll)
dotnet run --project FineQ.WinUI/FineQ.WinUI.csproj --property:FineqNativeLibrary=$native

# Self-contained publish into FineQ.WinUI/publish
dotnet publish FineQ.WinUI/FineQ.WinUI.csproj -c Release -p:Platform=x64 `
    --self-contained true -p:WindowsAppSDKSelfContained=true `
    -p:FineqNativeLibrary=$native -p:Version=0.1.0 -o FineQ.WinUI/publish
Copy-Item $native FineQ.WinUI/publish/ -Force

# Pack into FineQ.WinUI/Releases
dotnet tool install --global vpk --version 1.2.161
vpk pack --packId FineQ --packVersion 0.1.0 --packDir FineQ.WinUI/publish `
    --mainExe FineQ.exe --framework vcredist143-x64 --channel win `
    --outputDir FineQ.WinUI/Releases
```

Do not use `winapp run . --detach --json` for this project: that command registers a debug
MSIX identity for packaged WinUI apps, and this app is unpackaged by design. Use
`dotnet run` or the published `FineQ.exe`. The WinApp CLI remains useful for inspecting
the running app (`winapp ui inspect -a FineQ`).

Uploading is intentionally not scripted locally. To publish by hand, set the token in the
environment and reuse the CI arguments:

```powershell
$env:VPK_TOKEN = '<github token with contents:write>'
vpk upload github --repoUrl https://github.com/eliamarinen/fineQ `
    --channel win --outputDir FineQ.WinUI/Releases `
    --tag v0.1.0 --merge --publish
```

## Auto-update behaviour

`VelopackApp.Build().Run()` must execute before the first WinUI type is touched so
Velopack can handle install and update hooks (first run, uninstall, update apply). The
project defines `DISABLE_XAML_GENERATED_MAIN`, which lets the app supply its own entry
point:

```csharp
[STAThread]
private static void Main(string[] args)
{
    VelopackApp.Build().Run();
    var app = new App();
    app.InitializeComponent();
    app.Run();
}
```

The update check flow below is implemented in the frozen WPF reference
(`apps/windows/App.xaml.cs`) and has not yet been wired into `FineQ.WinUI/App.xaml.cs`.
For now, `FineQ.WinUI` runs `VelopackApp.Build().Run()` for install/update hooks, while
operators update by downloading the latest installer from GitHub Releases.

Target behavior once wired in WinUI (started after the shell is up, without awaiting it,
so the window appears immediately):

1. Builds `new UpdateManager(new GithubSource("https://github.com/eliamarinen/fineQ",
   accessToken: null, prerelease: false))`. Public releases only, unauthenticated.
2. Returns immediately when `manager.IsInstalled` is false (running from `bin/` or the
   publish folder is not a Velopack install).
3. Calls `CheckForUpdatesAsync()`. If a newer version exists, it first checks whether
   audio may be live (`RunningCount > 0` or a panic fade is in progress). A live show is
   never interrupted by a modal prompt: the update is offered again on the next launch.
4. With no live audio it shows a Yes/No prompt with the version number, using the WinUI
   content dialog API rather than a WPF message box. Declining leaves the app untouched.
   On Yes it downloads the update and calls `ApplyUpdatesAndRestart`, which exits and
   relaunches immediately.
5. If a cue starts during the download, it remembers the update and shows a notice
   instead. On exit it stops the core service, disposes the output sink **before** the
   core, then calls `WaitExitThenApplyUpdates(..., silent: true, restart: true)`. This
   avoids the updater's 60-second grace period killing a live show: the update waits until
   the operator closes fineQ.
6. Every failure (offline, GitHub rate limit, malformed feed, not installed, checksum) is
   caught and logged; startup and playback are never affected.

Velopack can also auto-apply a downloaded update on the next launch. The explicit paths
above are preferred; the deferred case still hands the package to the updater on exit.

## Updating an installed copy

To exercise the updater end to end:

1. Install `FineQ-win-Setup.exe` from a published release.
2. Bump the version and push a matching tag on a later commit.
3. Let the workflow publish the new release.
4. Start the installed fineQ. It should prompt after the window appears. With no cues
   running it downloads, restarts and reports the new version.
5. Repeat with an audio cue running: the prompt should still appear, but after download
   the restart must be deferred until the app is closed.

## Troubleshooting

| Symptom | Likely cause |
| --- | --- |
| Workflow fails resolving the version | Tag is not semver (`v0.1` and `v0.1.0` are accepted). |
| `NETSDK1045` or a missing `net10.0` reference pack | The runner installed .NET 8; the job needs the .NET 10 SDK. |
| `FineQ.exe` or `fineq_ffi.dll` missing after publish | Rust build or bindings step failed, or `FineqNativeLibrary` points at the wrong path. |
| App starts and immediately exits with no window | The app-local Windows App SDK runtime is missing from the publish folder, or the leftover spike `fineq_ffi.dll` was used instead of the built one. |
| `vpk pack` rejects the executable | `--mainExe` must be a file name (`FineQ.exe`), not a path. |
| Upload returns 403/404 | The job lacks `contents: write` or the token is not in `VPK_TOKEN`. |
| No delta in the release | The previous release download failed or is empty; a full `.nupkg` is still produced. |
| App installs but never prompts | It was launched from a non-installed folder (`IsInstalled` is false), the feed has no newer version, or GitHub is rate-limited. |
| Prompt appears but update fails | Check the app log; failures are swallowed by design. |

## What is not verified

- The in-app `CheckForUpdatesAsync` prompt is not yet wired into
  `FineQ.WinUI/App.xaml.cs`, so automated update prompts and deferred live-show restarts
  have not been exercised on WinUI.
- Installers are currently unsigned (SmartScreen warns on first launch).
- The static checks in
  [`../apps/windows/tests/verify-port.sh`](https://github.com/eliamarinen/fineQ/blob/main/apps/windows/tests/verify-port.sh)
  target the WPF reference tree; they prove that the reference wiring exists in source,
  not that the WinUI app works.
