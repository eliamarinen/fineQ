# Privacy and troubleshooting

## Anonymous crash reporting (opt-in)

Crash and error reporting is **off by default**. fineQ never contacts the reporting server
unless you turn it on in **Show Settings > Privacy**.

### What is never included

- Show titles or cue names
- File names, folder paths, or audio contents
- Your user name or URLs
- Free-text error messages

Reports only contain: app version, OS version, CPU architecture, locale, cue type (for
example `audio` or `fade`), an uppercase error code, uptime, and a redacted call stack.

### Controls

In **Show Settings > Privacy**:

- **Preview Local Reports...:** inspect the redacted JSON queued on your computer.
- **Delete Local Reports:** delete all queued reports.
- **Reset Install ID:** erase your anonymous install ID and start over.
- **Send Now:** retry sending queued reports while consent is on.

When a nonfatal error occurs, fineQ opens an error window with a short summary,
**Copy Details**, **Show Logs in Finder**, and **Send Report** (only when reporting is
on). If a previous run crashed, a crash report window appears once on the next launch.

## Show-day checklist

- [ ] Open **Warnings** (`⌘B`) and clear missing files, offline devices, and crossfade
      warnings.
- [ ] Check the main audio output and **Audition device** in **Show Settings**.
- [ ] If using remote triggers, confirm **OSC** (`53001`) or **MIDI input**
      (`fineQ Input`) is enabled.
- [ ] Check **Panic duration** and **Minimum time between GO**.
- [ ] Test **Esc** fade-out during soundcheck.
- [ ] Save your `.fineq` file.
- [ ] Turn on **Show Mode** (`⇧⌘]`) before doors open.

## Troubleshooting

### macOS says fineQ cannot be opened

Builds are ad-hoc signed, not notarized. Right-click **fineQ.app** and choose **Open**,
or allow it under **System Settings > Privacy & Security**.

### The GO button turned red

Either a **Panic** fade is running, or double-GO protection blocked a press. Wait for the
cooldown or fade to finish (or press `Esc` again to hard-stop), then try again.

### Holding Space only fires one cue

*Require a key up before re-arming GO* is turned on in **Show Settings > Transport**.
Release `Space` before pressing it again.

### An Audio cue makes no sound

1. Open **Warnings** (`⌘B`) and check that the file exists and the output device is online.
2. Open the cue's **I/O** tab and click **Refresh Devices**.
3. Open **Levels** and check master gain and the level matrix routing.
4. Check that the cue is **Armed**.

### A single-key shortcut does nothing

Check that focus is not inside a text field (cue name, notes, etc.). Single-key shortcuts
pause while typing.

### Updates will not install

In-app updates need a writable install folder such as `/Applications` (not `~/Downloads`
or a disk image). Move **fineQ.app** to **Applications** and run **Check for Updates...**
again.
