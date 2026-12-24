import SwiftUI

/// Configuration applied when creating Fade cues in bulk after Audio cues.
struct BulkFadeOptions {
    var durationSecs: Double = 3.0
    var fadeToDb: Float = -60.0
    var curve: CurveDto = .linear
    var relative: Bool = false
    var stopTargetWhenDone: Bool = true
    var preWaitSecs: Double = 0.0
    var postWaitSecs: Double = 0.0
    var continueMode: ContinueDto = .doNotContinue
    var namePrefix: String = "Fade"
}

/// Sheet for configuring and creating Fade cues immediately after selected or all Audio cues.
struct BulkFadeSheet: View {
    @ObservedObject var workspace: ShowWorkspace
    @ObservedObject private var localization = LocalizationService.shared
    @Environment(\.dismiss) private var dismiss

    @State private var useSelected = true
    @State private var options = BulkFadeOptions()

    private var selectedAudioIDs: [String] {
        workspace.snapshot.cues
            .filter { $0.kind == .audio && workspace.selectedCueIDs.contains($0.id) }
            .map(\.id)
    }

    private var allAudioIDs: [String] {
        workspace.snapshot.cues
            .filter { $0.kind == .audio }
            .map(\.id)
    }

    private var targetIDs: [String] {
        useSelected ? selectedAudioIDs : allAudioIDs
    }

    var body: some View {
        VStack(spacing: 0) {
            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text(L.t("bulk.dialog_title"))
                        .font(.headline)
                    Text(L.t("bulk.dialog_subtitle"))
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
                Spacer()
            }
            .padding(16)

            Divider()

            Form {
                Section(L.t("bulk.scope_label")) {
                    Picker(L.t("bulk.scope_label"), selection: $useSelected) {
                        Text(L.f("bulk.scope_selected", String(selectedAudioIDs.count)))
                            .tag(true)
                        Text(L.f("bulk.scope_all", String(allAudioIDs.count)))
                            .tag(false)
                    }
                    .pickerStyle(.radioGroup)
                    .labelsHidden()
                }

                Section {
                    HStack {
                        Text(L.t("bulk.duration_label"))
                        Spacer()
                        TextField("3.0", value: $options.durationSecs, format: .number.precision(.fractionLength(0...2)))
                            .frame(width: 80)
                            .multilineTextAlignment(.trailing)
                        Text(L.t("common.seconds_short")).foregroundStyle(.secondary)
                    }

                    HStack {
                        Text(L.t("bulk.target_level_label"))
                        Spacer()
                        TextField("-60", value: $options.fadeToDb, format: .number.precision(.fractionLength(0...1)))
                            .frame(width: 80)
                            .multilineTextAlignment(.trailing)
                        Text("dB").foregroundStyle(.secondary)
                    }

                    HStack(spacing: 8) {
                        Button(L.t("bulk.preset_fade_out")) {
                            options.fadeToDb = -60.0
                            options.stopTargetWhenDone = true
                            options.relative = false
                        }
                        Button(L.t("bulk.preset_duck")) {
                            options.fadeToDb = -12.0
                            options.stopTargetWhenDone = false
                        }
                        Button(L.t("bulk.preset_full")) {
                            options.fadeToDb = 0.0
                            options.stopTargetWhenDone = false
                            options.relative = false
                        }
                    }
                    .controlSize(.small)

                    Picker(L.t("bulk.curve_label"), selection: $options.curve) {
                        Text(L.t("bulk.curve_linear")).tag(CurveDto.linear)
                        Text(L.t("bulk.curve_equal_power")).tag(CurveDto.equalPower)
                        Text(L.t("bulk.curve_logarithmic")).tag(CurveDto.logarithmic)
                        Text(L.t("bulk.curve_scurve")).tag(CurveDto.sCurve)
                    }

                    Toggle(L.t("bulk.relative_label"), isOn: $options.relative)
                    Toggle(L.t("bulk.stop_target_label"), isOn: $options.stopTargetWhenDone)
                }

                Section {
                    HStack {
                        Text(L.t("bulk.prewait_label"))
                        Spacer()
                        TextField("0.0", value: $options.preWaitSecs, format: .number.precision(.fractionLength(0...2)))
                            .frame(width: 80)
                            .multilineTextAlignment(.trailing)
                        Text(L.t("common.seconds_short")).foregroundStyle(.secondary)
                    }
                    HStack {
                        Text(L.t("bulk.postwait_label"))
                        Spacer()
                        TextField("0.0", value: $options.postWaitSecs, format: .number.precision(.fractionLength(0...2)))
                            .frame(width: 80)
                            .multilineTextAlignment(.trailing)
                        Text(L.t("common.seconds_short")).foregroundStyle(.secondary)
                    }
                    Picker(L.t("bulk.continue_label"), selection: $options.continueMode) {
                        Text(L.t("bulk.continue_none")).tag(ContinueDto.doNotContinue)
                        Text(L.t("bulk.continue_auto")).tag(ContinueDto.autoContinue)
                        Text(L.t("bulk.continue_follow")).tag(ContinueDto.autoFollow)
                    }
                    TextField(L.t("bulk.name_prefix_label"), text: $options.namePrefix)
                }
            }
            .formStyle(.grouped)

            Divider()

            HStack {
                Text(targetIDs.isEmpty
                     ? L.t("bulk.no_audio_warning")
                     : L.f("bulk.summary_count", String(targetIDs.count)))
                    .font(.caption)
                    .foregroundStyle(targetIDs.isEmpty ? Color.orange : Color.secondary)
                Spacer()
                Button(L.t("common.cancel")) { dismiss() }
                    .keyboardShortcut(.cancelAction)
                Button(L.t("bulk.create_button")) {
                    workspace.addFadeCuesForAudio(targetIDs, options: options)
                    dismiss()
                }
                .keyboardShortcut(.defaultAction)
                .disabled(targetIDs.isEmpty)
            }
            .padding(16)
        }
        .frame(width: 480, height: 520)
        .onAppear {
            useSelected = !selectedAudioIDs.isEmpty
        }
    }
}
