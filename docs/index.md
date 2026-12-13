# fineQ

fineQ is a native macOS show-control application inspired by QLab. Cue modeling,
transport, persistence, audio, OSC and MIDI live in a Rust core, and the macOS interface
is SwiftUI generated through UniFFI bindings. A native Windows WinUI 3 frontend is being
built against the same core.

!!! warning "On a Mac, QLab is still the safer choice"

    fineQ is an independent project, not a QLab replacement. If you are running a show on
    macOS today, use [QLab](https://qlab.app/); it is more stable and better supported.

## Current status

- Native macOS app targeting macOS 13 and later.
- Cue types: Audio, Fade, Group, Wait, Control, Network/OSC, MIDI and Memo.
- Transport: GO, Start, Stop, Pause/Resume, Panic, Reset, Load, GoTo, Arm/Disarm,
  Target and Devamp.
- Batch audio import, playlist groups, fades, triggers, remappable keyboard shortcuts and
  portable `.fineq` show bundles.
- Real audio playback through AVFoundation, CoreMIDI input/output and UDP OSC.
- Windows frontend: a native WinUI 3 app in `FineQ.WinUI/` (.NET 10, unpackaged, Velopack
  installer), still being ported from the frozen WPF reference and **not yet published**.
  See the [parity map](windows-parity.md) for an honest status.

## What fineQ does

| Area | Behavior |
| --- | --- |
| Cue list | Numbered cues, groups, standby playhead, colors, flags and warnings. |
| Transport | Standby-safe GO, double-GO protection, panic, reset and per-cue control. |
| Audio | Playback, fades, loops, trim points, rate, pan and level routing. |
| Control | Start, stop, pause, load, reset, goto, arm, target and devamp cues. |
| Network | UDP OSC output with typed arguments; OSC input on the show port. |
| MIDI | Note, CC, program and show-control messages, plus MIDI input triggers. |
| Shows | Portable `.fineq` bundles with a shared Rust model and undo history. |

## Build from source

The macOS app is built and verified with one script:

```sh
git clone https://github.com/eliamarinen/fineQ.git
cd fineQ
sh apps/macos/verify.sh
```

That command runs the Rust tests, builds and ad-hoc signs `target/macos/fineQ.app`, runs
the native output smoke checks and verifies the signature. Requirements and Gatekeeper
notes are on the [macOS page](macos.md).

Windows prerequisites and the current build state are in
[Build and verify](windows-build.md).

## Documentation

| Page | Contents |
| --- | --- |
| [macOS](macos.md) | Requirements, build, verification and operator essentials. |
| [Build and verify](windows-build.md) | Windows prerequisites, build scripts and startup composition. |
| [Parity map](windows-parity.md) | What is implemented, planned or blocked in the Windows frontend. |
| [Download](releases.md) | Release assets and installation notes. |

## License

fineQ is released under the [Business Source License 1.1](https://github.com/eliamarinen/fineQ/blob/main/LICENSE)
with an Additional Use Grant: any individual may use, copy, modify and redistribute it for
**personal, non-commercial purposes** at no charge. Commercial use, organizational or
internal business use, client work, and distribution as part of a product or service
require a separate commercial license; contact the author via
[github.com/eliamarinen](https://github.com/eliamarinen).

Each version converts to the [MIT](https://github.com/eliamarinen/fineQ/blob/main/LICENSE-MIT)
or [Apache-2.0](https://github.com/eliamarinen/fineQ/blob/main/LICENSE-APACHE) license on
its Change Date. For the current version that date is **2030-12-13**.
