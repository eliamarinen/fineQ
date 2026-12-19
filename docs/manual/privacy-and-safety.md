# Privacy & Troubleshooting

## Anonymous crash reporting (opt-in)

fineQ can optionally send anonymous crash and error reports to help fix bugs. Reporting is
**off by default** — fineQ never contacts the reporting server unless you explicitly turn
it on in **Show Settings → Privacy**.

### What is never included

Reports never contain:

- Show titles or cue names
- File names, folder paths, or audio contents
- Your user name or URLs
- Free-text error messages

Only basic diagnostics are recorded: app version, OS version, CPU architecture, locale,
cue type (for example `audio` or `fade`), an uppercase error code, uptime, and a
redacted call stack.

### Your privacy controls

In **Show Settings → Privacy** you can:

- **Preview Local Reports…** — inspect the exact redacted JSON queued on your computer.
- **Delete Local Reports** — remove all queued reports immediately.
- **Reset Install ID** — erase your anonymous installation ID and start fresh.
- **Send Now** — retry sending queued reports while consent is enabled.

If an unexpected error happens while you are working, fineQ displays a native error window
with a plain-language summary, **Copy Details**, **Show Logs in Finder**, and (only when
reporting is enabled) **Send Report**. If a previous session closed unexpectedly, a crash
report window appears once on the next launch.

## Show-day checklist

A quick five-minute check before doors open helps keep the whole performance smooth:

- [ ] Open the **Warnings** window (`⌘B`) and clear any missing files, offline devices,
      or playlist crossfade warnings.
- [ ] Confirm your main audio output and (if used) **Audition device** are selected in
      **Show Settings**.
- [ ] If using remote triggers, verify **OSC** (`53001`) or **MIDI input** (`fineQ Input`)
      is enabled.
- [ ] Check your **Panic duration** and **Minimum time between GO** values.
- [ ] Confirm **Esc** fades out cleanly during soundcheck.
- [ ] Save your `.fineq` show file.
- [ ] Enter **Show Mode** (`⇧⌘]`) so editing is locked during the performance.

## Troubleshooting

### macOS says fineQ cannot be opened

Releases are currently ad-hoc signed, not notarized. Right-click **fineQ.app** and choose
**Open**, or allow it in **System Settings → Privacy & Security**.

### The GO button turned red

A red **GO** button means either a **Panic** fade is currently in progress, or a **GO**
press was blocked by double-GO protection. Wait for the cooldown or fade to finish (or
press `Esc` again to hard-stop a panic fade) and try again.

### Holding Space only fires one cue

*Require a key up before re-arming GO* is enabled in **Show Settings → Transport**. Release
`Space` and press it again to fire the next cue.

### No sound plays on an Audio cue

1. Check **Warnings** (`⌘B`) to make sure the audio file is found and the selected output
   device is online.
2. Open the cue's **I/O** tab and click **Refresh Devices**.
3. Check the cue's **Levels** tab to make sure master gain isn't turned down and the level
   matrix routes inputs to active outputs.
4. Make sure the cue is **Armed** and not muted or stopped by another cue.

### Pressing a letter shortcut doesn't work

Make sure your cursor isn't currently inside a text field (like the cue name editor or a
notes box). fineQ pauses single-key shortcuts while typing so you don't trigger a cue by
mistake.

### Updates cannot be installed

In-app updates require fineQ to be in a writable folder such as `/Applications` (not
running from `~/Downloads` or inside a disk image). Move **fineQ.app** to
**Applications** and try **Check for Updates…** again.
