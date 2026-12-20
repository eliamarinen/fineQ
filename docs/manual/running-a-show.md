# Running a show

How the transport bar, standby playhead, Panic, and Show Mode work during rehearsal and
performance.

## Transport bar and standby playhead

The standby playhead points to the cue that'll fire next when you press GO (`Space`).

| GO button color | Meaning |
| --- | --- |
| Green | Standby cue is armed and ready. |
| Orange | Standby cue has a warning or is broken (missing audio, etc.). |
| Red | GO is blocked by double-GO protection, or a panic fade is running. |
| Gray | Nothing is on standby. |

Press `⌘L` (`Ctrl+L`) to set the selected cue as standby, or `⇧⌘L` (`Ctrl+Shift+L`) to
scroll to it. Use `=` and `-` to jump between cue sequences. `⌘J` (`Ctrl+J`) selects a
cue by number, and `⇧⌘J` (`Ctrl+Shift+J`) moves the playhead to a cue by number.

## Double-GO protection

Show Settings includes 2 safeguards against accidental double triggers. Minimum time
between GO ignores a second press inside your cooldown window and turns the GO button
red so you know it was blocked. Require a key up before re-arming GO stops a held
`Space` bar from firing repeatedly; release the key before pressing again. Both apply
to the GO button, `Space`, and remote OSC `/go`.

## Stopping and Panic

| Action | macOS | Windows | Effect |
| --- | --- | --- | --- |
| Panic | `Esc` | `Esc` | Fades out running cues over the show's Panic duration. Press `Esc` again to hard-stop right away. |
| Panic selected cue | `S` | `S` | Fades out only the selected cue. |
| Stop All | `⌘.` | `Ctrl+.` | Hard-stops running cues immediately. |
| Pause All | `[` | `[` | Pauses running cues. |
| Resume All | `]` | `]` | Resumes paused cues. |
| Reset All | `⇧⌘R` | `Ctrl+Shift+R` | Hard-stops cues and resets to the start of the show. |

For a single cue, press `P` to pause or resume the running cue, `⌘Return`
(`Ctrl+Enter`) to start the selected cue, `⌥⌘P` (`Ctrl+Alt+P`) to pause or resume it,
and `⌥⌘.` (`Ctrl+Alt+.`) to stop it.

## Preview and Audition

Preview (`V`) starts the selected cue right away. It skips the cue's pre-wait and
continuation chain. Audition (`⌥V` on macOS, `Alt+V` on Windows) plays an Audio cue on
your audition output device (such as headphones) without moving the standby playhead.
Set the device in [Settings and shortcuts](settings-and-shortcuts.md).

## Active Cues

When cues are running, click the running-cue counter to open Active Cues. It lists each
running cue's progress with pause, resume, and stop buttons on every row.

## Warnings

Press `⌘B` (`Ctrl+B`) or click the warnings indicator to open the Warnings window. It
catches Audio cues with missing or unassigned files, Groups with a broken child cue,
offline audio output devices, and Playlist crossfades longer than a child track.

## Show Mode

Press `⇧⌘]` (`Ctrl+Shift+]`) to turn on Show Mode before doors open. Editing controls
lock read-only and cue deletion is disabled. Exit with `⇧⌘[` (`Ctrl+Shift+[`). On
macOS, fineQ remembers Show Mode across launches so a show Mac reopens locked; on
Windows, relaunching returns to Edit Mode.
