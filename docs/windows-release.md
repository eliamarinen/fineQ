# Releasing fineQ for Windows

This document describes the Windows build, the Velopack installer, and the auto-update
path. It complements [`docs/windows-build.md`](windows-build.md), which covers the
prerequisites and the local developer build.

**Status:** the workflow, packaging and update code are written but have not run. There
is no .NET/WPF toolchain on the macOS machine that authored them, so the first Windows
CI run is also the first compile. Treat this document as the intended pipeline, not as a
record of a successful release.

## Versions and tags

The Windows app uses three-part semver. `apps/windows/FineQ.csproj` defaults to
`<Version>0.1.0</Version>`, which is what a plain local build reports.

The release workflow accepts either tag spelling for the first release:

| Git tag | Velopack / assembly version | Release tag used for upload |
| --- | --- | --- |
| `v0.1` | `0.1.0` | `v0.1` (verbatim) |
| `v0.1.0` | `0.1.0` | `v0.1.0` (verbatim) |
| `v0.2.0-beta.1` | `0.2.0-beta.1` | `v0.2.0-beta.1` (verbatim) |

Four-part versions such as `0.1.0.0` are rejected: Velopack does not support them. A
`workflow_dispatch` run takes the version from its `version` input (default `0.1.0`) and
creates the tag `v<version>`.

The tag is deliberately kept verbatim so `vpk upload --merge` lands on the existing
release for the tag that triggered the run. Only the numeric version is normalised.

## Workflow

[`../.github/workflows/windows-release.yml`](https://github.com/eliamarinen/fineQ/blob/main/.github/workflows/windows-release.yml)
runs on `windows-latest` and is triggered by:

- a pushed tag matching `v*`;
- `workflow_dispatch` with an optional semver input.

It requests `permissions: contents: write` because Velopack creates or updates a GitHub
release. The `GITHUB_TOKEN` is passed to `vpk` through the `VPK_TOKEN` environment
variable, never on the command line. Concurrent runs of the same ref are queued.

Steps, in order:

1. Check out the triggering commit; install .NET 8 with `actions/setup-dotnet@v4`.
2. Install stable Rust with the `x86_64-pc-windows-msvc` target
   (`dtolnay/rust-toolchain@stable`).
3. Resolve and validate the version/tag.
4. Install `uniffi-bindgen-cs` from the `v0.12.1+v0.32.2` git tag with `cargo install`.
   This must match the `uniffi 0.32.2` dependency in `Cargo.toml`.
5. `cargo build --locked --release -p fineq-ffi --target x86_64-pc-windows-msvc`.
6. Regenerate `apps/windows/bindings` from the freshly built
   `target/x86_64-pc-windows-msvc/release/fineq_ffi.dll`.
7. Publish the WPF app:

   ```powershell
   dotnet publish apps/windows/FineQ.csproj -c Release -r win-x64 `
       --self-contained true -p:Version=<version> -o apps/windows/publish
   ```

   The publish is self-contained so the machine running fineQ does not need a .NET
   runtime. `PublishSingleFile` stays off; Velopack and the native DLL need loose files.
   The step fails if `FineQ.exe` or `fineq_ffi.dll` is missing from the output.
8. Install the pinned CLI: `dotnet tool install --global vpk --version 1.2.161`.
9. Try to download the previous published release into `apps/windows/Releases` so `vpk`
   can generate a delta. This step has `continue-on-error: true`: the first release has
   no feed yet, and a missing previous release only means a full package is uploaded.
10. Pack with channel `win`, pack id `FineQ`, main executable `FineQ.exe` and
    `apps/windows/Assets/fineq.ico`.
11. Upload with `--merge --publish` to the release for the triggering tag. `--merge`
    attaches the new assets to that release instead of creating a second one;
    `--publish` makes it live immediately.

Artifacts are written to `apps/windows/Releases`: the installer (`*Setup.exe`), the
portable zip, the full `.nupkg` and the `releases.win.json` feed that the app reads.
Exact file names embed the pack id and version; list the directory after a local pack
rather than assuming them.

### First release

There is no previous feed, so expect the download step to fail (ignored) and the upload
to contain only a full package. Install that `Setup.exe` once by hand; subsequent
releases can then use deltas and the in-app updater starts from an installed copy.

## Building and packing locally

On Windows, from the repository root:

```powershell
# Framework-dependent build into apps/windows/bin/Release/net8.0-windows
pwsh apps/windows/scripts/build-windows.ps1

# Self-contained publish into apps/windows/publish
pwsh apps/windows/scripts/build-windows.ps1 -Publish -Version 0.1.0

# Publish and run vpk pack into apps/windows/Releases
pwsh apps/windows/scripts/build-windows.ps1 -Publish -Pack -Version 0.1.0
```

The script builds the Rust DLL, regenerates the bindings, publishes, and copies
`fineq_ffi.dll` beside `FineQ.exe`. `-Pack` requires the `vpk` global tool; install the
same version as the package reference:

```powershell
dotnet tool install --global vpk --version 1.2.161
```

Uploading is intentionally not part of the local script. To publish by hand, set the
token in the environment and reuse the CI arguments:

```powershell
$env:VPK_TOKEN = '<github token with contents:write>'
vpk upload github --repoUrl https://github.com/eliamarinen/fineQ `
    --channel win --outputDir apps/windows/Releases `
    --tag v0.1.0 --merge --publish
```

## Auto-update behaviour

`App.xaml.cs` contains the custom `Main` selected by `<StartupObject>`:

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

`VelopackApp.Build().Run()` must execute before WPF types are loaded so Velopack can
handle install/update hooks. `App.xaml` is compiled as a `Page` (with
`ApplicationDefinition Remove="App.xaml"`) to stop the SDK generating a competing `Main`.

After the main window is shown and polling has started, `OnStartup` fires
`CheckForUpdatesAsync()` without awaiting it:

1. Builds `new UpdateManager(new GithubSource("https://github.com/eliamarinen/fineQ",
   accessToken: null, prerelease: false))`. Public releases only, unauthenticated.
2. Returns immediately when `manager.IsInstalled` is false (running from `bin/Debug` or
   the publish folder is not a Velopack install).
3. Calls `CheckForUpdatesAsync()`. If a newer version exists, it first checks whether
   audio may be live (`RunningCount > 0` or a panic fade is in progress). A live show is
   never interrupted by a modal prompt: the update is offered again on the next launch.
4. With no live audio it shows a Yes/No prompt with the version number. Declining leaves
   the app untouched. On Yes it downloads the update and calls
   `ApplyUpdatesAndRestart`, which exits and relaunches immediately.
5. If a cue starts during the download, it remembers the update and shows a notice
   instead. `OnExit` stops polling, disposes the view model, sink and core, then calls
   `WaitExitThenApplyUpdates(..., silent: true, restart: true)`. This avoids the
   updater's 60-second grace period killing a live show: the update waits until the
   operator closes fineQ.
6. Every failure (offline, GitHub rate limit, malformed feed, not installed, checksum)
   is caught and written to `Debug`; startup and playback are never affected.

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
| `FineQ.exe` or `fineq_ffi.dll` missing after publish | Rust build or bindings step failed, or `FineQNativeLibrary` points at the wrong path. |
| `vpk pack` rejects the executable | `--mainExe` must be a file name (`FineQ.exe`), not a path. |
| Upload returns 403/404 | The job lacks `contents: write` or the token is not in `VPK_TOKEN`. |
| No delta in the release | The previous release download failed or is empty; a full `.nupkg` is still produced. |
| App installs but never prompts | It was launched from a non-installed folder (`IsInstalled` is false), the feed has no newer version, or GitHub is rate-limited. |
| Prompt appears but update fails | Check the installed app's debug output; failures are swallowed by design. |

## What is not verified

- No Windows machine was available. The WPF project, bindings and this workflow have not
  been compiled or run.
- The workflow has never executed; action versions and `vpk` flags follow the published
  Velopack 1.2.161 and GitHub Actions documentation.
- The install/update cycle, icon, shortcuts and uninstall behaviour are unverified.
- The static checks in
  [`../apps/windows/tests/verify-port.sh`](https://github.com/eliamarinen/fineQ/blob/main/apps/windows/tests/verify-port.sh) prove
  that the wiring exists in source, not that it works.
