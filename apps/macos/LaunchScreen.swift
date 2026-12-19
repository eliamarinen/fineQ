import AppKit
import Combine
import SwiftUI

extension Notification.Name {
    /// Posted once the launch screen has handed control back to the app's window flow.
    static let fineQLaunchScreenFinished = Notification.Name("fineQ.launchScreen.finished")
    /// Posted when a modal alert closes and the app should ensure its main window is visible.
    static let fineQRevealMainWindow = Notification.Name("fineQ.mainWindow.reveal")
}

/// The fineQ launch screen: a small borderless window shown while the app's scenes are
/// being prepared. It deliberately has no window controls and holds off termination and
/// key commands until the launch sequence completes, then restores the Welcome/cue-list
/// flow. The activity bar at the bottom is decorative motion, not progress.
@MainActor
final class LaunchScreenController: NSObject, NSWindowDelegate {
    static let shared = LaunchScreenController()

    /// The window is never dismissed sooner than this, measured from the moment it is
    /// ordered on screen, so even an instant launch shows the mark.
    static let minimumVisibleDuration: TimeInterval = 1.3
    /// Normal dwell time. Kept comfortably above `minimumVisibleDuration`.
    private static let displayDuration: TimeInterval = 1.6

    private(set) var isActive = false
    /// True once the launch screen has dismissed itself and the Welcome window is in charge.
    private(set) var hasFinished = false

    private var window: LaunchWindow?
    private var keyMonitor: Any?
    private var observingWindows = false
    private var savedMainMenu: NSMenu?
    private var mainMenuSuppressed = false
    private var hiddenWindows: [NSWindow] = []
    private var presentedAt: TimeInterval = 0
    private var visibleSince: TimeInterval = 0
    private var countdown: Task<Void, Never>?
    private var frontTask: Task<Void, Never>?
    private var handoff: (() -> Void)?

    private override init() {
        super.init()
    }

    // MARK: - Lifecycle

    /// Shows the launch screen. Safe to call more than once; only the first call takes effect.
    /// `handoff` runs after the launch screen closes, once the app may show its windows.
    func present(handoff: @escaping () -> Void) {
        guard !isActive else { return }
        isActive = true
        hasFinished = false
        self.handoff = handoff

        let size = LaunchScreenView.size
        let window = LaunchWindow(
            contentRect: NSRect(origin: .zero, size: size),
            styleMask: .borderless,
            backing: .buffered,
            defer: false
        )
        window.title = "fineQ"
        window.isReleasedWhenClosed = false
        window.isOpaque = false
        window.backgroundColor = .clear
        window.hasShadow = true
        window.level = .floating
        window.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        window.hidesOnDeactivate = false
        window.delegate = self
        window.contentView = NSHostingView(rootView: LaunchScreenView())
        window.setFrameOrigin(Self.centeredOrigin(for: size))
        self.window = window

        installKeyProtection()
        hideApplicationWindows()
        observeApplicationWindows()
        suppressMainMenu()

        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
        presentedAt = ProcessInfo.processInfo.systemUptime

        startCountdown()
        keepInFront()
    }

    /// The menu is often still being installed when `applicationWillFinishLaunching` runs,
    /// so the delegate calls this again from `applicationDidFinishLaunching`.
    func suppressMainMenu() {
        guard isActive, !mainMenuSuppressed, let menu = NSApp.mainMenu else { return }
        mainMenuSuppressed = true
        savedMainMenu = menu
        let placeholder = NSMenu(title: "fineQ")
        let appMenuItem = NSMenuItem(title: "fineQ", action: nil, keyEquivalent: "")
        appMenuItem.submenu = NSMenu(title: "fineQ")
        placeholder.addItem(appMenuItem)
        NSApp.mainMenu = placeholder
    }

    /// Dock clicks and "Open With" events must not push another window over the launch screen.
    func bringToFront() {
        guard isActive else { return }
        window?.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    func finish() {
        guard isActive else { return }
        isActive = false

        countdown?.cancel()
        countdown = nil
        frontTask?.cancel()
        frontTask = nil

        if let keyMonitor { NSEvent.removeMonitor(keyMonitor) }
        keyMonitor = nil

        if observingWindows {
            NotificationCenter.default.removeObserver(
                self,
                name: NSWindow.didBecomeKeyNotification,
                object: nil
            )
            NotificationCenter.default.removeObserver(
                self,
                name: NSWindow.didBecomeMainNotification,
                object: nil
            )
            observingWindows = false
        }

        restoreMainMenu()

        window?.delegate = nil
        window?.orderOut(nil)
        window = nil

        hiddenWindows.removeAll()
        hasFinished = true
        let handoff = self.handoff
        self.handoff = nil
        handoff?()
        NSApp.activate(ignoringOtherApps: true)
    }

    // MARK: - Protection

    private func installKeyProtection() {
        guard keyMonitor == nil else { return }
        keyMonitor = NSEvent.addLocalMonitorForEvents(matching: [.keyDown, .keyUp]) { [weak self] event in
            guard let self, self.isActive else { return event }
            // Cmd-Q, Cmd-W, Escape and every other key (including menu equivalents) are
            // swallowed while the launch screen is up.
            return nil
        }
    }

    private func hideApplicationWindows() {
        for candidate in NSApp.windows where candidate !== window {
            hideIfApplicationWindow(candidate)
        }
    }

    private func hideIfApplicationWindow(_ candidate: NSWindow?) {
        guard isActive,
              let candidate,
              candidate !== window,
              !(candidate is LaunchWindow),
              candidate.isVisible else { return }
        if !hiddenWindows.contains(where: { $0 === candidate }) {
            hiddenWindows.append(candidate)
        }
        candidate.orderOut(nil)
    }

    private func observeApplicationWindows() {
        guard !observingWindows else { return }
        observingWindows = true
        NotificationCenter.default.addObserver(
            self,
            selector: #selector(applicationWindowDidBecomeVisible(_:)),
            name: NSWindow.didBecomeKeyNotification,
            object: nil
        )
        NotificationCenter.default.addObserver(
            self,
            selector: #selector(applicationWindowDidBecomeVisible(_:)),
            name: NSWindow.didBecomeMainNotification,
            object: nil
        )
    }

    @objc private func applicationWindowDidBecomeVisible(_ notification: Notification) {
        hideIfApplicationWindow(notification.object as? NSWindow)
        if isActive { window?.makeKeyAndOrderFront(nil) }
    }

    // MARK: - Timing

    private func startCountdown() {
        countdown?.cancel()
        countdown = Task { @MainActor [weak self] in
            try? await Task.sleep(for: .seconds(Self.displayDuration))
            guard !Task.isCancelled else { return }
            await self?.finishAfterMinimumDisplay()
        }
    }

    private func finishAfterMinimumDisplay() async {
        guard isActive else { return }
        let start = visibleSince > 0 ? visibleSince : presentedAt
        let elapsed = ProcessInfo.processInfo.systemUptime - start
        let remaining = Self.minimumVisibleDuration - elapsed
        if remaining > 0 {
            try? await Task.sleep(for: .seconds(remaining))
        }
        guard !Task.isCancelled, isActive else { return }
        finish()
    }

    /// SwiftUI may create its scenes a few event-loop turns after launch; re-assert the
    /// launch screen on top while they settle in.
    private func keepInFront() {
        frontTask?.cancel()
        frontTask = Task { @MainActor [weak self] in
            for _ in 0..<6 {
                try? await Task.sleep(for: .milliseconds(120))
                guard let self, self.isActive else { return }
                self.hideApplicationWindows()
                self.window?.makeKeyAndOrderFront(nil)
            }
        }
    }

    private func restoreMainMenu() {
        guard mainMenuSuppressed else { return }
        mainMenuSuppressed = false
        if let savedMainMenu {
            NSApp.mainMenu = savedMainMenu
        }
        savedMainMenu = nil
    }

    private static func centeredOrigin(for size: CGSize) -> NSPoint {
        let visibleFrame = (NSScreen.main ?? NSScreen.screens.first)?.visibleFrame
        guard let visibleFrame else { return .zero }
        return NSPoint(
            x: (visibleFrame.midX - size.width / 2).rounded(),
            y: (visibleFrame.midY - size.height / 2).rounded()
        )
    }

    // MARK: - NSWindowDelegate

    func windowShouldClose(_ sender: NSWindow) -> Bool {
        false
    }

    func windowDidBecomeKey(_ notification: Notification) {
        markVisibleIfNeeded(notification)
    }

    func windowDidExpose(_ notification: Notification) {
        markVisibleIfNeeded(notification)
    }

    /// The minimum dwell counts from the moment the window is actually on screen, not from
    /// when the process started.
    private func markVisibleIfNeeded(_ notification: Notification) {
        guard visibleSince == 0,
              let sender = notification.object as? NSWindow,
              sender === window else { return }
        visibleSince = ProcessInfo.processInfo.systemUptime
    }
}

/// A borderless window cannot become key by default, which would leave the launch screen
/// unresponsive to activation; it is still stripped of every standard window button.
private final class LaunchWindow: NSWindow {
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { true }
}

// MARK: - View

struct LaunchScreenView: View {
    static let size = CGSize(width: 360, height: 220)

    private let icon: NSImage
    private let version: String
    private let build: String

    init() {
        let info = Bundle.main.infoDictionary ?? [:]
        version = info["CFBundleShortVersionString"] as? String ?? "unknown"
        build = info["CFBundleVersion"] as? String ?? "unknown"
        icon = Self.loadIcon()
    }

    var body: some View {
        VStack(spacing: 0) {
            Spacer(minLength: 16)

            Image(nsImage: icon)
                .resizable()
                .interpolation(.high)
                .scaledToFit()
                .frame(width: 82, height: 82)
                .accessibilityHidden(true)

            Text("fineQ")
                .font(.system(size: 27, weight: .semibold, design: .rounded))
                .padding(.top, 10)

            Text("Version \(version)  ·  Build \(build)")
                .font(.system(size: 11, weight: .medium))
                .monospacedDigit()
                .foregroundStyle(.secondary)
                .padding(.top, 3)

            Spacer(minLength: 12)

            LaunchActivityBar()
                .frame(height: 4)
                .padding(.horizontal, 34)
                .padding(.bottom, 18)
        }
        .frame(width: Self.size.width, height: Self.size.height)
        .background(LaunchScreenBackground())
        .clipShape(RoundedRectangle(cornerRadius: 18, style: .continuous))
        .overlay {
            RoundedRectangle(cornerRadius: 18, style: .continuous)
                .strokeBorder(Color.primary.opacity(0.08), lineWidth: 1)
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("fineQ is starting. Version \(version), build \(build).")
    }

    private static func loadIcon() -> NSImage {
        if let url = Bundle.main.url(forResource: "icon", withExtension: "png"),
           let image = NSImage(contentsOf: url) {
            return image
        }
        return NSImage(named: NSImage.applicationIconName) ?? NSImage()
    }
}

private struct LaunchScreenBackground: View {
    var body: some View {
        ZStack {
            Color(nsColor: .windowBackgroundColor)
            LinearGradient(
                colors: [Color.accentColor.opacity(0.16), .clear],
                startPoint: .topLeading,
                endPoint: .center
            )
        }
    }
}

/// Decorative indeterminate motion for the bottom edge: a highlight slides across a track
/// on its own schedule. It is not attached to any work and exposes no progress value.
private struct LaunchActivityBar: View {
    var body: some View {
        TimelineView(.animation(minimumInterval: 1.0 / 30.0)) { context in
            GeometryReader { proxy in
                let barWidth = max(56, proxy.size.width * 0.34)
                let travel = proxy.size.width + barWidth
                let phase = context.date.timeIntervalSinceReferenceDate
                    .truncatingRemainder(dividingBy: 1.35) / 1.35
                Capsule()
                    .fill(
                        LinearGradient(
                            colors: [
                                Color.accentColor.opacity(0.25),
                                Color.accentColor,
                                Color.accentColor.opacity(0.25)
                            ],
                            startPoint: .leading,
                            endPoint: .trailing
                        )
                    )
                    .frame(width: barWidth)
                    .offset(x: -barWidth + travel * CGFloat(phase))
            }
        }
        .background(Capsule().fill(.quaternary))
        .clipShape(Capsule())
        .accessibilityHidden(true)
    }
}

/// Lives on the cue-list scene so the Welcome scene can be opened explicitly even when it
/// was not restored at launch. When the launch screen finishes, this makes sure the Welcome
/// window, never the cue list, is what the operator sees.
@MainActor
struct LaunchScreenHandoff: ViewModifier {
    @ObservedObject var workspace: ShowWorkspace
    @Environment(\.openWindow) private var openWindow

    func body(content: Content) -> some View {
        content
            .onReceive(NotificationCenter.default.publisher(for: .fineQLaunchScreenFinished)) { _ in
                revealWelcomeIfNeeded()
            }
            .onReceive(NotificationCenter.default.publisher(for: .fineQRevealMainWindow)) { _ in
                revealWelcomeIfNeeded()
            }
    }

    private func revealWelcomeIfNeeded() {
        guard workspace.showsWelcome, !LaunchScreenController.shared.isActive else { return }
        DispatchQueue.main.async {
            openWindow(id: "welcome")
            DispatchQueue.main.async {
                NSApp.windows.first(where: \.isWelcomeWindow)?.revealAndFocus()
                NSApp.unhide(nil)
                NSApp.activate(ignoringOtherApps: true)
            }
        }
    }
}
