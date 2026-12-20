import AppKit
import SwiftUI

struct WelcomeView: View {
    @ObservedObject var workspace: ShowWorkspace
    @State private var dropTargeted = false

    var body: some View {
        GeometryReader { proxy in
            HStack(spacing: 0) {
                brandPane.frame(width: proxy.size.width * 0.6)
                Divider()
                recentPane.frame(maxWidth: .infinity, maxHeight: .infinity)
            }
        }
        .frame(minWidth: 740, minHeight: 480)
        .background(Color(nsColor: .windowBackgroundColor))
        .background(WelcomeWindowControls())
        .background(WelcomeWindowCloser(close: !workspace.showsWelcome))
        .ignoresSafeArea(.container, edges: .top)
        .overlay(alignment: .bottom) { dropErrorBanner }
        .overlay {
            if dropTargeted {
                RoundedRectangle(cornerRadius: 10)
                    .strokeBorder(Color.accentColor, style: StrokeStyle(lineWidth: 3, dash: [7]))
                    .padding(6)
                    .allowsHitTesting(false)
                    .accessibilityHidden(true)
            }
        }
        .dropDestination(for: URL.self) { urls, _ in
            dropTargeted = false
            return workspace.handleDroppedItems(urls, source: .welcome)
        } isTargeted: { targeted in
            dropTargeted = targeted
        }
        .sheet(item: Binding<WorkspaceSheet?>(
            get: {
                (workspace.showsWelcome && workspace.presentedSheet == .musicueImport)
                    ? .musicueImport
                    : nil
            },
            set: { newValue in
                if newValue == nil && workspace.presentedSheet == .musicueImport {
                    workspace.presentedSheet = nil
                    workspace.musicueImportURL = nil
                }
            }
        )) { _ in
            if let url = workspace.musicueImportURL {
                MusicueImportSheet(workspace: workspace, sourceURL: url)
            }
        }
    }

    /// Non-blocking feedback for skipped files and import failures (the cue list reuses its
    /// own banner once the new show opens).
    @ViewBuilder private var dropErrorBanner: some View {
        if let error = workspace.outputError {
            HStack(spacing: 8) {
                Image(systemName: "exclamationmark.triangle")
                    .accessibilityHidden(true)
                Text(error)
                    .lineLimit(2)
                Spacer(minLength: 8)
                Button {
                    workspace.outputError = nil
                } label: {
                    Label("Dismiss", systemImage: "xmark.circle")
                        .labelStyle(.iconOnly)
                }
                .buttonStyle(.plain)
                .help("Dismiss")
            }
            .font(.callout)
            .foregroundStyle(.orange)
            .padding(.horizontal, 14)
            .padding(.vertical, 9)
            .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 8))
            .padding(14)
            .accessibilityElement(children: .contain)
        }
    }

    private var brandPane: some View {
        VStack(spacing: 14) {
            Image(nsImage: NSApp.applicationIconImage)
                .resizable()
                .interpolation(.high)
                .scaledToFit()
                .frame(width: 112, height: 112)
                .accessibilityHidden(true)
            Text("fineQ")
                .font(.system(size: 38, weight: .bold, design: .rounded))
                .accessibilityAddTraits(.isHeader)
            if let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String {
                Text("Version \(version)").font(.callout).foregroundStyle(.secondary)
            }
            Text("Drop audio files, a fineQ show (.fineq), or a MusiCue workspace (.musicue) anywhere in this window.")
                .font(.caption)
                .foregroundStyle(.tertiary)
                .multilineTextAlignment(.center)
                .padding(.horizontal, 24)
            VStack(spacing: 10) {
                Button { workspace.newShow() } label: {
                    Label("New Show", systemImage: "plus")
                }
                .buttonStyle(WelcomeButtonStyle(prominent: true))
                .keyboardShortcut(.defaultAction)
                Button { workspace.chooseShow() } label: {
                    Label("Browse Shows", systemImage: "folder")
                }
                .buttonStyle(WelcomeButtonStyle(prominent: false))
            }
            .frame(maxWidth: 320)
            .padding(.top, 20)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(Color(nsColor: .underPageBackgroundColor))
    }

    @ViewBuilder private var recentPane: some View {
        if workspace.recentShowURLs.isEmpty {
            Text("Recent shows will appear here")
                .font(.caption)
                .foregroundStyle(.tertiary)
        } else {
            List(workspace.recentShowURLs, id: \.self) { url in
                Button { workspace.openShow(url) } label: {
                    HStack(spacing: 10) {
                        Image(systemName: "doc.text.fill")
                            .font(.system(size: 18))
                            .foregroundStyle(Color.accentColor)
                            .accessibilityHidden(true)
                        VStack(alignment: .leading, spacing: 2) {
                            Text(url.deletingPathExtension().lastPathComponent)
                                .font(.system(size: 13, weight: .medium))
                            Text(NSString(string: url.deletingLastPathComponent().path).abbreviatingWithTildeInPath)
                                .font(.caption)
                                .foregroundStyle(.secondary)
                        }
                        .lineLimit(1)
                        .truncationMode(.middle)
                        Spacer(minLength: 0)
                    }
                    .padding(.vertical, 4)
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .contextMenu {
                    Button("Open") { workspace.openShow(url) }
                    Button("Show in Finder") { NSWorkspace.shared.activateFileViewerSelecting([url]) }
                    Divider()
                    Button("Remove from Recents") { workspace.forgetRecentShow(url) }
                    Button("Clear Recents") { workspace.clearRecentShows() }
                }
            }
            .listStyle(.inset)
            .scrollContentBackground(.hidden)
            .padding(.top, 12)
            .accessibilityLabel("Recent Shows")
        }
    }
}

/// Explicit macOS 13+ button chrome for the welcome pane. Avoids AppKit's
/// `.borderedProminent` / `.bordered` compatibility bezel glitch when a binary
/// built on the macOS 15 CI SDK runs on newer macOS versions in dark mode or
/// while the window is inactive.
private struct WelcomeButtonStyle: ButtonStyle {
    let prominent: Bool

    func makeBody(configuration: Configuration) -> some View {
        WelcomeButtonBody(
            configuration: configuration,
            prominent: prominent
        )
    }

    private struct WelcomeButtonBody: View {
        let configuration: Configuration
        let prominent: Bool
        @State private var hovered = false

        var body: some View {
            let shape = RoundedRectangle(cornerRadius: 8, style: .continuous)
            configuration.label
                .font(.system(size: 13, weight: .medium))
                .foregroundStyle(prominent ? Color.white : Color.primary)
                .padding(.horizontal, 16)
                .frame(maxWidth: .infinity, minHeight: 34)
                .background {
                    if prominent {
                        shape.fill(Color.accentColor)
                            .overlay(shape.fill(Color.white.opacity(hovered && !configuration.isPressed ? 0.10 : 0)))
                            .overlay(shape.fill(Color.black.opacity(configuration.isPressed ? 0.18 : 0)))
                    } else {
                        shape.fill(Color.primary.opacity(
                            configuration.isPressed ? 0.06 : (hovered ? 0.14 : 0.09)
                        ))
                    }
                }
                .overlay {
                    shape.strokeBorder(
                        prominent ? Color.white.opacity(0.14) : Color.primary.opacity(0.16),
                        lineWidth: 1
                    )
                }
                .contentShape(shape)
                .onHover { hovered = $0 }
        }
    }
}

/// `Window` scenes are all created at launch; dismissing the Welcome scene does not always
/// close its window. Close it explicitly once a show is active so it cannot stay behind the
/// cue list and pop forward when the app is activated by a Finder/Dock open.
private struct WelcomeWindowCloser: NSViewRepresentable {
    let close: Bool

    final class Probe: NSView {
        var close = false {
            didSet {
                guard close, close != oldValue else { return }
                window?.close()
            }
        }

        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            if close { window?.close() }
        }
    }

    func makeNSView(context: Context) -> Probe {
        let view = Probe()
        view.close = close
        return view
    }

    func updateNSView(_ view: Probe, context: Context) {
        view.close = close
    }
}

private struct WelcomeWindowControls: NSViewRepresentable {
    final class WindowProbe: NSView {
        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            guard let window else { return }
            window.standardWindowButton(.miniaturizeButton)?.isHidden = true
            window.standardWindowButton(.zoomButton)?.isHidden = true
            window.isMovableByWindowBackground = true
        }
    }

    func makeNSView(context: Context) -> WindowProbe { WindowProbe() }
    func updateNSView(_ view: WindowProbe, context: Context) {}
}
