# Getting started

How to install fineQ and save your first show.

## Installing on macOS

1. Open the [Download](../releases.md) page and grab the latest macOS release
   (`fineQ-<version>-macos-arm64.zip`).
2. Unzip it and drag **fineQ.app** into **Applications**.
3. Open **fineQ** from Applications.

### First-launch Gatekeeper prompt

macOS builds are ad-hoc signed and not notarized, so macOS may block the first launch.

To open it:

1. Right-click **fineQ.app** in Applications and choose **Open**, or
2. Open **System Settings > Privacy & Security**, scroll down, and allow **fineQ**.

When fineQ lives in Applications, the updater checks for new builds at launch and asks
before installing. You can also run **Check for Updates...** from the app menu.

!!! tip "Permissions after updates"

    Ad-hoc signatures change on every build. macOS can treat an updated copy as a new app
    and ask you to re-approve audio, local network, or files-and-folders access. Test your
    rig after updating.

### Windows status

The Windows app is in development with no public installer yet. Check the
[Windows parity map](../windows-parity.md) for current progress.

## Launch screen and Welcome window

On launch, fineQ shows a short launch screen with the app mark and version number, then
opens the **Welcome** window. The cue list stays closed until you pick or drop a show.

From the Welcome window you can:

- **New Show:** start with an empty cue list.
- **Browse / Open Show:** open an existing `.fineq` show file.
- **Recent Shows:** reopen a recent show.
- **Drag and drop:** drop a `.fineq` file or audio files onto the window.

## Show files

Shows save as portable **`.fineq` bundles**. Each bundle holds the cue list, timing,
settings, and audio references, so you can copy it between machines with no database setup.

- Use **File > Save** to save changes.
- Use **File > Open** to open another show.
- **Undo** and **Redo** cover edits, including batch audio imports (1 undo step per drop).

!!! tip "Moving a show between computers"

    Audio device IDs differ across machines. When a show references a device that is not
    connected, fineQ flags it in the **Warnings** window so you can pick a valid output.

## Adding cues

There are 2 ways to add cues:

1. **Drag audio files** from Finder onto the cue list (or onto a **Group** row to add
   them inside that group). fineQ imports them as Audio cues in one batch.
2. **Use the toolbar or context menu** to add Audio, Fade, Group, Wait, Control,
   Network (OSC), MIDI, or Memo cues.

Double-click a cue name (or press `⌥⌘E`) to rename it. Use **Move Up** (`⌥⌘↑`) and
**Move Down** (`⌥⌘↓`) to reorder, and **Duplicate** (`⌘D`) to copy a cue.

## Next steps

- [Cue types and groups](cues.md)
- [Running a show](running-a-show.md)
