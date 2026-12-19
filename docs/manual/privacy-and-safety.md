# Privacy and troubleshooting

## Anonymous crash reporting (opt-in)

Crash and error reporting is off by default. fineQ won't contact the reporting server
unless you turn it on in Show Settings > Privacy.

Reports leave out show titles, cue names, file names, folder paths, audio contents, your
user name, URLs, and free-text error messages. They only include app version, OS
version, CPU architecture, locale, cue type (such as `audio` or `fade`), an uppercase
error code, uptime, and a redacted call stack.

| Control | What it does |
| --- | --- |
| Preview Local Reports... | Shows the redacted JSON queued on your computer. |
| Delete Local Reports | Removes queued reports. |
| Reset Install ID | Erases your anonymous install ID and starts over. |
| Send Now | Retries queued uploads while consent is on. |

When a nonfatal error hits, fineQ opens an error window with a short summary, Copy
Details, Show Logs in Finder, and (when reporting is on) Send Report. If a previous run
crashed, a crash report window shows once on the next launch.

## Show-day checklist

- [ ] Open Warnings (`⌘B`) and clear missing files, offline devices, and crossfade
      warnings.
- [ ] Check the main audio output and Audition device in Show Settings.
- [ ] Confirm OSC (`53001`) or MIDI input (`fineQ Input`) is enabled if you use remote
      triggers.
- [ ] Check Panic duration and Minimum time between GO.
- [ ] Test `Esc` fade-out during soundcheck.
- [ ] Save your `.fineq` file.
- [ ] Turn on Show Mode (`⇧⌘]`) before doors open.

## Troubleshooting

### macOS says fineQ can't be opened

Builds are ad-hoc signed, not notarized. Right-click fineQ.app and choose Open, or allow
it under System Settings > Privacy & Security.

### The GO button turned red

Either a Panic fade is running, or double-GO protection blocked a press. Wait for it to
finish (or press `Esc` again to hard-stop), then try again.

### Holding Space only fires one cue

Require a key up before re-arming GO is turned on under Show Settings > Transport.
Release `Space` before pressing it again.

### An Audio cue makes no sound

Open Warnings (`⌘B`) and confirm the file exists and the output device is online. If you
plugged in a new interface, click Refresh Devices on the cue's I/O tab. Check master
gain and the level matrix on the Levels tab, and make sure the cue is armed.

### A single-key shortcut does nothing

Check that focus isn't inside a text field (cue name, notes, etc.). Single-key shortcuts
pause while you're typing.

### Updates won't install

In-app updates need a writable install folder like `/Applications`. They won't run from
`~/Downloads` or inside a disk image. Move fineQ.app to Applications and run Check for
Updates... again.
