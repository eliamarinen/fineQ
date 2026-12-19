# Settings and shortcuts

Show Settings options and the default macOS keyboard shortcuts.

## Show Settings reference

### Transport

- **Minimum time between GO:** cooldown (seconds) for double-GO protection.
- **Require a key up before re-arming GO:** stops a held GO key from firing repeatedly.
- **Panic duration:** fade-out length (seconds) for **Panic**.
- **Auto-number new cues:** assigns sequential numbers as you add cues.
- **Enable auto-load for new cues:** turns on auto-load by default for new cues.
- **Lock playhead to selection:** keeps the standby playhead on the selected row.

### Remote control

- **Listen for OSC on 127.0.0.1** and **Listen port** (default `53001`). See
  [Audio, MIDI, and OSC](connections.md).
- **Enable MIDI input (fineQ Input):** turns on the virtual MIDI trigger input port for
  the current session.

### Audition output

- **Audition device:** pick a dedicated output for `⌥V`, or choose *Same as cue output*.
- **Refresh Devices:** re-scans connected audio outputs.

### Performance

- Reminder that Show Mode is remembered across launches so a show machine reopens locked.

### Privacy

- Controls opt-in anonymous crash and error reporting (off by default). See
  [Privacy and troubleshooting](privacy-and-safety.md).

## Default keyboard shortcuts (macOS)

All 35 operator shortcuts can be remapped in **Show Settings > Keyboard**. Standard
macOS File, Edit, and Window shortcuts (`⌘N`, `⌘O`, `⌘S`, `⌘Z`, `⌘C`, `⌘V`, `⌘Q`, `⌘W`,
`⌘,`) stay fixed.

### Transport

| Action | Default shortcut |
| --- | --- |
| GO | `Space` |
| Panic (fade out; press twice to hard-stop) | `Esc` |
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
| Select Cue... | `⌘J` |
| Move Playhead to Cue... | `⇧⌘J` |
| Next Sequence | `=` |
| Previous Sequence | `-` |

### Windows and modes

| Action | Default shortcut |
| --- | --- |
| Show Warnings... | `⌘B` |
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

1. Open **Show Settings > Keyboard**.
2. Click the shortcut you want to change and press the new key or chord.
3. If the key is taken or reserved by macOS, fineQ displays a conflict message and keeps
   the old binding.
4. Click **Restore Defaults** to revert.

Unmodified single-key shortcuts (`Space`, `P`, `F`, etc.) are disabled while typing in a
text field.
