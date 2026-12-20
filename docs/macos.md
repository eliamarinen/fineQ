# Building fineQ for macOS

fineQ's macOS app is a native SwiftUI frontend over the Rust core. It targets macOS 13
and later and builds with the Swift toolchain that ships with Xcode. For day-to-day usage
and shortcuts, see the [User Manual](manual/index.md).

## Requirements

- macOS 13 (Ventura) or later.
- Xcode or the Xcode Command Line Tools, including `swiftc` and `codesign`.
- Rust stable with `cargo` on `PATH`.
- A checkout of the repository:

```sh
git clone https://github.com/eliamarinen/fineQ.git
cd fineQ
```

## Build and verify

The supported entry point is:

```sh
sh apps/macos/verify.sh
```

The script:

1. runs the Rust test suite for the workspace;
2. builds `target/macos/fineQ.app` and generates the UniFFI Swift bindings;
3. runs the native output smoke checks;
4. verifies the code signature.

To build without the surrounding checks:

```sh
sh apps/macos/build.sh
```

The result is `target/macos/fineQ.app`. Move it to `/Applications` like any other app.

!!! warning "The app is ad-hoc signed, not notarized"

    `apps/macos/build.sh` signs the bundle with `codesign --sign -`. There is no Developer
    ID signature and no notarization ticket. macOS may refuse the first launch with a
    Gatekeeper warning.

    To open it, right-click the app and choose **Open**, or allow it under
    **System Settings → Privacy & Security**. If the app was downloaded through a browser,
    clearing the quarantine attribute is equivalent:

    ```sh
    xattr -dr com.apple.quarantine /Applications/fineQ.app
    ```

    Only do that for a build you trust.

## Operator essentials

Bindings are remappable per show in the app's settings. These are the macOS defaults:

| Action | Shortcut |
| --- | --- |
| GO | `Space` |
| Panic (fade out) | `Esc` |
| Stop All | `⌘.` |
| Pause All | `[` |
| Resume All | `]` |
| Reset All | `⇧⌘R` |
| Preview selected cue | `V` |
| Audition selected audio | `⌥V` |
| Pause/resume running cue | `P` |
| Start cue | `⌘Return` |
| Stop cue | `⌥⌘.` |
| Edit cue name | `Q` |
| Duplicate cue | `⌘D` |
| Set as Standby | `⌘L` |
| Show Warnings | `⌘B` |
| Enter Show Mode | `⇧⌘]` |

GO is standby-safe and honors the double-GO and key-up settings in Show Settings. The
transport bar turns red when a GO is blocked instead of silently ignoring the press.

## Show files

Shows are saved as `.fineq` folders. Move the entire folder between macOS and Windows.
It contains `show.json` (cues, show settings, and output patches) and an `audio/` folder
with copies of the referenced audio files. Put supplemental files such as controller
configs or show notes in `attachments/`; **Save As** copies that folder too. Use
**File → Save** and **File → Open**, or drag a bundle onto the welcome window.

Audio stays in its original format. Playback needs a decoder for that format, and
hardware-specific output patches may need to be remapped on the destination machine.

## Audio, MIDI and OSC

- Audio playback uses AVFoundation, with per-cue device overrides and an audition device.
- Output destinations come from CoreAudio; packaged shows that reference missing devices
  surface warnings rather than silently falling back.
- OSC input listens on UDP port `53001` by default and is configurable in Show Settings.
- MIDI output uses CoreMIDI destinations; the app publishes a virtual `fineQ Input`
  source for triggers when MIDI input is enabled.

## Related pages

- [User Manual](manual/index.md) and [Settings and shortcuts](manual/settings-and-shortcuts.md) for day-to-day operation.
- [Updates and signing](macos-updates.md) for the in-app updater and release signing keys.
- [Download](releases.md) for release assets and installation notes.
- [Windows build and verify](windows-build.md) and [Windows parity map](windows-parity.md) for the Windows app.
