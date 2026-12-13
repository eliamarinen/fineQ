import AppKit
import SwiftUI

/// Five QLab-style group mode buttons with descriptions and a selection
/// binding, plus a compact badge for the cue list.
struct GroupModeGrid: View {
    struct Info: Identifiable, Equatable {
        let mode: GroupModeDto
        let title: String
        let badge: String
        let symbol: String
        let detail: String

        var id: GroupModeDto { mode }
    }

    static let options: [Info] = [
        Info(
            mode: .timeline,
            title: "Timeline",
            badge: "Timeline",
            symbol: "clock",
            detail: "Runs every child together, each after its own pre-wait."
        ),
        Info(
            mode: .startFirstAndEnter,
            title: "Start first & enter",
            badge: "First + Enter",
            symbol: "arrow.right.to.line",
            detail: "Starts the first child, then enters the group for manual GO."
        ),
        Info(
            mode: .startFirstAndGoToNext,
            title: "Start first & next",
            badge: "First + Next",
            symbol: "arrow.uturn.forward",
            detail: "Starts the first child, then moves the playhead to the next cue."
        ),
        Info(
            mode: .playlist,
            title: "Playlist",
            badge: "Playlist",
            symbol: "list.number",
            detail: "Plays children one after another in list order."
        ),
        Info(
            mode: .random,
            title: "Random",
            badge: "Random",
            symbol: "shuffle",
            detail: "Starts each armed child once in random order before repeating."
        )
    ]

    static func info(for mode: GroupModeDto) -> Info {
        options.first { $0.mode == mode } ?? options[0]
    }

    @Binding var mode: GroupModeDto
    var isEnabled: Bool = true

    var body: some View {
        LazyVGrid(columns: columns, alignment: .leading, spacing: 8) {
            ForEach(Self.options) { option in
                button(option)
            }
        }
        .disabled(!isEnabled)
    }

    private var columns: [GridItem] {
        [GridItem(.adaptive(minimum: 116), spacing: 8)]
    }

    private func button(_ option: Info) -> some View {
        let selected = mode == option.mode
        return Button {
            mode = option.mode
        } label: {
            VStack(alignment: .leading, spacing: 4) {
                HStack(spacing: 5) {
                    Image(systemName: option.symbol)
                    Text(option.title)
                        .fontWeight(.semibold)
                        .lineLimit(1)
                    Spacer(minLength: 0)
                    if selected {
                        Image(systemName: "checkmark.circle.fill")
                            .accessibilityHidden(true)
                    }
                }
                Text(option.detail)
                    .font(.caption2)
                    .foregroundStyle(selected ? Color.primary.opacity(0.8) : Color.secondary)
                    .lineLimit(3)
                    .fixedSize(horizontal: false, vertical: true)
            }
            .padding(8)
            .frame(maxWidth: .infinity, minHeight: 76, alignment: .topLeading)
            .background(
                selected ? Color.accentColor.opacity(0.16) : Color(nsColor: .controlBackgroundColor),
                in: RoundedRectangle(cornerRadius: 6)
            )
            .overlay {
                RoundedRectangle(cornerRadius: 6)
                    .strokeBorder(
                        selected ? Color.accentColor : Color.secondary.opacity(0.25),
                        lineWidth: selected ? 2 : 1
                    )
            }
            .contentShape(RoundedRectangle(cornerRadius: 6))
        }
        .buttonStyle(.plain)
        .accessibilityLabel(option.title)
        .accessibilityValue(option.detail)
        .accessibilityAddTraits(selected ? .isSelected : [])
        .help(option.detail)
    }
}

/// Small cue-list badge showing which expansion mode a group uses.
struct GroupModeBadge: View {
    let mode: GroupModeDto
    var showsTitle: Bool = true

    var body: some View {
        let info = GroupModeGrid.info(for: mode)
        Group {
            if showsTitle {
                Label(info.badge, systemImage: info.symbol)
            } else {
                Image(systemName: info.symbol)
            }
        }
        .font(.caption2)
        .padding(.horizontal, 5)
        .padding(.vertical, 1)
        .background(.quaternary, in: Capsule())
        .foregroundStyle(.secondary)
        .help(info.detail)
        .accessibilityLabel("Group mode: \(info.title)")
    }
}
