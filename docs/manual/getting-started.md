# Getting started

How to install fineQ and save your first show.

## Installing on macOS

Download the latest macOS archive (`fineQ-<version>-macos-arm64.zip`) from the
[Download](../releases.md) page, unzip it, and drag fineQ.app into Applications.

### First-launch Gatekeeper prompt

macOS builds are ad-hoc signed and aren't notarized, so Gatekeeper may block the first
launch. Right-click fineQ.app in Applications and choose Open, or allow it under
System Settings > Privacy & Security.

Once fineQ is in Applications, the updater checks for new builds at launch and asks
before installing. You can also run Check for Updates... from the app menu. Because
ad-hoc signatures change on each build, macOS may treat an updated copy as a new app and
ask you to re-approve audio, local network, or files-and-folders access. Test your rig
after updating.

### Windows status

The Windows app is still in development with no public installer yet. Check the
[Windows parity map](../windows-parity.md) for current progress.

## Launch screen and Welcome window

On launch, fineQ shows a brief splash screen with the app mark and version number, then
opens the Welcome window. The cue list stays closed until you pick or drop a show.

| Action | Result |
| --- | --- |
| New Show | Opens an empty cue list. |
| Browse / Open Show | Opens an existing `.fineq` show file. |
| Recent Shows | Reopens a show you worked on recently. |
| Drag and drop | Opens a dropped `.fineq` file, or imports dropped audio files. |

## Show files

Shows save as portable `.fineq` bundles. Each bundle holds the cue list, timing,
settings, and audio references, so you can copy a show between machines with no database
setup. Save and open shows from the File menu. Undo and Redo cover edits, and batch
audio imports undo as 1 step.

Audio device IDs differ across machines. When a show references a device that isn't
connected, fineQ flags it in the Warnings window so you can pick a valid output.

## Adding cues

Drag audio files from Finder straight onto the cue list to import them as Audio cues in
one batch. Drop them onto a Group row to place them inside that group. You can also add
Audio, Fade, Group, Wait, Control, Network (OSC), MIDI, or Memo cues from the toolbar or
context menu.

Double-click a cue name (or press `⌥⌘E`) to rename it. Use `⌥⌘↑` and `⌥⌘↓` to move
cues up or down, and `⌘D` to duplicate a cue.

## Next steps

Read [Cue types and groups](cues.md) or [Running a show](running-a-show.md).
