# Settings and shortcuts

Show Settings options and the default macOS keyboard shortcuts.

## Show Settings reference

| Section | Setting | What it does |
| --- | --- | --- |
| Transport | Minimum time between GO | Cooldown window (seconds) for double-GO protection. |
| Transport | Require a key up before re-arming GO | Stops a held GO key from firing repeatedly. |
| Transport | Panic duration | Fade-out length (seconds) for Panic. |
| Transport | Auto-number new cues | Assigns sequential numbers as you add cues. |
| Transport | Enable auto-load for new cues | Turns on auto-load by default for new cues. |
| Transport | Lock playhead to selection | Keeps the standby playhead on the selected row. |
| Remote control | Listen for OSC on 127.0.0.1 | Enables the local OSC listener (default port `53001`). See [Audio, MIDI, and OSC](connections.md). |
| Remote control | Enable MIDI input (fineQ Input) | Publishes the virtual MIDI trigger port for this session. |
| Audition output | Audition device | Output for `⌥V`, or Same as cue output. |
| Audition output | Refresh Devices | Re-scans connected audio outputs. |
| Performance | Show Mode note | Reminds you that Show Mode persists across launches. |
| Privacy | Anonymous reporting | Opt-in crash and error reporting (off by default). See [Privacy and troubleshooting](privacy-and-safety.md). |

## Default keyboard shortcuts (macOS)

You can remap the 35 operator shortcuts under Show Settings > Keyboard. Standard macOS
File, Edit, and Window shortcuts (`⌘N`, `⌘O`, `⌘S`, `⌘Z`, `⌘C`, `⌘V`, `⌘Q`, `⌘W`, `⌘,`)
stay fixed.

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

Open Show Settings > Keyboard, click the shortcut you want to change, and press a new key
or chord. If it's already taken or reserved by macOS, fineQ shows a conflict message and
keeps the old binding. Click Restore Defaults to reset the layout.

Unmodified single-key shortcuts (`Space`, `P`, `F`, etc.) pause while you're typing in
a text field.
