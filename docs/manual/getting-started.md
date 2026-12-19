# Getting Started

This page gets you from downloading fineQ to building and saving your first show.

## Installing on macOS

1. Open the [Download](../releases.md) page and download the latest macOS release
   (`fineQ-<version>-macos-arm64.zip`).
2. Unzip the archive and drag **fineQ.app** into your **Applications** folder.
3. Launch **fineQ** from Applications.

### First-launch security prompt (macOS)

fineQ releases are currently ad-hoc signed and not notarized by Apple, so macOS may show a
Gatekeeper warning the first time you open it.

To allow it:

1. Right-click (or Control-click) **fineQ.app** in Applications and choose **Open**, or
2. Open **System Settings → Privacy & Security**, scroll down, and approve **fineQ**.

Once fineQ is installed in Applications, the built-in updater checks for new versions at
launch and prompts you before installing. You can also run **Check for Updates…** from
the app menu at any time.

!!! tip "Permissions after updates"

    Because macOS builds are ad-hoc signed, macOS may occasionally treat an updated version
    as a new app and ask you to re-approve permissions (such as audio, local network, or
    files and folders). Always test your rig briefly after updating.

### Windows status

A Windows version of fineQ is in active development, but no public Windows installer is
available yet. Follow progress on the [Windows parity map](../windows-parity.md).

## Launching fineQ and the Welcome window

When fineQ opens, you will see a brief launch screen displaying the fineQ mark and version
number, followed by the **Welcome** window. The cue list never opens automatically over a
fresh launch.

From the Welcome window you can:

- **New Show** — start with an empty cue list.
- **Browse / Open Show** — open an existing `.fineq` show file.
- **Recent Shows** — reopen shows you worked on recently.
- **Drag and drop** — drop a `.fineq` show file or audio files directly onto the Welcome
  window to open or import them right away.

## Working with show files

Shows are saved as portable **`.fineq` bundles**. Each bundle stores your cue list,
timing, settings, and audio references so you can move a show between computers without
setting up a database.

- Use **File → Save** to save your changes.
- Use **File → Open** to load another show.
- Standard **Undo** and **Redo** commands cover your edits — including batch audio imports,
  which undo as a single step.

!!! tip "Moving a show to another computer"

    Audio device IDs differ from computer to computer. When you open a show on a new
    machine whose audio interface is not connected, fineQ flags the missing device in the
    **Warnings** window instead of silently playing through the wrong speakers.

## Adding your first cues

There are two quick ways to build a cue list:

1. **Drag audio files** from Finder straight onto the cue list (or onto a **Group** row
   to place them inside that group). fineQ imports them as Audio cues in one batch.
2. **Add cues from the toolbar or context menu** — choose from Audio, Fade, Group, Wait,
   Control, Network (OSC), MIDI, or Memo.

Double-click a cue's name (or press `⌥⌘E`) to rename it. Use **Move Up** (`⌥⌘↑`) and
**Move Down** (`⌥⌘↓`) to reorder cues, and **Duplicate** (`⌘D`) to copy an existing cue
with its settings intact.

## Next steps

- Learn what each cue does in [Cue Types & Groups](cues.md).
- Practice triggering cues safely in [Running a Show](running-a-show.md).
