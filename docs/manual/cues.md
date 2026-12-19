# Cue types and groups

Each row in the cue list is a cue. Select a cue to edit its timing, behavior, and routing
in the **Inspector**.

## The 8 cue types

| Cue type | Purpose |
| --- | --- |
| **Audio** | Plays a sound effect, music track, or ambient bed with trim, loops, playback rate, fades, and level routing. |
| **Fade** | Changes the volume of a target Audio cue over time, with an optional stop-when-done setting. |
| **Group** | Holds child cues and controls how they run: together, sequentially, as a playlist, or at random. |
| **Wait** | Holds for a set duration before triggering whatever follows. |
| **Control** | Sends a transport action (Start, Stop, Pause, Load, Reset, Go To, Arm, Disarm, Devamp, or Target) to another cue. |
| **Network (OSC)** | Sends an OSC message over the network to consoles, mixers, or other show software. |
| **MIDI** | Sends Note On, Note Off, Control Change, Program Change, or MIDI Show Control (MSC). |
| **Memo** | A non-firing note row inside the cue list for stage directions or reminders. |

## Basics tab (all cues)

Every cue shares the same core fields:

- **Number:** optional label (for example `1`, `2.1`, or `ACT1`) used for navigation and
  OSC triggers. Enable *Auto-number new cues* in Show Settings to assign numbers
  automatically.
- **Name and Notes:** label and notes for the cue.
- **Target:** points a Fade or Control cue at another cue, or holds an Audio cue's file.
- **Pre-wait:** delay after triggering before the cue action starts.
- **Duration:** how long the cue runs.
- **Post-wait:** delay before a continuing cue moves on.
- **Continue mode:** what happens automatically when the cue runs:
    - **Do Not Continue:** stop and wait for the next manual **GO**.
    - **Auto-Continue (`↓`):** trigger the next cue after this cue starts (after post-wait).
    - **Auto-Follow (`↳`):** wait until this cue finishes (plus post-wait), then trigger
      the next cue.
- **Color:** high-contrast tag (*None, Red, Orange, Yellow, Green, Cyan, Blue, Purple,
  Pink*).
- **Flag:** visual marker on the cue row.
- **Armed / Disarmed:** disarmed cues do not fire. Enable *Skip if disarmed* to jump past
  them in sequences.
- **Auto-load:** prepares the cue before it fires.

Press `C` to cycle a selected cue's continue mode, or `F` to toggle its flag.

## Audio cues

Audio cues add 3 Inspector tabs:

- **I/O:** pick the audio patch or override the output device for this cue, and refresh
  connected devices.
- **Time & Loops:** waveform trim (start/end), loop or play count, playback rate (with
  optional *preserve pitch*), and integrated fade.
- **Levels:** master level (dB), pan, input-to-output level matrix (with *silent* and
  *diagonal* presets), and live post-mix output meters.

## Fade cues

Fade cues change the level of a targeted Audio cue over time.

- **Curve:** duration, curve (**Linear**, **Equal Power**, **Logarithmic**, or
  **S-Curve**), and optional **Stop target when done**.
- **Levels:** target gain in dB, either absolute or **Relative** to the cue's current
  level.

## Group cues and modes

A **Group** cue contains child cues. Pick one of 5 modes on the **Mode** tab:

| Mode | What happens when the Group fires |
| --- | --- |
| **Timeline** | Runs every armed child together, each after its own pre-wait. |
| **Start first & enter** | Starts the first child, then moves the playhead inside the group for manual **GO**s. |
| **Start first & next** | Starts the first child, then advances the playhead past the group to the next cue. |
| **Playlist** | Plays children one after another in list order until the end. |
| **Random** | Starts each armed child once in random order before repeating. |

### Playlist options

When a Group is set to **Playlist**, the **Playlist** tab adds:

- **Shuffle:** plays children in shuffled order. The active shuffle order is shown in the
  Inspector.
- **Loop:** restarts from the beginning after the last track finishes.
- **Crossfade:** overlaps the end of one track with the start of the next using a set
  crossfade duration and separate fade-out and fade-in curves. fineQ warns if the
  crossfade is longer than any child track.

## Control cues

Control cues run transport actions inside the cue list. There are 10 actions:

- **Start**, **Stop**, **Pause**, **Load**, **Reset**
- **Go To:** moves the standby playhead to the target cue
- **Arm / Disarm:** turns the target cue's armed state on or off
- **Devamp:** leaves the current loop iteration of a looping cue and stops when it finishes
- **Target:** assigns a target or number dynamically

Shortcuts `⌥⌘1` through `⌥⌘5` add Start, Stop, Pause, Load, and Reset cues directly.

## Triggers and second-trigger behavior

On the **Triggers** tab, any cue can also fire from:

- **Hotkey:** a dedicated key or chord that fires that cue directly.
- **OSC trigger:** a custom OSC address (for example `/custom/fire`) received on fineQ's
  listen port.
- **MIDI trigger:** a MIDI Note or Control Change message on a chosen channel.

Set what happens if a cue receives a **second trigger** while it is already running:

- *Do nothing* (default)
- *Panic* (fade out using the show's panic duration)
- *Stop*
- *Hard stop*
- *Hard stop & restart*
- *Devamp*
- *Play next* / *Play previous* (Playlist Groups only)
