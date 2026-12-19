---
title: Download fineQ
description: Download the latest fineQ macOS build, and follow the Windows frontend as it becomes available.
hide:
  - toc
---

# Download fineQ

fineQ is distributed through [GitHub Releases](https://github.com/eliamarinen/fineQ/releases).
Each release lists its downloadable files with platform labels, sizes and download
counts. The list below is fetched directly from the GitHub Releases API, so it always
reflects the published releases.

<div class="fineq-release-toolbar">
  <button class="md-button md-button--primary" data-fineq-reload>Refresh releases</button>
  <a class="md-button" href="https://github.com/eliamarinen/fineQ/releases">All releases on GitHub</a>
</div>

<div id="fineq-releases"
     data-repo="{{ extra.github_repo }}"
     data-api="{{ extra.releases_api }}">
  <p class="fineq-empty">Loading releases…</p>
  <noscript>
    <p class="fineq-empty">
      JavaScript is required for the live release list.
      <a href="https://github.com/eliamarinen/fineQ/releases">Open GitHub Releases</a>.
    </p>
  </noscript>
</div>

## Before you install

!!! warning "macOS builds are ad-hoc signed"

    The macOS bundle is signed ad-hoc (`codesign --sign -` in `apps/macos/build.sh`), not
    notarized. On first launch, right-click the app and choose **Open**, or allow it under
    **System Settings → Privacy & Security**.

!!! note "Windows builds are not published yet"

    The Windows frontend is still being brought up and has not been compiled or released.
    See [Windows Build & Verify](windows-build.md) and the
    [Windows Parity Map](windows-parity.md) under **Developing** for the current state.

## Which file do I need?

| File | Platform | Use |
| --- | --- | --- |
| `fineQ-<version>-macos-arm64.zip` | macOS 13+ on Apple silicon | Unzip and move `fineQ.app` to Applications. |
| Windows build | Windows 10/11 x64 | **Not published yet.** Build from source or follow [Windows Build & Verify](windows-build.md). |
| Source code | Any platform | Download the tag archive from GitHub Releases or clone the repository. |

Release assets are matched by platform token, so keep `macos` or `windows` in the file
name when uploading a build.

New to fineQ? Head to the [User Manual](manual/index.md) or
[Getting Started](manual/getting-started.md) after installing.

## Build from source

```sh
git clone https://github.com/eliamarinen/fineQ.git
cd fineQ
sh apps/macos/verify.sh
```

Compiling and verification steps live under **Developing**:
[macOS Build & Verify](macos.md) and [Windows Build & Verify](windows-build.md).

## License

fineQ is released under the [Business Source License 1.1](https://github.com/eliamarinen/fineQ/blob/main/LICENSE)
with an Additional Use Grant for personal, non-commercial use. Commercial use requires a
separate license.
