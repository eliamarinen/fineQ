# Running a show

How the transport bar, standby playhead, Panic, and Show Mode work during rehearsal and performance.

## Transport bar and standby playhead

The **standby playhead** marks the cue that fires next when you press **GO** (`Space`).

The **GO** button color reflects standby state:

- **Green:** standby cue is armed and ready.
- **Orange:** standby cue has a warning or is broken (for example, missing audio).
- **Red:** **GO** is blocked by double-GO protection, or a panic fade is running.
- **Gray:** nothing is on standby.

Navigation shortcuts:

- `⌘L`: set the selected cue as standby.
- `⇧⌘L`: scroll to the current standby cue.
- `=` / `-`: jump to the next or previous cue sequence.
- `⌘J`: select a cue by number.
- `⇧⌘J`: move the playhead to a cue by number.

## Double-GO protection

Show Settings has 2 safeguards against accidental double triggers:

1. **Minimum time between GO:** ignores another **GO** press inside the cooldown window.
   The transport bar turns red to show the press was blocked.
2. **Require a key up before re-arming GO:** holding `Space` fires **GO** once. Release
   the key before pressing again.

Both apply to the **GO** button, `Space`, and remote OSC `/go`.

## Stopping and Panic

| Action | Default shortcut | Effect |
| --- | --- | --- |
| **Panic** | `Esc` | Fades out all running cues over the show's *Panic duration*. Press `Esc` again to hard-stop immediately. |
| **Panic selected cue** | `S` | Fades out only the selected cue. |
| **Stop All** | `⌘.` | Hard-stops all running cues. |
| **Pause All** | `[` | Pauses all running cues. |
| **Resume All** | `]` | Resumes paused cues. |
| **Reset All** | `⇧⌘R` | Hard-stops all cues and resets to the start of the show. |

Per-cue controls: `P` pauses or resumes the running cue, `⌘Return` starts the selected
cue, `⌥⌘P` pauses or resumes it, and `⌥⌘.` stops it.

## Preview and Audition

- **Preview (`V`):** starts the selected cue immediately, skipping its pre-wait and
  continuation chain.
- **Audition (`⌥V`):** plays an Audio cue on your **Audition output device** (such as
  headphones) without moving the standby playhead. Pick the device in
  [Settings and shortcuts](settings-and-shortcuts.md).

## Active Cues

When cues are running, click the running-cue counter to open **Active Cues**. It lists
every active cue's progress with pause, resume, and stop buttons for each row.

## Warnings

Press `⌘B` (or click the warnings indicator) to open the **Warnings** window. It flags:

- Audio cues with missing or unassigned files
- Groups containing a broken child cue
- Offline or missing audio output devices
- Playlist crossfades longer than a child track

## Show Mode

Press `⇧⌘]` to enter **Show Mode** before a performance:

- Editing controls lock read-only.
- Deleting cues is disabled.
- The lock state is remembered across launches, so a show computer reopens locked.

Press `⇧⌘[` to exit Show Mode.
