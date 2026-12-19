# Cue Types & Groups

Every moment in fineQ is a **cue** in your cue list. Select any cue to edit its timing,
behavior, and routing in the **Inspector**.

## The eight cue types

| Cue type | Purpose |
| --- | --- |
| **Audio** | Plays a sound effect, music track, or ambient bed with optional trim, loops, playback rate, fades, and level routing. |
| **Fade** | Smoothly changes the volume level of a target Audio cue over time, with an optional stop-when-done action. |
| **Group** | Organizes child cues together and controls how they run (all at once, sequentially, as a playlist, or at random). |
| **Wait** | Holds for a set duration before triggering whatever follows — useful for spacing timed sequences. |
| **Control** | Sends a transport action (Start, Stop, Pause, Load, Reset, Go To, Arm, Disarm, Devamp, or Target) to another cue. |
| **Network (OSC)** | Sends an OSC message over your network to lighting consoles, mixers, or other show-control software. |
| **MIDI** | Sends a MIDI message (Note On, Note Off, Control Change, Program Change, or MIDI Show Control). |
| **Memo** | A non-firing note or reminder inside the cue list — handy for stage directions or standby reminders. |

## Anatomy of a cue

Every cue shares the same core settings on the **Basics** tab:

- **Number** — an optional label (for example `1`, `2.1`, or `ACT1`) used for navigation
  and remote OSC triggers. Turn on *Auto-number new cues* in Show Settings to assign
  numbers automatically.
- **Name & Notes** — describe what the cue does for yourself or another operator.
- **Target** — points a Fade or Control cue at another cue, or holds an Audio cue's file.
- **Pre-wait** — delay after triggering before the cue's main action starts.
- **Duration** — how long the cue runs.
- **Post-wait** — delay before a continuing cue moves on.
- **Continue mode** — decides what happens automatically when this cue runs:
    - **Do Not Continue:** stop and wait for your next manual **GO**.
    - **Auto-Continue (`↓`):** immediately trigger the next cue after this cue starts
      (honoring post-wait).
    - **Auto-Follow (`↳`):** wait until this cue finishes (plus post-wait), then trigger
      the next cue.
- **Color** — high-contrast booth tag (*None, Red, Orange, Yellow, Green, Cyan, Blue,
  Purple, Pink*) to make important cues stand out at a glance.
- **Flag** — marks a cue visually so you can spot it quickly during tech or show calls.
- **Armed / Disarmed** — disarmed cues are skipped or held back from firing. Turn on
  *Skip if disarmed* when you want sequences to jump right past them.
- **Auto-load** — automatically prepares the cue before it fires.

Press `C` to cycle a selected cue's continue mode, or `F` to toggle its flag.

## Audio cues

Audio cues give you three dedicated Inspector tabs:

- **I/O** — choose the audio patch or override the output device for this cue, and
  refresh detected devices if you plug in an interface mid-rehearsal.
- **Time & Loops** — view the waveform, trim start and end points, enable looping or set
  a play count, adjust playback rate (with optional *preserve pitch*), and add an
  integrated fade.
- **Levels** — adjust master level (dB), pan, and the input-to-output level matrix (with
  quick *silent* and *diagonal* presets), and watch live post-mix output meters.

## Fade cues

Fade cues adjust the level of a targeted Audio cue smoothly over time.

- **Curve** — set duration, choose a fade curve (**Linear**, **Equal Power**,
  **Logarithmic**, or **S-Curve**), and optionally enable **Stop target when done**.
- **Levels** — set the target gain in dB and choose whether it is absolute or **Relative**
  to the cue's current level.

## Group cues & modes

A **Group** cue holds child cues underneath it in the cue list. Choose from five modes on
the **Mode** tab:

| Mode | What happens when the Group fires |
| --- | --- |
| **Timeline** | Runs every armed child together, each after its own pre-wait. |
| **Start first & enter** | Starts the first child, then moves the playhead inside the group for manual **GO**s. |
| **Start first & next** | Starts the first child, then advances the playhead past the group to the next cue. |
| **Playlist** | Plays children one after another in list order until the end. |
| **Random** | Starts each armed child once in random order before repeating. |

### Playlist options

When a Group is set to **Playlist**, the **Playlist** tab lets you configure:

- **Shuffle** — plays children in a shuffled order (you can view the active shuffle order
  right in the Inspector).
- **Loop** — restarts the playlist from the beginning when the last track finishes.
- **Crossfade** — overlap the end of one track into the start of the next with a custom
  crossfade duration and independent fade-out / fade-in curves. fineQ warns you if the
  crossfade is longer than one of the tracks in the playlist.

## Control cues

A **Control** cue lets you automate transport actions inside your cue list. Choose one of
ten actions:

- **Start**, **Stop**, **Pause**, **Load**, **Reset**
- **Go To** — moves the standby playhead to the target cue
- **Arm** / **Disarm** — turns the target cue's armed state on or off
- **Devamp** — exits the current loop iteration of a looping cue and lets it stop cleanly
  when it finishes
- **Target** — assigns a new target or number dynamically

Quick presets for adding Start, Stop, Pause, Load, and Reset cues are bound by default to
`⌥⌘1` through `⌥⌘5`.

## Triggers & second-trigger behavior

Any cue can be triggered beyond the main **GO** button via the **Triggers** tab:

- **Hotkey** — a dedicated keyboard shortcut that fires that cue directly.
- **OSC trigger** — a custom OSC address (for example `/custom/fire`) that starts the cue
  when received on fineQ's listen port.
- **MIDI trigger** — a MIDI Note or Control Change message on a chosen channel.

You can also choose what happens if a cue receives a **second trigger** while it is
already running:

- *Do nothing* (default)
- *Panic* (fade out and stop using the show's panic duration)
- *Stop*
- *Hard stop*
- *Hard stop & restart*
- *Devamp*
- *Play next* / *Play previous* (Playlist Groups only)
