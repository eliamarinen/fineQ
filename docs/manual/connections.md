# Audio, MIDI & OSC

fineQ plays audio through your computer's sound devices and connects to lighting, audio,
and show-control rigs using MIDI and OSC.

## Audio outputs & auditioning

- Audio cues route to your configured output devices, and you can override the output
  device per cue on the **I/O** tab.
- In **Show Settings → Audition output**, you can pick a separate **Audition device**
  (for example, a pair of headphones on your interface). Pressing `⌥V` plays the selected
  Audio cue there without moving the playhead.
- If you plug in or unplug an audio interface while fineQ is open, click
  **Refresh Devices** in Show Settings or the cue's I/O tab.
- When a show references an audio device that is not connected, fineQ reports a warning
  instead of silently routing audio somewhere unexpected.

## MIDI

### Sending MIDI (MIDI cues)

Add a **MIDI** cue and pick a destination in the **Settings** tab. Supported message types
are:

- **Note On** (channel, note, velocity)
- **Note Off** (channel, note, velocity)
- **Control Change (CC)** (channel, controller, value)
- **Program Change** (channel, program)
- **MIDI Show Control (MSC)** (device ID, command format, command, cue number)

### Receiving MIDI triggers

Turn on **Enable MIDI input (fineQ Input)** in **Show Settings → Remote control**. fineQ
exposes a virtual MIDI input port named **`fineQ Input`** that other MIDI apps and
controllers can send to.

Then open any cue's **Triggers** tab to assign a MIDI Note or Control Change message (with
channel and number). Note On and CC messages with velocity/value above 0 fire the cue.

!!! note "Session-only switch"

    The *Enable MIDI input* toggle is session-only, while each cue's assigned MIDI trigger
    is saved inside your `.fineq` show file.

## OSC (Open Sound Control)

### Sending OSC (Network cues)

Add a **Network** cue and configure the destination host, port, OSC address (default
`/cue/go`), and optional typed arguments:

- Integer
- Float
- String
- Boolean

Click **Send Message** in the cue editor to test your message right away.

### Receiving OSC (remote control)

Enable **Listen for OSC on 127.0.0.1** in **Show Settings → Remote control**. By default
fineQ listens on port **`53001`** (configurable to any port between `1024` and `65535`).

!!! note "Local-only listener"

    On macOS, fineQ listens on `127.0.0.1` (this Mac only) and does not expose the OSC
    listener directly to the wider network.

Supported built-in OSC addresses:

| Address | Action |
| --- | --- |
| `/go` | Fire GO (honors standby and double-GO protections) |
| `/panic` | Fade out all running cues |
| `/stop` or `/workspace/stopAll` | Hard-stop all running cues |
| `/pause` or `/workspace/pauseAll` | Pause all running cues |
| `/resume` or `/workspace/resumeAll` | Resume all paused cues |
| `/reset` or `/workspace/resetAll` | Reset the show |
| `/playhead/next` | Move the standby playhead to the next cue |
| `/playhead/previous` | Move the standby playhead to the previous cue |
| `/cue/<number>/start` | Start the cue with matching `<number>` |
| `/cue/<number>/stop` | Stop the cue with matching `<number>` |

You can also assign a custom **OSC trigger** address on any cue's **Triggers** tab. If a
cue number is duplicated across two cues, number-addressed OSC commands ignore it so they
never fire the wrong cue.
