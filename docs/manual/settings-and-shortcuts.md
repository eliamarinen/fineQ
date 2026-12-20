# Settings and shortcuts

Show Settings options and the default macOS and Windows keyboard shortcuts.

## Show Settings reference

| Section | Setting | What it does |
| --- | --- | --- |
| Transport | Minimum time between GO | Cooldown window (seconds) for double-GO protection. |
| Transport | Require a key up before re-arming GO | Stops a held GO key from firing repeatedly. |
| Transport | Panic duration | Fade-out length (seconds) for Panic. |
| Transport | Auto-number new cues | Assigns sequential numbers as you add cues. |
| Transport | Enable auto-load for new cues | Turns on auto-load by default for new cues. |
| Transport | Lock playhead to selection | Keeps the standby playhead on the selected row. |
| Remote control / Remote | Listen for OSC on 127.0.0.1 | Enables the local OSC listener (default port `53001`). See [Audio, MIDI, and OSC](connections.md). |
| Remote control / Remote | Enable MIDI input (fineQ Input) | Publishes the virtual MIDI trigger port for this session (macOS only right now). |
| Audition output / Audition | Audition device | Output for `⌥V` (`Alt+V` on Windows), or Same as cue output. |
| Audition output / Audition | Refresh Devices | Re-scans connected audio outputs. |
| Performance | Show Mode note | Reminds you that Show Mode locks editing during a performance (persisted across launches on macOS). |
| Privacy | Anonymous reporting | Opt-in crash and error reporting (off by default). See [Privacy and troubleshooting](privacy-and-safety.md). |

## Default keyboard shortcuts (QLab 5 layout)

Defaults follow QLab 5's keyboard shortcuts on both macOS (`⌘`/`⌥`/`⇧`) and Windows
(`Ctrl`/`Alt`/`Shift`). You can remap operator shortcuts under Show Settings > Keyboard.
Standard File, Edit, and Window shortcuts (`N`, `O`, `S`, `Z`, `C`, `V`, `Q`, `W`, `,`)
stay fixed.

### Transport

| Action | macOS | Windows |
| --- | --- | --- |
| GO | `Space` | `Space` |
| Panic All (double-tap to hard-stop) | `Esc` | `Esc` |
| Stop All | `⌘.` | `Ctrl+.` |
| Pause All | `[` | `[` |
| Resume All | `]` | `]` |
| Reset All | `⇧⌘R` | `Ctrl+Shift+R` |

### Cue control

| Action | macOS | Windows |
| --- | --- | --- |
| Preview Selected Cue | `V` | `V` |
| Audition GO | `⌥Space` | `Ctrl+Shift+Space` |
| Audition Selected Cue | `⌥V` | `Alt+V` |
| Load Last Selected Cue | `L` | `L` |
| Pause/Resume Running Cue | `P` | `P` |
| Flag Selected Cue | `F` | `F` |
| Cycle Continue Mode | `C` | `C` |
| Panic Selected Cue (double-tap to hard-stop) | `S` | `S` |
| Start Selected Cue | `⌘Return` | `Ctrl+Enter` |
| Pause/Resume Selected Cue | `⌥⌘P` | `Ctrl+Alt+P` |
| Stop Selected Cue | `⌥⌘.` | `Ctrl+Alt+.` |
| Edit Cue Number | `N` | `N` |
| Edit Cue Name | `Q` | `Q` |
| Edit Cue Notes | `O` | `O` |
| Edit Cue Target | `T` | `T` |
| Edit Cue Pre-Wait | `E` | `E` |
| Edit Cue Duration | `D` | `D` |
| Edit Cue Post-Wait | `W` | `W` |
| Duplicate Cue | `⌘D` | `Ctrl+D` |
| Move Cue Up | `⌥⌘↑` | `Ctrl+Alt+↑` |
| Move Cue Down | `⌥⌘↓` | `Ctrl+Alt+↓` |
| Delete Selected Cue(s) | `⌘⌫` | `Delete` / `Ctrl+Backspace` |

### Cue creation

| Action | macOS | Windows |
| --- | --- | --- |
| New Group cue (wraps selected cues) | `⌘0` | `Ctrl+0` |
| New Audio cue | `⌘1` | `Ctrl+1` |
| New Fade cue | `⌘7` | `Ctrl+7` |
| New Network cue | `⌘8` | `Ctrl+8` |
| New MIDI cue | `⌘9` | `Ctrl+9` |

### Standby, groups, and navigation

| Action | macOS | Windows |
| --- | --- | --- |
| Set as Standby | `⌘L` | `Ctrl+L` |
| Reveal Standby | `⇧⌘L` | `Ctrl+Shift+L` |
| Select Cue... | `⌘J` | `Ctrl+J` |
| Move Playhead to Cue... | `⇧⌘J` | `Ctrl+Shift+J` |
| Select Previous / Next Cue | `⌘↑` / `⌘↓` | `Ctrl+↑` / `Ctrl+↓` |
| Move Playhead Previous / Next | `⇧⌘↑` / `⇧⌘↓` | `Ctrl+Shift+↑` / `Ctrl+Shift+↓` |
| Next / Previous Sequence | `=` / `-` | `=` / `-` |
| Previous / Next Inspector Tab | `⌘←` / `⌘→` | `Ctrl+←` / `Ctrl+→` |
| Expand All Group Cues | `>` (`⇧.`) | `>` (`Shift+.`) |
| Collapse All Group Cues | `<` (`⇧,`) | `<` (`Shift+,`) |

### Windows and modes

| Action | macOS | Windows |
| --- | --- | --- |
| Show Warnings... | `⌘B` | `Ctrl+B` |
| Enter Show Mode | `⇧⌘]` | `Ctrl+Shift+]` |
| Exit Show Mode | `⇧⌘[` | `Ctrl+Shift+[` |
| Show / Toggle Inspector | `⌘I` | `Ctrl+I` |

### Add transport cues

| Action | macOS | Windows |
| --- | --- | --- |
| Add Start Cue | `⌥⌘1` | `Ctrl+Alt+1` |
| Add Stop Cue | `⌥⌘2` | `Ctrl+Alt+2` |
| Add Pause Cue | `⌥⌘3` | `Ctrl+Alt+3` |
| Add Load Cue | `⌥⌘4` | `Ctrl+Alt+4` |
| Add Reset Cue | `⌥⌘5` | `Ctrl+Alt+5` |

## Remapping shortcuts

Open Show Settings > Keyboard, click the shortcut you want to change, and press a new key
or chord. If it's already taken or reserved by the OS, fineQ shows a conflict message and
keeps the old binding. Click Restore Defaults to reset the layout.

Unmodified single-key shortcuts (`Space`, `P`, `F`, `Q`, `N`, etc.) pause while you're typing in
a text field.
