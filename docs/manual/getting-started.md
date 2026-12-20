# Getting started

How to install fineQ and save your first show.

## Installing on macOS

Download the latest macOS disk image (`fineQ-<version>-macos-arm64.dmg`) or archive
(`fineQ-<version>-macos-arm64.zip`) from the [Download](../releases.md) page, open or
unzip it, and drag fineQ.app into Applications.

### First-launch Gatekeeper prompt

macOS builds are ad-hoc signed and aren't notarized, so Gatekeeper may block the first
launch. Right-click fineQ.app in Applications and choose Open, or allow it under
System Settings > Privacy & Security.

Once fineQ is in Applications, the updater checks for new builds at launch and asks
before installing. You can also run Check for Updates... from the app menu. Because
ad-hoc signatures change on each build, macOS may treat an updated copy as a new app and
ask you to re-approve audio, local network, or files-and-folders access. Test your rig
after updating.

## Installing on Windows

Download either `FineQ-win-Setup.exe` (recommended installer) or
`FineQ-win-Portable.zip` (unzip anywhere and run `FineQ.exe`) from the
[Download](../releases.md) page. Both target Windows 10/11 (x64) and bundle the .NET
and Windows App SDK runtimes, so you don't need to install them separately.

The installer isn't code-signed, so Microsoft Defender SmartScreen may warn on the first
run. Click **More info** and then **Run anyway** if you downloaded it from GitHub
Releases.

Automatic update checks aren't wired into the WinUI app yet, so check the
[Download](../releases.md) page for newer builds. For differences from macOS, see the
[Windows parity map](../windows-parity.md).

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
settings, and audio references, so you can copy a show between macOS and Windows with no
database setup. Save and open shows from the File menu. Undo and Redo cover edits, and
batch audio imports undo as 1 step.

Audio device IDs differ across machines and operating systems. When a show references a
device that isn't connected, fineQ flags it in the Warnings window so you can pick a
valid output.

## Adding cues

Drag audio files from Finder or File Explorer straight onto the cue list to import them
as Audio cues in one batch. Drop them onto a Group row to place them inside that group.
You can also add Audio, Fade, Group, Wait, Control, Network (OSC), MIDI, or Memo cues
from the toolbar or context menu.

Double-click a cue name (or press `Q`) to rename it. Use `⌥⌘↑` and `⌥⌘↓`
(`Ctrl+Alt+↑` and `Ctrl+Alt+↓` on Windows) to move cues up or down, and `⌘D` (`Ctrl+D`)
to duplicate a cue.

## Next steps

Read [Cue types and groups](cues.md) or [Running a show](running-a-show.md).
