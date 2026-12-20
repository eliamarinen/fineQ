# Audio, MIDI, and OSC

Audio output setup, MIDI messages and triggers, and OSC remote control.

## Audio outputs and auditioning

Audio cues route to your configured output devices, and you can override the device per
cue on the I/O tab. To rehearse on headphones, pick a separate Audition device under
Show Settings > Audition output (`Audition` tab on Windows). Pressing `⌥V` (`Alt+V` on
Windows) plays the selected Audio cue there without moving the playhead.

If you plug in or unplug an audio interface while fineQ is open, click Refresh Devices
in Show Settings or on the cue's I/O tab. When a show references a disconnected device,
fineQ puts a warning in the Warnings window.

## MIDI

To send MIDI, add a MIDI cue and pick a destination in Settings. fineQ supports Note On
(channel, note, velocity), Note Off (channel, note, velocity), Control Change (channel,
controller, value), Program Change (channel, program), and MIDI Show Control (device ID,
command format, command, cue number).

To receive MIDI triggers on macOS, turn on Enable MIDI input (`fineQ Input`) under Show
Settings > Remote control. fineQ creates a virtual MIDI input port named `fineQ Input`.
Then open a cue's Triggers tab and assign a Note or Control Change message with channel
and number. Note On and CC messages with velocity or value above 0 fire the cue.

!!! note "Session-only switch and Windows status"

    The Enable MIDI input toggle resets each session, so turn it back on after a relaunch.
    Individual cue MIDI triggers save inside your `.fineq` show file. MIDI input isn't
    hooked up on Windows yet — see the [Windows parity map](../windows-parity.md).

## OSC (Open Sound Control)

To send OSC, add a Network cue and enter the host, port, OSC address (default
`/cue/go`), and optional Integer, Float, String, or Boolean arguments. Click Send Message
in the editor to test it.

To receive OSC, turn on Listen for OSC on `127.0.0.1` under Show Settings > Remote
control (`Remote` tab on Windows). The default port is `53001`, and you can change it to
anything between `1024` and `65535`.

!!! note "Local-only listener"

    On both macOS and Windows, fineQ listens on `127.0.0.1` only. It isn't exposed
    directly to your local network.

Built-in OSC addresses:

| Address | Action |
| --- | --- |
| `/go` | Fire GO (honors standby and double-GO protections) |
| `/panic` | Fade out running cues |
| `/stop` or `/workspace/stopAll` | Hard-stop running cues |
| `/pause` or `/workspace/pauseAll` | Pause running cues |
| `/resume` or `/workspace/resumeAll` | Resume paused cues |
| `/reset` or `/workspace/resetAll` | Reset the show |
| `/playhead/next` | Move standby playhead to the next cue |
| `/playhead/previous` | Move standby playhead to the previous cue |
| `/cue/<number>/start` | Start the cue with matching `<number>` |
| `/cue/<number>/stop` | Stop the cue with matching `<number>` |

You can also set a custom OSC trigger address on a cue's Triggers tab. If 2 cues share
the same number, number-addressed OSC commands ignore that number so they don't fire the
wrong cue.
