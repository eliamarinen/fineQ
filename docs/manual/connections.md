# Audio, MIDI, and OSC

Audio output setup, MIDI messages and triggers, and OSC remote control.

## Audio outputs and auditioning

- Audio cues route to your configured output devices. Override the device per cue on the
  **I/O** tab.
- In **Show Settings > Audition output**, pick a separate **Audition device** (for
  example, headphones). Pressing `⌥V` plays the selected Audio cue there without moving
  the playhead.
- If you connect or disconnect an audio interface while fineQ is open, click
  **Refresh Devices** in Show Settings or the cue's **I/O** tab.
- If a show references a disconnected device, fineQ shows a warning in **Warnings**.

## MIDI

### Sending MIDI

Add a **MIDI** cue and pick a destination in **Settings**. Supported message types:

- **Note On** (channel, note, velocity)
- **Note Off** (channel, note, velocity)
- **Control Change (CC)** (channel, controller, value)
- **Program Change** (channel, program)
- **MIDI Show Control (MSC)** (device ID, command format, command, cue number)

### Receiving MIDI triggers

Enable **Enable MIDI input (fineQ Input)** in **Show Settings > Remote control**. fineQ
publishes a virtual MIDI input port named **`fineQ Input`**.

On any cue's **Triggers** tab, assign a MIDI Note or Control Change message (channel and
number). Note On and CC messages with velocity or value above 0 fire the cue.

!!! note "Session-only switch"

    *Enable MIDI input* resets each session. Each cue's assigned MIDI trigger is saved in
    your `.fineq` show file.

## OSC (Open Sound Control)

### Sending OSC

Add a **Network** cue and set the host, port, OSC address (default `/cue/go`), and
optional typed arguments:

- Integer
- Float
- String
- Boolean

Click **Send Message** in the editor to test it.

### Receiving OSC

Enable **Listen for OSC on 127.0.0.1** in **Show Settings > Remote control**. Default
port: **`53001`** (configurable from `1024` to `65535`).

!!! note "Local-only listener"

    On macOS, fineQ listens on `127.0.0.1` only. It is not exposed directly to the local
    network.

Built-in OSC addresses:

| Address | Action |
| --- | --- |
| `/go` | Fire GO (honors standby and double-GO protections) |
| `/panic` | Fade out all running cues |
| `/stop` or `/workspace/stopAll` | Hard-stop all running cues |
| `/pause` or `/workspace/pauseAll` | Pause all running cues |
| `/resume` or `/workspace/resumeAll` | Resume all paused cues |
| `/reset` or `/workspace/resetAll` | Reset the show |
| `/playhead/next` | Move standby playhead to the next cue |
| `/playhead/previous` | Move standby playhead to the previous cue |
| `/cue/<number>/start` | Start the cue with matching `<number>` |
| `/cue/<number>/stop` | Stop the cue with matching `<number>` |

You can also set a custom **OSC trigger** address on any cue's **Triggers** tab. If 2 cues
share the same number, number-addressed OSC commands ignore that number to avoid firing
the wrong cue.
