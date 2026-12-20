---
title: Download fineQ
description: Download fineQ for macOS or Windows from GitHub Releases.
hide:
  - navigation
  - toc
---

<div class="fineq-downloads" markdown="1">

# Download fineQ

Builds are hosted on [GitHub Releases](https://github.com/eliamarinen/fineQ/releases). This
list pulls straight from GitHub so it stays current, and hides internal updater files
like `appcast.xml`, `updates.json`, and `.nupkg`.

<div class="fineq-release-toolbar">
  <button class="md-button md-button--primary fineq-cta" data-fineq-reload>Refresh releases</button>
  <a class="md-button fineq-cta" href="https://github.com/eliamarinen/fineQ/releases">All releases on GitHub</a>
</div>

<div id="fineq-releases"
     data-repo="{{ extra.github_repo }}"
     data-api="{{ extra.releases_api }}">
  <p class="fineq-empty">Loading releases...</p>
  <noscript>
    <p class="fineq-empty">
      JavaScript is needed for the live list.
      <a href="https://github.com/eliamarinen/fineQ/releases">Open GitHub Releases</a>.
    </p>
  </noscript>
</div>

## Which file to pick

| File | Platform | How to install |
| --- | --- | --- |
| `fineQ-<version>-macos-arm64.dmg` | macOS 13+ (Apple silicon) | Open the disk image and drag fineQ.app into Applications. |
| `fineQ-<version>-macos-arm64.zip` | macOS 13+ (Apple silicon) | Unzip and move fineQ.app into Applications. |
| `FineQ-win-Setup.exe` | Windows 10/11 (x64) | Run the installer. Updates work automatically once installed. |
| `FineQ-win-Portable.zip` | Windows 10/11 (x64) | Unzip anywhere and run `FineQ.exe` without installing. |

## Before you open it

<div class="fineq-note" markdown="1">
macOS builds are ad-hoc signed and aren't notarized, so Gatekeeper may block the first
launch. Right-click fineQ.app in Applications and choose Open, or allow it under System
Settings > Privacy & Security.
</div>

Windows builds are published on GitHub Releases alongside macOS and aren't code-signed,
so Microsoft Defender SmartScreen may warn on first run (click **More info** and then
**Run anyway**). Parts of the Windows app are still catching up — check the
[Windows parity map](windows-parity.md) for what works and what's still planned.

If you're new to fineQ, start with [Getting started](manual/getting-started.md). If
you'd rather build from source, instructions live under Developing in
[macOS build and verify](macos.md) and [Windows build and verify](windows-build.md).

## License

fineQ is free for personal, non-commercial use under the
[Business Source License 1.1](https://github.com/eliamarinen/fineQ/blob/main/LICENSE).
Venues, businesses, and client work need a commercial license.

</div>
