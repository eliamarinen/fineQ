import AppKit
import SwiftUI

/// Compact list of everything that is currently running, suitable for a
/// popover or sidebar. Shows the cue number, name, phase, progress and paused
/// state, with pause/resume and stop controls.
///
/// Progress comes from `RunningModel`, so the popover animates without republishing `Snapshot`.
struct ActiveCuesView: View {
    let snapshot: Snapshot
    @ObservedObject var live: RunningModel
    var onPause: (String) -> Void
    var onResume: (String) -> Void
    var onStop: (String) -> Void
    var width: CGFloat = 360
    var maxListHeight: CGFloat = 320

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 8) {
                Label("Active Cues", systemImage: "play.circle.fill")
                    .font(.headline)
                Spacer()
                Text(countLabel)
                    .font(.caption)
                    .monospacedDigit()
                    .foregroundStyle(.secondary)
            }
            .padding(.horizontal, 12)
            .padding(.vertical, 9)

            Divider()

            if live.running.isEmpty {
                Text("No cues are running.")
                    .font(.callout)
                    .foregroundStyle(.secondary)
                    .frame(maxWidth: .infinity)
                    .padding(24)
            } else {
                ScrollView {
                    LazyVStack(spacing: 0) {
                        ForEach(live.running, id: \.cueId) { running in
                            row(running)
                            Divider().padding(.leading, 12)
                        }
                    }
                }
                .frame(maxHeight: maxListHeight)
            }
        }
        .frame(width: width)
        .controlSize(.small)
        .background(Color(nsColor: .windowBackgroundColor))
    }

    private var countLabel: String {
        let count = live.running.count
        return count == 1 ? "1 running" : "\(count) running"
    }

    private func row(_ running: RunningDto) -> some View {
        let cue = snapshot.cues.first { $0.id == running.cueId }
        let number = cue?.number ?? ""
        let name = cue.map { $0.name.isEmpty ? "Untitled cue" : $0.name } ?? "Unknown cue"

        return HStack(alignment: .center, spacing: 10) {
            VStack(alignment: .leading, spacing: 5) {
                HStack(spacing: 6) {
                    Text(number.isEmpty ? "-" : number)
                        .monospacedDigit()
                        .foregroundStyle(.secondary)
                        .frame(minWidth: 28, alignment: .trailing)
                    Text(name)
                        .fontWeight(.medium)
                        .lineLimit(1)
                        .truncationMode(.middle)
                    Text(running.phase == .preWait ? "Pre-Wait" : "Action")
                        .font(.caption2)
                        .foregroundStyle(.secondary)
                    if running.audition {
                        Label("Audition", systemImage: "ear")
                            .font(.caption2)
                            .padding(.horizontal, 5)
                            .padding(.vertical, 1)
                            .background(.quaternary, in: Capsule())
                            .accessibilityLabel("Auditioning")
                    }
                    if running.paused {
                        Text("Paused")
                            .font(.caption2)
                            .padding(.horizontal, 5)
                            .padding(.vertical, 1)
                            .background(.quaternary, in: Capsule())
                            .accessibilityLabel("Paused")
                    }
                    Spacer(minLength: 0)
                }

                progressBar(for: running)
            }

            HStack(spacing: 2) {
                Button {
                    running.paused ? onResume(running.cueId) : onPause(running.cueId)
                } label: {
                    Image(systemName: running.paused ? "play.fill" : "pause.fill")
                        .frame(width: 22, height: 20)
                        .contentShape(Rectangle())
                }
                .buttonStyle(.borderless)
                .help(running.paused ? "Resume this cue" : "Pause this cue")
                .accessibilityLabel(running.paused ? "Resume \(name)" : "Pause \(name)")

                Button {
                    onStop(running.cueId)
                } label: {
                    Image(systemName: "stop.fill")
                        .frame(width: 22, height: 20)
                        .contentShape(Rectangle())
                }
                .buttonStyle(.borderless)
                .foregroundStyle(.red)
                .help("Stop this cue")
                .accessibilityLabel("Stop \(name)")
            }
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 8)
        .accessibilityElement(children: .contain)
    }

    @ViewBuilder
    private func progressBar(for running: RunningDto) -> some View {
        if running.progress < 0 {
            ProgressView()
                .progressViewStyle(.linear)
                .controlSize(.small)
                .accessibilityLabel("Progress unavailable")
        } else {
            ProgressView(value: min(max(running.progress, 0), 1))
                .progressViewStyle(.linear)
                .tint(running.paused ? Color.secondary : Color.accentColor)
                .accessibilityLabel("Progress")
                .accessibilityValue(running.progress.formatted(.percent))
        }
    }
}
