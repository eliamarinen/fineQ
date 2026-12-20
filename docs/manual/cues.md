# Cue types and groups

Each row in the cue list is a cue. Select one to edit its timing, behavior, and routing
in the Inspector.

## The 8 cue types

| Cue type | What it does |
| --- | --- |
| Audio | Plays sound effects, music, or ambient beds with trim, loops, rate, fades, and level routing. |
| Fade | Changes the volume of a target Audio cue over time. Can stop the target when done. |
| Group | Holds child cues and runs them together, sequentially, as a playlist, or at random. |
| Wait | Holds for a set duration before triggering whatever follows. |
| Control | Runs a transport action (Start, Stop, Pause, Load, Reset, Go To, Arm, Disarm, Devamp, or Target) on another cue. |
| Network (OSC) | Sends an OSC message over the network to consoles, mixers, or other show software. |
| MIDI | Sends Note On, Note Off, Control Change, Program Change, or MIDI Show Control (MSC). |
| Memo | Non-firing note row inside the cue list for stage directions or reminders. |

## Basics tab

Every cue shares the same fields on the Basics tab.

| Field | Notes |
| --- | --- |
| Number | Optional label (such as `1`, `2.1`, or `ACT1`) used for navigation and OSC triggers. Turn on Auto-number new cues in Show Settings to assign them as you add cues. |
| Name and Notes | Display name and free-form notes for the cue. |
| Target | Points a Fade or Control cue at another cue, or holds an Audio cue's file. |
| Pre-wait | Delay after triggering before the cue action starts. |
| Duration | How long the cue runs. |
| Post-wait | Delay before a continuing cue moves on. |
| Continue mode | Do Not Continue stops and waits for GO. Auto-Continue (`↓`) fires the next cue after this one starts (plus post-wait). Auto-Follow (`↳`) waits until this cue finishes (plus post-wait), then fires the next cue. |
| Color | Tag color (`None`, `Red`, `Orange`, `Yellow`, `Green`, `Cyan`, `Blue`, `Purple`, `Pink`). |
| Flag | Visual marker on the cue row. Press `F` to toggle it. |
| Armed / Disarmed | Disarmed cues don't fire. Enable Skip if disarmed to jump past them in sequences. |
| Auto-load | Prepares the cue before it fires. |

Press `C` to cycle a selected cue's continue mode.

## Audio cues

Audio cues add 3 Inspector tabs. I/O picks the audio patch or overrides the output
device for that cue, and includes a refresh button for newly connected interfaces. Time
& Loops holds the waveform trim (start and end), loop or play count, playback rate (with
optional preserve pitch), and integrated fade. Levels has master gain (dB), pan, the
input-to-output matrix (with silent and diagonal presets), and post-mix output meters.

## Fade cues

Fade cues change the level of a targeted Audio cue over time. The Curve tab sets
duration, curve shape (Linear, Equal Power, Logarithmic, or S-Curve), and whether to
stop the target when done. The Levels tab sets the target gain in dB, either absolute
or relative to the cue's current level.

## Group cues and modes

A Group cue holds child cues underneath it. Pick one of 5 modes on the Mode tab.

| Mode | Behavior when the Group fires |
| --- | --- |
| Timeline | Runs armed children together, each after its own pre-wait. |
| Start first & enter | Starts the first child, then moves the playhead inside the group for manual GO presses. |
| Start first & next | Starts the first child, then moves the playhead past the group. |
| Playlist | Plays children one after another in list order until the end. |
| Random | Starts each armed child once in random order before repeating. |

Playlist groups get an extra Playlist tab. Shuffle plays children in random order and
displays the active queue. Loop restarts after the last track finishes. Crossfade
overlaps consecutive tracks using your duration and separate fade-out and fade-in
curves. If the crossfade is longer than a child track, fineQ shows a warning.

## Control cues

Control cues automate transport actions inside the cue list. Pick from 10 actions:
Start, Stop, Pause, Load, Reset, Go To (moves the standby playhead), Arm, Disarm,
Devamp (exits a looping cue's current iteration and stops when it finishes), and Target
(assigns a target or number).

Shortcuts `⌥⌘1` through `⌥⌘5` (`Ctrl+Alt+1` through `Ctrl+Alt+5` on Windows) add
Start, Stop, Pause, Load, and Reset cues right away.

## Triggers and second-trigger behavior

Any cue can fire outside the main GO button from the Triggers tab. You can assign a
dedicated hotkey, a custom OSC trigger address (such as `/custom/fire`), or a MIDI Note
or Control Change trigger on a chosen channel.

If a cue gets triggered again while it's already running, its second-trigger setting
decides what happens. Options are Do nothing (default), Panic, Stop, Hard stop, Hard stop
& restart, and Devamp. Playlist groups also offer Play next and Play previous.
