# Launch screen

The macOS app opens on a small launch screen while its scenes settle in, then hands the
operator to the Welcome window. It is the first product surface of a launch, not a progress
report: nothing on it represents real startup work.

## What the operator sees

- A 360 by 220 point borderless window, centered on the active screen, at floating level.
- No title bar and no traffic lights. There is nothing to click, drag into, or close.
- The fineQ app mark, the app name, and the bundle version and build from `Info.plist`
  (`CFBundleShortVersionString` and `CFBundleVersion`).
- A thin bar along the bottom with a highlight that slides on its own schedule. It is
  decorative, shows no percentage, and is not tied to progress.
- The screen stays up for at least 1.3 seconds measured from the moment the window is on
  screen, with a normal dwell of 1.6 seconds. A fast launch cannot skip it.

After the dwell the launch screen closes and the Welcome window is brought forward. The cue
list does not open by itself, including when macOS restores a previous cue-list window. The
operator reaches the cue list only through New Show, Open Show, or a show/audio file drop,
exactly as before.

## Lockout while the launch screen is up

- A local `NSEvent` monitor consumes every key down and key up, so Cmd-Q, Cmd-W, Escape,
  and menu key equivalents do nothing.
- `applicationShouldTerminate` returns `.terminateCancel` while the launch screen is
  active. A quit request from the Dock or AppleScript is refused and the screen stays up.
- The main menu is replaced with a minimal app menu for the duration and restored when the
  launch screen finishes.
- The window is borderless, cannot be closed by its delegate, ignores minimize and zoom,
  and remains floating while the app is active.
- A window observer and a short re-assert loop keep later SwiftUI windows behind the launch
  screen and keep the launch screen key.
- The timer runs in a `Task` with cancellation; no work blocks the main thread.

## Handoff to the app

`LaunchScreenController` lives in `apps/macos/LaunchScreen.swift`. `FineQAppDelegate`
starts it from `applicationWillFinishLaunching` and suppresses the menu again from
`applicationDidFinishLaunching`. At the end of the dwell it closes its window and calls the
handoff closure in `ShowWorkspace.swift`:

1. If a show is active, its cue-list window comes forward.
2. Otherwise any restored cue-list window is ordered out, the existing Welcome window is
   brought to front, and a `fineQLaunchScreenFinished` notification lets the live cue-list
   scene open the Welcome scene if it was not restored.

`CueListView.onAppear` only ends the Welcome flow once the launch screen has finished, so a
restored cue-list scene cannot flip `workspace.showsWelcome` during startup.

The launch screen reads `icon.png` from the app bundle. `apps/macos/build.sh` copies the
transparent source image into `Contents/Resources/icon.png`, and copies `apps/macos/fineq.icns`
into `Contents/Resources/fineq.icns` for the Dock and Finder icon.

## Build and verify

```sh
sh apps/macos/build.sh
codesign --verify --strict target/macos/fineQ.app
```

A quick manual check: quit any running copy, launch `target/macos/fineQ.app`, and confirm the
small centered window appears with no traffic lights. Press Cmd-Q, Cmd-W, Escape, and try to
click it. It must stay up for at least 1.3 seconds, then the Welcome window appears and the
cue list stays closed.
