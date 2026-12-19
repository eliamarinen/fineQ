# Settings & Shortcuts

Open **Show Settings** from the toolbar or app menu to customize transport safety, remote
control, auditioning, privacy, and keyboard shortcuts.

## Show Settings reference

### Transport

- **Minimum time between GO** — cooldown window (in seconds) for double-GO protection.
- **Require a key up before re-arming GO** — prevents holding down the GO key from firing
  repeatedly.
- **Panic duration** — length (in seconds) of the fade-out when you trigger **Panic**.
- **Auto-number new cues** — automatically assigns sequential cue numbers as you add cues.
- **Enable auto-load for new cues** — turns on auto-load by default for newly created cues.
- **Lock playhead to selection** — keeps the standby playhead aligned with the selected
  cue row.

### Remote control

- **Listen for OSC on 127.0.0.1** and **Listen port** (default `53001`) — see
  [Audio, MIDI & OSC](connections.md).
- **Enable MIDI input (fineQ Input)** — turns on the virtual MIDI trigger input port for
  the current session.

### Audition output

- **Audition device** — pick a dedicated output device for private rehearsal listening
  (`⌥V`), or choose *Same as cue output*.
- **Refresh Devices** — re-scans connected audio outputs.

### Performance

- Displays fineQ's Show Mode persistence reminder: Show Mode is remembered across launches
  so a performance computer always reopens read-only.

### Privacy

- Controls optional anonymous crash and error reporting (off by default). See
  [Privacy & Troubleshooting](privacy-and-safety.md).

## Default keyboard shortcuts (macOS)

Every operator shortcut below can be remapped in **Show Settings → Keyboard**. Standard
macOS File, Edit, and Window shortcuts (such as `⌘N`, `⌘O`, `⌘S`, `⌘Z`, `⌘C`, `⌘V`, `⌘Q`,
`⌘W`, and `⌘,`) stay fixed so they always behave as expected.

### Transport

| Action | Default shortcut |
| --- | --- |
| GO | `Space` |
| Panic (fade out; double-press hard stops) | `Esc` |
| Stop All | `⌘.` |
| Pause All | `[` |
| Resume All | `]` |
| Reset All | `⇧⌘R` |

### Cue control

| Action | Default shortcut |
| --- | --- |
| Preview Selected Cue | `V` |
| Audition Selected Cue | `⌥V` |
| Load Last Selected Cue | `L` |
| Pause/Resume Running Cue | `P` |
| Flag Selected Cue | `F` |
| Cycle Continue Mode | `C` |
| Panic Selected Cue | `S` |
| Start Selected Cue | `⌘Return` |
| Pause/Resume Selected Cue | `⌥⌘P` |
| Stop Selected Cue | `⌥⌘.` |
| Edit Cue Name | `⌥⌘E` |
| Duplicate Cue | `⌘D` |
| Move Cue Up | `⌥⌘↑` |
| Move Cue Down | `⌥⌘↓` |

### Standby and navigation

| Action | Default shortcut |
| --- | --- |
| Set as Standby | `⌘L` |
| Reveal Standby | `⇧⌘L` |
| Select Cue… | `⌘J` |
| Move Playhead to Cue… | `⇧⌘J` |
| Next Sequence | `=` |
| Previous Sequence | `-` |

### Windows and modes

| Action | Default shortcut |
| --- | --- |
| Show Warnings… | `⌘B` |
| Enter Show Mode | `⇧⌘]` |
| Exit Show Mode | `⇧⌘[` |
| Show Inspector | `⌘I` |

### Add transport cues

| Action | Default shortcut |
| --- | --- |
| Add Start Cue | `⌥⌘1` |
| Add Stop Cue | `⌥⌘2` |
| Add Pause Cue | `⌥⌘3` |
| Add Load Cue | `⌥⌘4` |
| Add Reset Cue | `⌥⌘5` |

## Remapping shortcuts

1. Open **Show Settings → Keyboard**.
2. Click the shortcut you want to change and press the new key or key combination.
3. If the key is already assigned to another command or reserved by macOS, fineQ shows a
   clear conflict message and leaves your previous binding untouched.
4. Click **Restore Defaults** at any time to revert to the standard layout.

Unmodified single-key shortcuts (like `Space`, `P`, or `F`) are ignored while you are
typing inside a text field, so renaming cues never accidentally fires your show.
