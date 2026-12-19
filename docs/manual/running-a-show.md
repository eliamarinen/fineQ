# Running a Show

fineQ is built around one clear idea: **keep the booth calm**. The cue list, standby
playhead, and transport bar make it obvious what will happen next and protect you from
accidental double triggers.

## The transport bar & standby playhead

The **standby playhead** points to the cue that will fire the next time you press **GO**
(`Space`).

- The **GO** button reflects the state of your standby cue:
    - **Green** — standby cue is armed and ready.
    - **Orange** — standby cue has a warning or is broken (for example, a missing audio file).
    - **Red** — **GO** is temporarily blocked by double-GO protection, or a panic fade is
      currently in progress.
    - **Gray** — idle (nothing on standby).
- Press `⌘L` to set the selected cue as standby, or `⇧⌘L` to scroll straight to the
  current standby cue.
- Use `=` and `-` to jump to the next or previous cue sequence.
- Use `⌘J` to select a cue by number, or `⇧⌘J` to move the playhead to a cue by number.

## Safe GO protections

Show Settings includes two safeguards designed to prevent accidental double-fires during
live performance:

1. **Minimum time between GO (double-GO protection):** ignores another **GO** press inside
   your chosen cooldown window. The transport bar turns red so you know the press was
   intentionally blocked rather than missed.
2. **Require a key up before re-arming GO:** holding down `Space` only fires **GO** once;
   you must release the key before the next **GO** can fire.

These guards apply to the **GO** button, the `Space` shortcut, and remote OSC `/go`
triggers.

## Stopping and Panic

| Action | Default shortcut | What it does |
| --- | --- | --- |
| **Panic** | `Esc` | Smoothly fades out all running cues over the show's *Panic duration*. Press `Esc` a second time to **hard stop immediately**. |
| **Panic selected cue** | `S` | Fades out only the currently selected cue. |
| **Stop All** | `⌘.` | Immediately hard-stops every running cue. |
| **Pause All** | `[` | Pauses all running cues. |
| **Resume All** | `]` | Resumes paused cues. |
| **Reset All** | `⇧⌘R` | Hard-stops everything and resets/loads the start of the show. |

For an individual cue, use `P` to pause/resume the running cue, `⌘Return` to start the
selected cue, `⌥⌘P` to pause/resume it, or `⌥⌘.` to stop it.

## Preview vs. Audition

During tech rehearsals you often need to hear a cue without disrupting the show flow:

- **Preview (`V`)** — starts the selected cue immediately, skipping its pre-wait and
  continuation chain.
- **Audition (`⌥V`)** — plays an Audio cue on your chosen **Audition output device**
  (such as booth headphones) without moving the standby playhead. Set the audition device
  in [Settings & Shortcuts](settings-and-shortcuts.md).

## Active Cues

When cues are running, the running-cue indicator opens the **Active Cues** popover. From
there you can see every active cue's progress and pause, resume, or stop individual cues
without hunting through a long list.

## Warnings

Before doors open, press `⌘B` (or click the warnings indicator) to open the **Warnings**
window. fineQ surfaces issues such as:

- Audio cues with missing or unassigned files
- Groups containing a broken child cue
- Offline or missing audio output devices
- Playlist crossfades longer than one of their child tracks

## Show Mode

When your cue list is ready for performance, enter **Show Mode** (`⇧⌘]`):

- Editing controls are locked read-only so a stray click or key press cannot alter timings,
  levels, names, or targets.
- Deleting cues is blocked while in Show Mode.
- Show Mode is **remembered across launches**, so a dedicated show machine reopens safely
  locked.

To make edits again after the show, exit Show Mode with `⇧⌘[`.
