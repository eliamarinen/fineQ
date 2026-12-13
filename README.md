![banner](https://i.postimg.cc/43xBCJzy/shot-1x-(1).png)

# fineQ

fineQ is a native macOS show-control application inspired by QLab. It has a Rust core for cue modeling, transport, persistence, audio, OSC, and MIDI, with a native SwiftUI interface generated through UniFFI bindings.

> [!IMPORTANT]
> If you are using a Mac, please use [Qlab](https://qlab.app/), it is more stable and reliable on Macs.

## Current status

- Native macOS app targeting macOS 13.
- Cue types: Audio, Fade, Group, Wait, Control, Network/OSC, MIDI, and Memo.
- Transport: GO, Start, Stop, Pause/Resume, Panic, Reset, Load, GoTo, Arm/Disarm, Target, and Devamp.
- Batch audio import, playlist groups, fades, triggers, remappable keyboard shortcuts, and portable `.fineq` show bundles.
- Real audio playback through AVFoundation, CoreMIDI output/input, and UDP OSC.

## Repository layout

- `crates/fineq-model` — cue model, show structure, bundle serialization.
- `crates/fineq-engine` — transport, playhead, timing, history, groups, panic.
- `crates/fineq-audio` — audio backend interfaces and DSP helpers.
- `crates/fineq-io` — OSC/MIDI codecs and transports.
- `crates/fineq-ffi` — UniFFI surface consumed by native frontends.
- `apps/macos` — SwiftUI app, native output/input, build and verification scripts.

## Build and verify (macOS)

```sh
sh apps/macos/verify.sh
```

This runs the Rust test suite, builds and signs `target/macos/fineQ.app`, runs native output smoke checks, and verifies the signature.

## Windows frontend

The Windows frontend is being developed as a native C# application against the same `fineq-ffi` UniFFI bindings. See later commits and issues for progress.

## License

fineQ is released under the [Business Source License 1.1](LICENSE) with an Additional Use Grant: any individual may use, copy, modify, and redistribute it for **personal, non-commercial purposes** at no charge. Commercial use, organizational or internal business use, client work, and distribution as part of a product or service require a separate commercial license — contact the author via [github.com/eliamarinen](https://github.com/eliamarinen).

Each version converts to the [MIT](LICENSE-MIT) or [Apache-2.0](LICENSE-APACHE) license on its Change Date. For the current version that date is **2030-12-13**.
