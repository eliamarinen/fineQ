//! UniFFI surface of the fineQ core, consumed by the native macOS (Swift) and Windows (C#) frontends.
//!
//! Design: the frontend owns a [`Core`], polls [`Core::live_state`] at a display-only rate while
//! cues run and [`Core::snapshot`] only when the show or transport structure changes, then sends
//! commands. A background thread ticks the engine clock, so cue timing never depends on the UI
//! frame rate.

use fineq_engine::{Engine, Phase, RunningCue};
use fineq_model::{
    ContinueMode, ControlAction, Cue, CueColor, CueId, CueKind, CueList, CuePayload,
    FadeAudioDomain, FadeCurve, FadeCurvePoint, FadeCurveShape, FadeCurveSpec, GroupMode,
    MidiMessageSpec, MusicueImportResult, MusicuePreview, MusicuePreviewCue, OscArg,
    SecondTriggerAction, Show, convert_musicue, load_bundle,
    preview_musicue as model_preview_musicue, save_bundle_with_show,
};
use std::collections::{HashMap, HashSet};
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex, MutexGuard};
use std::time::{Duration, Instant};

/// How long a derived `broken` flag is reused before the filesystem is checked again.
const BROKEN_CACHE_TTL: Duration = Duration::from_secs(1);
/// Interval between autosave checks.
const AUTOSAVE_POLL: Duration = Duration::from_millis(500);
/// Quiet period after the last edit before the autosave thread writes the bundle.
#[cfg(not(test))]
const AUTOSAVE_DEBOUNCE: Duration = Duration::from_secs(5);
/// Tests exercise the same autosave thread without waiting the production debounce.
#[cfg(test)]
const AUTOSAVE_DEBOUNCE: Duration = Duration::from_millis(50);
/// Longest single step the engine clock may consume. After the process is suspended (App Nap,
/// laptop sleep, a debugger break) the wall clock can jump by seconds; feeding that to the
/// engine would let a short Wait/Memo "catch up" and finish several cues in one step, so the
/// clock resumes in small, bounded increments instead.
const MAX_TICK_SECS: f64 = 0.25;

uniffi::setup_scaffolding!();
mod output;
pub use output::{OutputEvent, OutputSink};

// ---- Enum mirrors ------------------------------------------------------------------------

macro_rules! mirror_enum {
    ($dto:ident <=> $model:ident { $($v:ident),+ $(,)? }) => {
        #[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
        pub enum $dto { $($v),+ }
        impl From<$model> for $dto {
            fn from(m: $model) -> Self { match m { $($model::$v => $dto::$v),+ } }
        }
        impl From<$dto> for $model {
            fn from(d: $dto) -> Self { match d { $($dto::$v => $model::$v),+ } }
        }
    };
}

mirror_enum!(ColorDto <=> CueColor { None, Red, Orange, Yellow, Green, Cyan, Blue, Purple, Pink });
mirror_enum!(ContinueDto <=> ContinueMode { DoNotContinue, AutoContinue, AutoFollow });
mirror_enum!(CurveDto <=> FadeCurve { Linear, EqualPower, Logarithmic, SCurve });
mirror_enum!(FadeCurveShapeDto <=> FadeCurveShape { SCurve, Custom, Parametric, Linear });
mirror_enum!(FadeAudioDomainDto <=> FadeAudioDomain { Slider, Decibel, Linear });

#[derive(Debug, Clone, Copy, PartialEq, uniffi::Record)]
pub struct FadeCurvePointDto {
    pub x: f64,
    pub y: f64,
}

impl From<FadeCurvePoint> for FadeCurvePointDto {
    fn from(p: FadeCurvePoint) -> Self {
        Self { x: p.x, y: p.y }
    }
}

impl From<FadeCurvePointDto> for FadeCurvePoint {
    fn from(p: FadeCurvePointDto) -> Self {
        Self { x: p.x, y: p.y }.clamped()
    }
}

#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct FadeCurveSpecDto {
    pub shape: FadeCurveShapeDto,
    pub domain: FadeAudioDomainDto,
    pub intensity: f64,
    pub mirror_curves: bool,
    pub custom_up_points: Vec<FadeCurvePointDto>,
    pub custom_down_points: Vec<FadeCurvePointDto>,
}

impl From<FadeCurveSpec> for FadeCurveSpecDto {
    fn from(s: FadeCurveSpec) -> Self {
        Self {
            shape: s.shape.into(),
            domain: s.domain.into(),
            intensity: s.intensity,
            mirror_curves: s.mirror_curves,
            custom_up_points: s.custom_up_points.into_iter().map(Into::into).collect(),
            custom_down_points: s.custom_down_points.into_iter().map(Into::into).collect(),
        }
    }
}
mirror_enum!(GroupModeDto <=> GroupMode {
    Timeline, StartFirstAndEnter, StartFirstAndGoToNext, Playlist, Random
});
mirror_enum!(ControlActionDto <=> ControlAction { Start, Stop, Pause, Load, Reset, GoTo, Arm, Disarm, Devamp, Target });
mirror_enum!(SecondTriggerDto <=> SecondTriggerAction {
    DoNothing, Panic, Stop, HardStop, HardStopAndRestart, Devamp, PlayNext, PlayPrevious
});
mirror_enum!(KindDto <=> CueKind { Audio, Fade, Group, Wait, Control, Network, Midi, Memo });

#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum PhaseDto {
    PreWait,
    Action,
}

// ---- Records -----------------------------------------------------------------------------

#[derive(Debug, Clone, PartialEq, uniffi::Enum)]
pub enum Argument {
    Integer { value: i32 },
    Float { value: f32 },
    Text { value: String },
    Boolean { value: bool },
}

#[derive(Debug, Clone, PartialEq, uniffi::Enum)]
pub enum MidiCommand {
    NoteOn,
    NoteOff,
    ControlChange,
    ProgramChange,
    ShowControl,
}

#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct AudioPatchDto {
    pub id: String,
    pub name: String,
    pub device_name: Option<String>,
    pub channels: u16,
    pub channel_routing: Vec<u16>,
}

/// Flat cue description. Kind-specific fields are only meaningful for their kind and are
/// ignored by [`Core::update_cue`] otherwise.
#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct CueDto {
    pub id: String,
    pub parent_id: Option<String>,
    pub depth: u32,
    pub kind: KindDto,
    pub number: String,
    pub name: String,
    pub notes: String,
    pub hotkey: Option<String>,
    pub osc_trigger: Option<String>,
    pub midi_trigger: Option<u8>,
    pub trigger_channel: u8,
    pub trigger_cc: bool,
    pub color: ColorDto,
    pub armed: bool,
    pub flagged: bool,
    /// QLab's per-cue Auto-load checkbox.
    pub auto_load: bool,
    /// QLab's "Skip if disarmed": the cue is removed from the sequence when disarmed.
    pub skip_if_disarmed: bool,
    /// Read-only: the cue is prepared (Load cue / Load Last Selected) and not started since.
    pub loaded: bool,
    pub pre_wait_secs: f64,
    pub post_wait_secs: f64,
    pub continue_mode: ContinueDto,
    pub second_trigger_action: SecondTriggerDto,
    pub second_trigger_on_release: bool,
    /// Read-only: short description of the cue's target/media for list display.
    pub summary: String,
    /// Read-only: true for groups.
    pub is_group: bool,
    /// Read-only: true when required media/target is missing.
    pub broken: bool,
    /// Read-only: non-fatal configuration problems (offline device, missing destination, ...).
    pub warnings: Vec<String>,
    /// Read-only: model-side scheduled action duration. Audio cues only report an exact value
    /// when an explicit end time is set; the UI refines it from the decoded media length.
    pub scheduled_duration_secs: f64,
    // Audio
    pub file_path: Option<String>,
    pub master_db: f32,
    pub looping: bool,
    pub start_secs: f64,
    pub end_secs: Option<f64>,
    pub rate: f64,
    pub device_uid: Option<String>,
    pub pan: f32,
    pub repeats: u16,
    pub preserve_pitch: bool,
    pub trim_db: f32,
    pub integrated_fade: bool,
    pub integrated_fade_curve: CurveDto,
    pub integrated_fade_locked: bool,
    pub integrated_fade_points: Vec<FadeCurvePointDto>,
    pub audio_patch_id: Option<String>,
    /// `matrix[input_ch][output_ch]` gain in dB.
    pub level_matrix: Vec<Vec<f32>>,
    // Fade / Control target (also used by Fade)
    pub target_cue_id: Option<String>,
    // Fade / Wait
    pub duration_secs: f64,
    pub curve: CurveDto,
    pub fade_to_db: f32,
    pub fade_level_enabled: bool,
    pub fade_curve_shape: FadeCurveShapeDto,
    pub fade_audio_domain: FadeAudioDomainDto,
    pub fade_intensity: f64,
    pub fade_mirror_curves: bool,
    pub fade_custom_up_points: Vec<FadeCurvePointDto>,
    pub fade_custom_down_points: Vec<FadeCurvePointDto>,
    pub relative: bool,
    pub stop_target_when_done: bool,
    // Group
    pub group_mode: GroupModeDto,
    pub shuffle: bool,
    pub loop_playlist: bool,
    pub crossfade: bool,
    pub crossfade_secs: f64,
    pub crossfade_fade_out_curve: CurveDto,
    pub crossfade_fade_in_curve: CurveDto,
    // Control
    pub control_action: ControlActionDto,
    pub load_time: f64,
    pub assigned_number: String,
    // Network (OSC)
    pub osc_address: String,
    pub osc_host: Option<String>,
    pub osc_port: u16,
    pub arguments: Vec<Argument>,
    pub midi_destination: Option<String>,
    pub midi_command: MidiCommand,
    pub channel: u8,
    pub byte_one: u8,
    pub byte_two: u8,
    pub msc_number: String,
}

#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct RunningDto {
    pub cue_id: String,
    pub phase: PhaseDto,
    /// `0.0..=1.0`, or a negative value when the duration is indeterminate.
    pub progress: f64,
    pub paused: bool,
    /// Active (possibly shuffled) child order of a running Playlist group.
    pub playlist_order: Vec<String>,
    /// Playlist children still fading out after their successor started (crossfade overlap).
    pub fading_out: Vec<String>,
    /// True when this cue is audition/preview playback on the audition device.
    pub audition: bool,
}

/// Cheap subset of [`Snapshot`] polled while cues run: progress and the transport flags that can
/// change without an operator command. Deliberately excludes the show, so a 10 Hz refresh does
/// not clone every cue.
#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct LiveState {
    pub running: Vec<RunningDto>,
    /// Double-GO protection is currently suppressing GO (draw the red GO border).
    pub go_blocked: bool,
    pub panicking: bool,
    /// True when persisted show data differs from the last saved, opened or new baseline.
    pub is_dirty: bool,
}

fn running_dto(r: &RunningCue) -> RunningDto {
    RunningDto {
        cue_id: r.cue_id.to_string(),
        phase: match r.phase {
            Phase::PreWait => PhaseDto::PreWait,
            Phase::Action => PhaseDto::Action,
        },
        progress: r.progress().unwrap_or(-1.0),
        paused: r.paused,
        playlist_order: r.playlist_order.iter().map(|id| id.to_string()).collect(),
        fading_out: r.fading_out.iter().map(|id| id.to_string()).collect(),
        audition: r.audition,
    }
}

#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct Snapshot {
    pub title: String,
    /// All cues in tree (depth-first) order, groups included with their children.
    pub cues: Vec<CueDto>,
    pub running: Vec<RunningDto>,
    pub playhead: Option<String>,
    pub panicking: bool,
    pub can_undo: bool,
    pub can_redo: bool,
    /// True when persisted show data differs from the last saved, opened or new baseline.
    pub is_dirty: bool,
    pub active_voices: u32,
    pub audio_patches: Vec<AudioPatchDto>,
    pub arm_overrides: std::collections::HashMap<String, bool>,
    pub target_overrides: std::collections::HashMap<String, String>,
    /// Cached shuffled Playlist order per group, so the cue list can show the active order.
    pub shuffle_orders: std::collections::HashMap<String, Vec<String>>,
    pub file_path: Option<String>,
    /// Set when a load had to fall back to the backup/cache snapshot.
    pub recovery_notice: Option<String>,
    /// Set when the clock thread caught a panic and stopped ticking.
    pub engine_faulted: bool,
    // Show settings, surfaced so the UI can wire OSC listening and audition playback.
    pub osc_enabled: bool,
    pub osc_listen_port: u16,
    pub panic_duration_secs: f64,
    pub audition_device: Option<String>,
    /// Double-GO protection is currently suppressing GO (draw the red GO border).
    pub go_blocked: bool,
    pub min_go_interval_secs: f64,
    pub require_key_up_before_rearm: bool,
    pub auto_number_new_cues: bool,
    pub auto_load_new_cues: bool,
    pub lock_playhead_to_selection: bool,
    /// Post-mix peak levels reported by the frontend's audio engine, one entry per channel.
    /// Empty when nothing is playing or the frontend has not reported any meters.
    pub output_levels: Vec<f32>,
}

#[derive(Debug, thiserror::Error, uniffi::Error)]
pub enum CoreError {
    #[error("{message}")]
    Failed { message: String },
}

fn fail(e: impl std::fmt::Display) -> CoreError {
    CoreError::Failed {
        message: e.to_string(),
    }
}

// ---- Conversion --------------------------------------------------------------------------

fn parse_id(s: &str) -> Option<CueId> {
    uuid::Uuid::parse_str(s).ok().map(CueId)
}

/// Parses an optional ID, keeping "absent" (`Some(None)`) distinct from "present but invalid".
fn parse_id_opt(raw: Option<&str>) -> Option<Option<CueId>> {
    match raw {
        None => Some(None),
        Some(raw) => parse_id(raw).map(Some),
    }
}

fn parse_patch_id(s: &str) -> Option<fineq_model::PatchId> {
    uuid::Uuid::parse_str(s).ok().map(fineq_model::PatchId)
}

/// Shown in [`CueDto::fade_to_db`] when a fade cue has no level target (`target_master_db: None`,
/// a no-op fade). The DTO cannot express "unset", so [`apply_dto`] treats this value as unchanged.
const FADE_TO_DB_UNSET: f32 = -60.0;

/// Playback-rate range the macOS AVAudioPlayer path can honor.
const MIN_PLAYBACK_RATE: f64 = 0.5;
const MAX_PLAYBACK_RATE: f64 = 2.0;

fn cue_to_dto(cue: &Cue, depth: usize, parent: Option<CueId>, show: &Show) -> CueDto {
    let mut d = CueDto {
        id: cue.id.to_string(),
        parent_id: parent.map(|p| p.to_string()),
        depth: depth as u32,
        kind: cue.kind().into(),
        number: cue.number.clone(),
        name: cue.name.clone(),
        notes: cue.notes.clone(),
        hotkey: cue.triggers.hotkey.clone(),
        osc_trigger: cue.triggers.osc_trigger.clone(),
        midi_trigger: cue.triggers.midi_trigger.as_ref().map(|t| t.note_or_cc),
        trigger_channel: cue.triggers.midi_trigger.as_ref().map_or(1, |t| t.channel),
        trigger_cc: cue.triggers.midi_trigger.as_ref().is_some_and(|t| t.is_cc),
        color: cue.color.into(),
        armed: cue.armed,
        flagged: cue.flagged,
        auto_load: cue.auto_load,
        skip_if_disarmed: cue.skip_if_disarmed,
        loaded: false,
        pre_wait_secs: cue.pre_wait_secs,
        post_wait_secs: cue.post_wait_secs,
        continue_mode: cue.continue_mode.into(),
        second_trigger_action: cue.second_trigger_action.into(),
        second_trigger_on_release: cue.second_trigger_on_release,
        summary: cue.target_summary(),
        is_group: cue.is_group(),
        broken: false,
        warnings: Vec::new(),
        scheduled_duration_secs: cue.action_duration_secs().unwrap_or(0.0),
        file_path: None,
        master_db: 0.0,
        looping: false,
        start_secs: 0.0,
        end_secs: None,
        rate: 1.0,
        device_uid: None,
        pan: 0.0,
        repeats: 0,
        preserve_pitch: false,
        trim_db: 0.0,
        integrated_fade: false,
        integrated_fade_curve: CurveDto::Linear,
        integrated_fade_locked: false,
        integrated_fade_points: Vec::new(),
        audio_patch_id: None,
        level_matrix: Vec::new(),
        target_cue_id: None,
        duration_secs: 0.0,
        curve: CurveDto::EqualPower,
        fade_to_db: FADE_TO_DB_UNSET,
        fade_level_enabled: false,
        fade_curve_shape: FadeCurveShapeDto::SCurve,
        fade_audio_domain: FadeAudioDomainDto::Slider,
        fade_intensity: 1.0,
        fade_mirror_curves: true,
        fade_custom_up_points: Vec::new(),
        fade_custom_down_points: Vec::new(),
        relative: false,
        stop_target_when_done: true,
        group_mode: GroupModeDto::Timeline,
        shuffle: false,
        loop_playlist: false,
        crossfade: false,
        crossfade_secs: 3.0,
        crossfade_fade_out_curve: CurveDto::SCurve,
        crossfade_fade_in_curve: CurveDto::SCurve,
        control_action: ControlActionDto::Start,
        load_time: 0.0,
        assigned_number: String::new(),
        osc_address: String::new(),
        osc_host: None,
        osc_port: 53000,
        arguments: vec![],
        midi_destination: None,
        midi_command: MidiCommand::NoteOn,
        channel: 1,
        byte_one: 60,
        byte_two: 100,
        msc_number: String::new(),
    };
    match &cue.payload {
        CuePayload::Audio(a) => {
            d.file_path = a
                .file_path
                .as_ref()
                .map(|p| show.resolve_media_path(p).display().to_string());
            d.master_db = a.levels.master_db;
            d.looping = a.infinite_loop;
            d.start_secs = a.start_time_secs;
            d.end_secs = a.end_time_secs;
            d.rate = a.rate;
            d.pan = a.pan;
            d.device_uid = a.device_uid.clone();
            d.repeats = a.repeats;
            d.preserve_pitch = a.preserve_pitch;
            d.trim_db = a.trim_db;
            d.integrated_fade = a.integrated_fade;
            d.integrated_fade_curve = a.integrated_fade_curve.into();
            d.integrated_fade_locked = a.integrated_fade_locked;
            d.integrated_fade_points = a
                .integrated_fade_points
                .iter()
                .copied()
                .map(Into::into)
                .collect();
            d.audio_patch_id = a.patch_id.map(|id| id.to_string());
            d.level_matrix = a.levels.matrix.clone();
            d.duration_secs = cue.action_duration_secs().unwrap_or_default();
        }
        CuePayload::Fade(f) => {
            d.target_cue_id = f.target_cue_id.map(|i| i.to_string());
            d.duration_secs = f.duration_secs;
            d.curve = f.curve.into();
            d.relative = f.relative;
            d.fade_level_enabled = f.target_master_db.is_some();
            d.fade_to_db = f.target_master_db.unwrap_or(FADE_TO_DB_UNSET);
            d.fade_curve_shape = f.curve_shape.into();
            d.fade_audio_domain = f.audio_domain.into();
            d.fade_intensity = f.curve_intensity;
            d.fade_mirror_curves = f.mirror_curves;
            d.fade_custom_up_points = f.custom_up_points.iter().copied().map(Into::into).collect();
            d.fade_custom_down_points =
                f.custom_down_points.iter().copied().map(Into::into).collect();
            d.stop_target_when_done = f.stop_target_when_done;
        }
        CuePayload::Group(g) => {
            d.group_mode = g.mode.into();
            d.shuffle = g.shuffle;
            d.loop_playlist = g.loop_playlist;
            d.crossfade = g.crossfade;
            d.crossfade_secs = g.crossfade_secs;
            d.crossfade_fade_out_curve = g.crossfade_fade_out_curve.into();
            d.crossfade_fade_in_curve = g.crossfade_fade_in_curve.into();
        }
        CuePayload::Wait(w) => d.duration_secs = w.duration_secs,
        CuePayload::Control(c) => {
            d.control_action = c.action.into();
            d.load_time = c.load_time;
            d.assigned_number = c.assigned_number.clone();
            d.target_cue_id = c.target_cue_id.map(|i| i.to_string());
        }
        CuePayload::Network(n) => {
            d.osc_address = n.osc_address.clone();
            if let Some((host, port)) = &n.destination {
                d.osc_host = Some(host.clone());
                d.osc_port = *port;
            }
            d.arguments = n
                .args
                .iter()
                .map(|arg| match arg {
                    OscArg::Int(v) => Argument::Integer { value: *v },
                    OscArg::Float(v) => Argument::Float { value: *v },
                    OscArg::String(v) => Argument::Text { value: v.clone() },
                    OscArg::Bool(v) => Argument::Boolean { value: *v },
                })
                .collect();
        }
        CuePayload::Midi(m) => {
            d.midi_destination = m.destination.clone();
            (d.midi_command, d.channel, d.byte_one, d.byte_two) = match &m.message {
                MidiMessageSpec::NoteOn {
                    channel,
                    note,
                    velocity,
                } => (MidiCommand::NoteOn, *channel, *note, *velocity),
                MidiMessageSpec::NoteOff {
                    channel,
                    note,
                    velocity,
                } => (MidiCommand::NoteOff, *channel, *note, *velocity),
                MidiMessageSpec::ControlChange {
                    channel,
                    controller,
                    value,
                } => (MidiCommand::ControlChange, *channel, *controller, *value),
                MidiMessageSpec::ProgramChange { channel, program } => {
                    (MidiCommand::ProgramChange, *channel, *program, 0)
                }
                MidiMessageSpec::Msc {
                    device_id,
                    command_format,
                    command,
                    cue_number,
                } => {
                    d.msc_number = cue_number.clone();
                    (MidiCommand::ShowControl, *device_id, *command_format, *command)
                }
            };
        }
        CuePayload::Memo => {}
    }
    d
}

/// Devices reported by the frontend, used to flag offline outputs. `None` means "not reported
/// yet"; an empty set means the frontend reported that nothing is available.
#[derive(Debug, Default)]
struct OutputDevices {
    audio: Option<std::collections::HashSet<String>>,
    midi: Option<std::collections::HashSet<String>>,
}

impl OutputDevices {
    fn audio_offline(&self, device: &str) -> bool {
        self.audio
            .as_ref()
            .is_some_and(|devices| !devices.contains(device))
    }

    fn midi_offline(&self, destination: &str) -> bool {
        self.midi
            .as_ref()
            .is_some_and(|destinations| !destinations.contains(destination))
    }
}

/// QLab-style broken state for the cue list: missing media, unavailable targets and invalid
/// routing that would make a cue fail outright.
fn is_broken(cue: &Cue, show: &Show, devices: &OutputDevices) -> bool {
    let list = show.primary_cue_list();
    match &cue.payload {
        CuePayload::Audio(a) => {
            if a.file_path
                .as_ref()
                .is_none_or(|path| !show.resolve_media_path(path).is_file())
            {
                return true;
            }
            let patch = match a.patch_id {
                Some(patch_id) => match show.patches.audio.iter().find(|p| p.id == patch_id) {
                    Some(patch) => Some(patch),
                    None => return true,
                },
                None => show.patches.audio.first(),
            };
            if let Some(patch) = patch
                && (patch.channels == 0
                    || patch.channel_routing.is_empty()
                    || patch.channel_routing.len() < usize::from(patch.channels))
            {
                return true;
            }
            // An explicitly chosen output device that is gone is broken; a patch device that is
            // merely offline is a warning so patch-level changes do not mark whole cues broken.
            if let Some(device) = a.device_uid.as_deref()
                && devices.audio_offline(device)
            {
                return true;
            }
            false
        }
        CuePayload::Fade(f) => {
            // "No parameters set to fade" is broken in QLab, as is a missing target.
            if f.target_master_db.is_none() {
                return true;
            }
            f.target_cue_id
                .is_none_or(|id| list.is_none_or(|l| l.find_cue(id).is_none()))
        }
        CuePayload::Control(c) => {
            let target_missing = c
                .target_cue_id
                .is_none_or(|id| list.is_none_or(|l| l.find_cue(id).is_none()));
            if target_missing {
                return true;
            }
            if c.action == fineq_model::ControlAction::Target {
                let Some(list) = list else { return true };
                if c.assigned_number.trim().is_empty() {
                    return true;
                }
                // The new target must exist, be unique by number and not be a Fade cue.
                return match list.find_unique_by_number(&c.assigned_number) {
                    Some(cue) => matches!(cue.payload, CuePayload::Fade(_)),
                    None => true,
                };
            }
            false
        }
        CuePayload::Network(n) => {
            if !n.osc_address.starts_with('/') {
                return true;
            }
            if n
                .destination
                .as_ref()
                .is_some_and(|(host, port)| host.trim().is_empty() || *port == 0)
            {
                return true;
            }
            let patch = match n.patch_id {
                Some(patch_id) => match show.patches.network.iter().find(|p| p.id == patch_id) {
                    Some(patch) => Some(patch),
                    None => return true,
                },
                None => show.patches.network.first(),
            };
            patch.is_some_and(|p| p.host.trim().is_empty() || p.port == 0)
        }
        CuePayload::Midi(m) => match m.patch_id {
            Some(patch_id) => !show.patches.midi.iter().any(|p| p.id == patch_id),
            None => show.patches.midi.is_empty(),
        },
        CuePayload::Group(g) => g.children.iter().any(|child| is_broken(child, show, devices)),
        CuePayload::Wait(_) | CuePayload::Memo => false,
    }
}

/// Non-fatal configuration problems shown as warnings rather than broken cues.
fn cue_warnings(cue: &Cue, show: &Show, devices: &OutputDevices) -> Vec<String> {
    let mut warnings = Vec::new();
    match &cue.payload {
        CuePayload::Audio(a) => {
            if let Some(patch_id) = a.patch_id
                && let Some(patch) = show.patches.audio.iter().find(|p| p.id == patch_id)
                && let Some(device) = patch.device_name.as_deref()
                && devices.audio_offline(device)
            {
                warnings.push(format!("Audio output device “{device}” is offline."));
            }
            if let Some(device) = a.device_uid.as_deref()
                && devices.audio_offline(device)
            {
                warnings.push(format!("Audio output device “{device}” is offline."));
            }
        }
        CuePayload::Midi(m) => {
            if let Some(destination) = m.destination.as_deref() {
                if destination.trim().is_empty() {
                    warnings.push("Choose a MIDI destination.".to_owned());
                } else if devices.midi_offline(destination) {
                    warnings.push(format!("MIDI destination “{destination}” is unavailable."));
                }
            }
        }
        CuePayload::Group(_) => {
            // Group children report their own warnings in their own rows.
        }
        _ => {}
    }
    warnings
}

/// Applies editable DTO fields, validating the cue number against the rest of the list.
///
/// Returns `false` when the requested number is already used by another cue; in that case the
/// previous number is kept (all other fields still apply) so number-addressed routing can never
/// become ambiguous. A blank number is allowed (cue numbers are optional).
fn apply_dto(cue: &mut Cue, d: &CueDto, list: &CueList, show: &Show) -> bool {
    let number = d.number.trim();
    let number_accepted =
        number == cue.number || number.is_empty() || !list.is_number_taken(number, Some(cue.id));
    if number_accepted {
        cue.number = number.to_owned();
    }
    cue.name = d.name.clone();
    cue.notes = d.notes.clone();
    cue.triggers.hotkey = d.hotkey.clone();
    cue.triggers.osc_trigger = d.osc_trigger.clone();
    cue.triggers.midi_trigger = d.midi_trigger.map(|number| fineq_model::MidiTriggerSpec {
        channel: d.trigger_channel.clamp(1, 16),
        note_or_cc: number.min(127),
        is_cc: d.trigger_cc,
    });
    cue.color = d.color.into();
    cue.armed = d.armed;
    cue.flagged = d.flagged;
    cue.auto_load = d.auto_load;
    cue.skip_if_disarmed = d.skip_if_disarmed;
    cue.pre_wait_secs = d.pre_wait_secs.max(0.0);
    cue.post_wait_secs = d.post_wait_secs.max(0.0);
    cue.continue_mode = d.continue_mode.into();
    cue.second_trigger_action = d.second_trigger_action.into();
    cue.second_trigger_on_release = d.second_trigger_on_release;
    let target = d.target_cue_id.as_deref().and_then(parse_id);
    match &mut cue.payload {
        CuePayload::Audio(a) => {
            let incoming_path = d.file_path.as_ref().filter(|p| !p.is_empty()).map(PathBuf::from);
            // Snapshots expose resolved paths for the UI, but unrelated edits must not store them.
            if incoming_path != a.file_path.as_deref().map(|path| show.resolve_media_path(path)) {
                a.file_path = incoming_path;
            }
            a.levels.master_db = if d.master_db.is_finite() {
                d.master_db.clamp(-96.0, 12.0)
            } else {
                0.0
            };
            a.infinite_loop = d.looping;
            // Timing is clamped to what the audio engine can play: a negative start, an end at
            // or before the start, and rates outside 0.5x–2x would fail at playback time.
            a.start_time_secs = if d.start_secs.is_finite() {
                d.start_secs.max(0.0)
            } else {
                0.0
            };
            a.end_time_secs = d
                .end_secs
                .filter(|end| end.is_finite() && *end > a.start_time_secs);
            a.rate = if d.rate.is_finite() {
                d.rate.clamp(MIN_PLAYBACK_RATE, MAX_PLAYBACK_RATE)
            } else {
                1.0
            };
            a.pan = if d.pan.is_finite() {
                d.pan.clamp(-1.0, 1.0)
            } else {
                0.0
            };
            a.device_uid = d
                .device_uid
                .as_deref()
                .map(str::trim)
                .filter(|uid| !uid.is_empty())
                .map(str::to_owned);
            a.repeats = d.repeats;
            a.preserve_pitch = d.preserve_pitch;
            a.trim_db = if d.trim_db.is_finite() {
                d.trim_db.clamp(-60.0, 12.0)
            } else {
                0.0
            };
            a.integrated_fade = d.integrated_fade;
            a.integrated_fade_curve = d.integrated_fade_curve.into();
            a.integrated_fade_locked = d.integrated_fade_locked;
            a.integrated_fade_points = d
                .integrated_fade_points
                .iter()
                .copied()
                .map(Into::into)
                .collect();
            a.patch_id = d.audio_patch_id.as_deref().and_then(parse_patch_id);
            a.levels.matrix = d.level_matrix.clone();
        }
        CuePayload::Fade(f) => {
            f.target_cue_id = target;
            f.duration_secs = d.duration_secs.max(0.0);
            f.curve = d.curve.into();
            f.curve_shape = d.fade_curve_shape.into();
            f.audio_domain = d.fade_audio_domain.into();
            f.curve_intensity = if d.fade_intensity.is_finite() {
                d.fade_intensity.clamp(-20.0, 20.0)
            } else {
                1.0
            };
            f.mirror_curves = d.fade_mirror_curves;
            f.custom_up_points = d.fade_custom_up_points.iter().copied().map(Into::into).collect();
            f.custom_down_points =
                d.fade_custom_down_points.iter().copied().map(Into::into).collect();
            f.relative = d.relative;
            if !d.fade_level_enabled {
                f.target_master_db = None;
            } else {
                f.target_master_db = Some(if d.relative {
                    d.fade_to_db.clamp(-60.0, 60.0)
                } else {
                    d.fade_to_db.clamp(-60.0, 0.0)
                });
            }
            f.stop_target_when_done = d.stop_target_when_done;
        }
        CuePayload::Group(g) => {
            g.mode = d.group_mode.into();
            g.shuffle = d.shuffle;
            g.loop_playlist = d.loop_playlist;
            g.crossfade = d.crossfade;
            g.crossfade_secs = d.crossfade_secs.max(0.0);
            g.crossfade_fade_out_curve = d.crossfade_fade_out_curve.into();
            g.crossfade_fade_in_curve = d.crossfade_fade_in_curve.into();
        }
        CuePayload::Wait(w) => w.duration_secs = d.duration_secs.max(0.0),
        CuePayload::Control(c) => {
            c.action = d.control_action.into();
            c.load_time = d.load_time;
            c.assigned_number = d.assigned_number.clone();
            c.target_cue_id = target;
        }
        CuePayload::Network(n) => {
            n.osc_address = d.osc_address.clone();
            n.destination = d.osc_host.clone().map(|host| (host, d.osc_port));
            n.args = d
                .arguments
                .iter()
                .map(|arg| match arg {
                    Argument::Integer { value } => OscArg::Int(*value),
                    Argument::Float { value } => OscArg::Float(*value),
                    Argument::Text { value } => OscArg::String(value.clone()),
                    Argument::Boolean { value } => OscArg::Bool(*value),
                })
                .collect();
        }
        CuePayload::Midi(m) => {
            m.destination = d.midi_destination.clone();
            let channel = d.channel.clamp(1, 16);
            let (a, b) = (d.byte_one.min(127), d.byte_two.min(127));
            m.message = match d.midi_command {
                MidiCommand::NoteOn => MidiMessageSpec::NoteOn {
                    channel,
                    note: a,
                    velocity: b,
                },
                MidiCommand::NoteOff => MidiMessageSpec::NoteOff {
                    channel,
                    note: a,
                    velocity: b,
                },
                MidiCommand::ControlChange => MidiMessageSpec::ControlChange {
                    channel,
                    controller: a,
                    value: b,
                },
                MidiCommand::ProgramChange => MidiMessageSpec::ProgramChange { channel, program: a },
                MidiCommand::ShowControl => MidiMessageSpec::Msc {
                    device_id: d.channel.min(127),
                    command_format: a,
                    command: b,
                    cue_number: d.msc_number.clone(),
                },
            };
        }
        CuePayload::Memo => {}
    }
    number_accepted
}

fn new_cue(kind: CueKind, number: String, show: &Show) -> Cue {
    let name = format!("New {} cue", KindDto::from(kind).label());
    let mut cue = match kind {
        CueKind::Audio => Cue::audio(number, name, None, show.patches.default_audio_patch_id()),
        CueKind::Fade => Cue::fade(number, name, None),
        CueKind::Group => Cue::group(number, name, GroupMode::Timeline),
        CueKind::Wait => Cue::wait(number, name, 3.0),
        CueKind::Control => Cue::control(number, name, ControlAction::Start, None),
        CueKind::Network => Cue::network(number, name, show.patches.default_network_patch_id()),
        CueKind::Midi => Cue::midi(number, name, show.patches.default_midi_patch_id()),
        CueKind::Memo => Cue::memo(number, name),
    };
    cue.auto_load = show.settings.auto_load_new_cues;
    cue
}

/// Cue number for a new cue: sequential when auto-numbering is on, blank otherwise.
fn next_number(show: &Show) -> String {
    if show.settings.auto_number_new_cues {
        show.cue_lists
            .first()
            .map(|list| list.next_auto_number())
            .unwrap_or_else(|| "1".to_owned())
    } else {
        String::new()
    }
}

impl KindDto {
    fn label(self) -> &'static str {
        CueKind::from(self).label()
    }
}

// ---- Core object -------------------------------------------------------------------------

#[derive(uniffi::Object)]
pub struct Core {
    voices: output::Voices,
    engine: Arc<Mutex<Engine>>,
    /// Resolved bundle directory of the open show (`None` until first manual save).
    path: Arc<Mutex<Option<PathBuf>>>,
    stop: Arc<AtomicBool>,
    /// Set by the clock thread when `Engine::tick` panicked.
    faulted: Arc<AtomicBool>,
    /// Engine revision last written by a manual save or autosave.
    saved_revision: Arc<Mutex<Option<u64>>>,
    /// Serializes bundle writes between manual saves and the autosave thread.
    persist: Arc<Mutex<()>>,
    recovery: Mutex<Option<String>>,
    broken: Mutex<BrokenCache>,
    /// Output devices recently reported by the frontend, used for offline warnings.
    devices: Mutex<OutputDevices>,
    /// Post-mix peak levels last reported by the frontend's audio engine.
    levels: Mutex<Vec<f32>>,
}

#[derive(Default)]
struct BrokenCache {
    revision: Option<u64>,
    computed_at: Option<Instant>,
    flags: HashMap<CueId, CueDtoHealth>,
}

fn lock<T>(m: &Mutex<T>) -> MutexGuard<'_, T> {
    m.lock().unwrap_or_else(|e| e.into_inner())
}

/// Clock step fed to [`Engine::tick`], bounded so a suspension cannot skip cue timings.
fn frame_dt(elapsed: Duration) -> f64 {
    elapsed.as_secs_f64().min(MAX_TICK_SECS)
}

impl Drop for Core {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Relaxed);
    }
}

#[uniffi::export]
impl Core {
    /// Creates a core with a starter demo show and starts the engine clock thread.
    #[uniffi::constructor]
    pub fn new() -> Arc<Self> {
        Self::spawn(Engine::new(Show::starter_template()), Default::default())
    }

    #[uniffi::constructor]
    pub fn live(sink: Box<dyn OutputSink>) -> Arc<Self> {
        let sink: Arc<dyn OutputSink> = sink.into();
        let voices = output::Voices::default();
        let engine = Engine::with_backends(
            Show::new("Untitled Show"),
            Box::new(output::Audio {
                sink: sink.clone(),
                voices: voices.clone(),
                token: 0,
            }),
            Box::new(output::Control(sink)),
        );
        Self::spawn(engine, voices)
    }

    pub fn audio_finished(&self, id: String, token: u64) {
        let Some(id) = parse_id(&id) else { return };
        let mut voices = lock(&self.voices);
        if voices.get(&id) == Some(&token) {
            voices.remove(&id);
        }
    }

    pub fn osc_addresses(&self, packet: Vec<u8>) -> Vec<String> {
        if packet.len() > 4096 {
            return vec![];
        }
        fineq_io::proto::decode_osc_packet(&packet)
            .into_iter()
            .map(|m| m.address)
            .collect()
    }
}

impl Core {
    fn spawn(engine: Engine, voices: output::Voices) -> Arc<Self> {
        let engine = Arc::new(Mutex::new(engine));
        let stop = Arc::new(AtomicBool::new(false));
        let faulted = Arc::new(AtomicBool::new(false));
        let path: Arc<Mutex<Option<PathBuf>>> = Arc::new(Mutex::new(None));
        let saved_revision: Arc<Mutex<Option<u64>>> = Arc::new(Mutex::new(None));
        let persist = Arc::new(Mutex::new(()));

        {
            let engine = Arc::clone(&engine);
            let stop = Arc::clone(&stop);
            let faulted = Arc::clone(&faulted);
            std::thread::Builder::new()
                .name("fineq-clock".into())
                .spawn(move || {
                    let mut last = Instant::now();
                    while !stop.load(Ordering::Relaxed) {
                        std::thread::sleep(Duration::from_millis(5));
                        let now = Instant::now();
                        let dt = frame_dt(now.duration_since(last));
                        last = now;
                        // A panic in cue timing must not silently kill the clock: record the
                        // fault, stop all audio, surface it to the UI and stop ticking.
                        let result = catch_unwind(AssertUnwindSafe(|| lock(&engine).tick(dt)));
                        if result.is_err() {
                            faulted.store(true, Ordering::SeqCst);
                            let _ = catch_unwind(AssertUnwindSafe(|| lock(&engine).hard_stop()));
                            break;
                        }
                    }
                })
                .expect("spawn clock thread");
        }

        {
            // Autosave: after the show has been manually saved at least once, debounce edits
            // and periodically write the bundle outside the engine lock.
            let engine = Arc::clone(&engine);
            let stop = Arc::clone(&stop);
            let path = Arc::clone(&path);
            let saved_revision = Arc::clone(&saved_revision);
            let persist = Arc::clone(&persist);
            std::thread::Builder::new()
                .name("fineq-autosave".into())
                .spawn(move || {
                    let mut last_revision = lock(&engine).revision();
                    let mut dirty_since = Instant::now();
                    while !stop.load(Ordering::Relaxed) {
                        std::thread::sleep(AUTOSAVE_POLL);
                        if stop.load(Ordering::Relaxed) {
                            break;
                        }
                        let revision = lock(&engine).revision();
                        if revision != last_revision {
                            last_revision = revision;
                            dirty_since = Instant::now();
                        }
                        if lock(&path).is_none() {
                            continue;
                        }
                        let already_saved = *lock(&saved_revision) == Some(revision);
                        if already_saved || dirty_since.elapsed() < AUTOSAVE_DEBOUNCE {
                            continue;
                        }

                        // Serialize the whole read/write/adopt with manual Save/Open/New.
                        // Re-read path and revision under the lock: another command may have
                        // replaced the show or saved while this thread was waiting.
                        let _guard = lock(&persist);
                        let dir = match lock(&path).clone() {
                            Some(dir) => dir,
                            None => {
                                last_revision = lock(&engine).revision();
                                dirty_since = Instant::now();
                                continue;
                            }
                        };
                        let (revision, show) = {
                            let e = lock(&engine);
                            let revision = e.revision();
                            if revision != last_revision {
                                last_revision = revision;
                                dirty_since = Instant::now();
                                continue;
                            }
                            if *lock(&saved_revision) == Some(revision) {
                                continue;
                            }
                            (revision, e.show.clone())
                        };
                        let Ok((saved_dir, persisted)) = save_bundle_with_show(&dir, &show)
                        else {
                            dirty_since = Instant::now();
                            continue;
                        };
                        {
                            let mut e = lock(&engine);
                            if e.revision() == revision {
                                e.adopt_saved(persisted);
                            } else {
                                // An edit raced the write: keep the live show dirty and
                                // remember the document that actually hit disk.
                                e.mark_saved_as(&show, persisted);
                            }
                            *lock(&saved_revision) = Some(revision);
                        }
                        *lock(&path) = Some(saved_dir);
                        dirty_since = Instant::now();
                    }
                })
                .expect("spawn autosave thread");
        }

        Arc::new(Self {
            engine,
            path,
            stop,
            faulted,
            saved_revision,
            persist,
            recovery: Mutex::new(None),
            broken: Mutex::new(BrokenCache::default()),
            devices: Mutex::new(OutputDevices::default()),
            levels: Mutex::new(Vec::new()),
            voices,
        })
    }

    fn is_faulted(&self) -> bool {
        self.faulted.load(Ordering::SeqCst)
    }

    fn ensure_save_allowed(&self) -> Result<(), CoreError> {
        if self.is_faulted() {
            return Err(fail(
                "The playback engine stopped after an internal error. Saving is disabled to \
                 protect the show; restart fineQ to continue.",
            ));
        }
        Ok(())
    }

    /// Returns cached `broken` and `warnings` flags, recomputing (outside the engine lock) only
    /// when the show changed or the short TTL elapsed.
    fn broken_flags(&self, revision: u64, show: Option<&Show>) -> HashMap<CueId, CueDtoHealth> {
        {
            let cache = lock(&self.broken);
            if cache.revision == Some(revision)
                && cache
                    .computed_at
                    .is_some_and(|at| at.elapsed() < BROKEN_CACHE_TTL)
            {
                return cache.flags.clone();
            }
        }
        let Some(show) = show else {
            return HashMap::new();
        };
        let devices = {
            let devices = lock(&self.devices);
            OutputDevices {
                audio: devices.audio.clone(),
                midi: devices.midi.clone(),
            }
        };
        let Some(list) = show.primary_cue_list() else {
            return HashMap::new();
        };
        let flags: HashMap<CueId, CueDtoHealth> = list
            .flatten_all()
            .iter()
            .map(|entry| {
                (
                    entry.cue.id,
                    CueDtoHealth {
                        broken: is_broken(entry.cue, show, &devices),
                        warnings: cue_warnings(entry.cue, show, &devices),
                    },
                )
            })
            .collect();
        *lock(&self.broken) = BrokenCache {
            revision: Some(revision),
            computed_at: Some(Instant::now()),
            flags: flags.clone(),
        };
        flags
    }

    /// Recomputes the derived broken set and publishes it to the engine before a transport
    /// command, so a cue that just lost its media cannot still fire.
    fn sync_blocked(&self) {
        let (revision, show) = {
            let e = lock(&self.engine);
            (e.revision(), e.show.clone())
        };
        let flags = self.broken_flags(revision, Some(&show));
        let blocked: HashSet<CueId> = flags
            .iter()
            .filter(|(_, health)| health.broken)
            .map(|(id, _)| *id)
            .collect();
        lock(&self.engine).set_blocked(blocked);
    }
}

#[derive(Debug, Clone, Default, PartialEq)]
struct CueDtoHealth {
    broken: bool,
    warnings: Vec<String>,
}

#[uniffi::export]
impl Core {
    pub fn snapshot(&self) -> Snapshot {
        // Copy only what the UI needs while holding the engine lock. Filesystem checks and
        // DTO construction happen after the lock is released.
        let (revision, show, running, playhead, panicking, can_undo, can_redo, is_dirty, active_voices, audio_patches, arm_overrides, target_overrides, shuffle_orders, loaded, go_blocked) = {
            let e = lock(&self.engine);
            let running: Vec<RunningDto> = e.running().iter().map(running_dto).collect();
            let audio_patches = e
                .show
                .patches
                .audio
                .iter()
                .map(|patch| AudioPatchDto {
                    id: patch.id.to_string(),
                    name: patch.name.clone(),
                    device_name: patch.device_name.clone(),
                    channels: patch.channels,
                    channel_routing: patch.channel_routing.clone(),
                })
                .collect();
            let arm_overrides = e
                .arm_overrides
                .iter()
                .map(|(id, v)| (id.to_string(), *v))
                .collect();
            let target_overrides = e
                .target_overrides
                .iter()
                .map(|(id, v)| (id.to_string(), v.to_string()))
                .collect();
            let shuffle_orders = e
                .shuffle_orders()
                .iter()
                .map(|(id, order)| {
                    (
                        id.to_string(),
                        order.iter().map(|cue| cue.to_string()).collect::<Vec<_>>(),
                    )
                })
                .collect();
            (
                e.revision(),
                e.show.clone(),
                running,
                e.playhead.map(|p| p.to_string()),
                e.is_panicking(),
                e.can_undo(),
                e.can_redo(),
                e.is_dirty(),
                e.active_voice_count() as u32,
                audio_patches,
                arm_overrides,
                target_overrides,
                shuffle_orders,
                e.loaded_ids().into_iter().collect::<std::collections::HashSet<_>>(),
                e.go_blocked(),
            )
        };

        // Publish the derived broken set so GO and sequence continues treat broken cues like
        // QLab: never execute the action, but keep the sequence's timing.
        let broken_flags = self.broken_flags(revision, Some(&show));
        let broken_set: HashSet<CueId> = broken_flags
            .iter()
            .filter(|(_, health)| health.broken)
            .map(|(id, _)| *id)
            .collect();
        lock(&self.engine).set_blocked(broken_set);

        let broken = broken_flags;
        let cues = show
            .primary_cue_list()
            .map(|list| {
                list.flatten_all()
                    .iter()
                    .map(|f| {
                        let mut dto = cue_to_dto(f.cue, f.depth, f.parent_group, &show);
                        dto.loaded = loaded.contains(&f.cue.id);
                        if let Some(health) = broken.get(&f.cue.id) {
                            dto.broken = health.broken;
                            dto.warnings = health.warnings.clone();
                        }
                        dto
                    })
                    .collect()
            })
            .unwrap_or_default();

        Snapshot {
            title: show.title.clone(),
            cues,
            running,
            playhead,
            panicking,
            can_undo,
            can_redo,
            is_dirty,
            active_voices,
            audio_patches,
            arm_overrides,
            target_overrides,
            shuffle_orders,
            file_path: lock(&self.path).as_ref().map(|p| p.display().to_string()),
            recovery_notice: lock(&self.recovery).clone(),
            engine_faulted: self.is_faulted(),
            osc_enabled: show.settings.osc_enabled,
            osc_listen_port: show.settings.osc_listen_port,
            panic_duration_secs: show.settings.panic_duration_secs,
            audition_device: show.settings.audition_device_uid.clone(),
            go_blocked,
            min_go_interval_secs: show.settings.min_go_interval_secs,
            require_key_up_before_rearm: show.settings.require_key_up_before_rearm,
            auto_number_new_cues: show.settings.auto_number_new_cues,
            auto_load_new_cues: show.settings.auto_load_new_cues,
            lock_playhead_to_selection: show.settings.lock_playhead_to_selection,
            output_levels: lock(&self.levels).clone(),
        }
    }

    /// Cheap subset of [`Core::snapshot`] for high-frequency (progress-only) UI polling.
    ///
    /// Takes the engine lock for a short read and never clones the show or rebuilds cue DTOs,
    /// so a 10 Hz refresh cannot cost what a full snapshot does.
    pub fn live_state(&self) -> LiveState {
        let e = lock(&self.engine);
        LiveState {
            running: e.running().iter().map(running_dto).collect(),
            go_blocked: e.go_blocked(),
            panicking: e.is_panicking(),
            is_dirty: e.is_dirty(),
        }
    }

    // Transport
    pub fn go(&self) {
        self.sync_blocked();
        lock(&self.engine).go();
    }

    /// GO from the keyboard or GO button, honoring the "require a key up" setting.
    /// Returns `true` when the GO fired.
    pub fn key_go(&self) -> bool {
        self.sync_blocked();
        lock(&self.engine).key_go()
    }

    /// The GO key/button was released; re-arm the next GO.
    pub fn rearm_go(&self) {
        lock(&self.engine).rearm_go();
    }

    pub fn go_if_on_standby(&self, cue_id: String) {
        let Some(id) = parse_id(&cue_id) else { return };
        self.sync_blocked();
        let mut engine = lock(&self.engine);
        if engine.playhead == Some(id) {
            engine.go();
        }
    }

    /// Keyboard GO: fires only when `cue_id` is still the standby cue (stale display guard)
    /// and honors the key-up re-arm setting. Returns `true` when the GO fired.
    pub fn key_go_if_on_standby(&self, cue_id: String) -> bool {
        let Some(id) = parse_id(&cue_id) else {
            return false;
        };
        self.sync_blocked();
        let mut engine = lock(&self.engine);
        if engine.playhead == Some(id) {
            engine.key_go()
        } else {
            false
        }
    }
    pub fn panic(&self) {
        lock(&self.engine).panic();
    }
    pub fn hard_stop(&self) {
        lock(&self.engine).hard_stop();
    }
    /// Workspace Stop All: immediate hard stop (no panic fade).
    pub fn stop_all(&self) {
        lock(&self.engine).stop_all();
    }
    /// Workspace Reset All: hard stop, drop temporary state, rewind and load the first cue.
    pub fn reset_all(&self) {
        lock(&self.engine).reset_all();
    }
    pub fn pause_all(&self) {
        lock(&self.engine).pause_all();
    }
    pub fn resume_all(&self) {
        lock(&self.engine).resume_all();
    }
    pub fn set_playhead(&self, cue_id: Option<String>) {
        match cue_id {
            // An explicit clear is honored.
            None => lock(&self.engine).set_playhead(None),
            // Ignore unparsable IDs instead of clearing the current standby.
            Some(raw) => {
                if let Some(id) = parse_id(&raw) {
                    lock(&self.engine).set_playhead(Some(id));
                }
            }
        }
    }
    pub fn playhead_next(&self) {
        lock(&self.engine).playhead_next();
    }
    pub fn playhead_prev(&self) {
        lock(&self.engine).playhead_prev();
    }
    pub fn playhead_next_sequence(&self) {
        lock(&self.engine).playhead_next_sequence();
    }
    pub fn playhead_prev_sequence(&self) {
        lock(&self.engine).playhead_prev_sequence();
    }
    pub fn start_cue(&self, cue_id: String) {
        if let Some(id) = parse_id(&cue_id) {
            self.sync_blocked();
            lock(&self.engine).start_cue(id);
        }
    }
    pub fn preview(&self, cue_id: String) {
        if let Some(id) = parse_id(&cue_id) {
            self.sync_blocked();
            lock(&self.engine).preview(id);
        }
    }

    /// Audition playback on the show's audition device (⌥V). Never moves the playhead.
    pub fn audition_cue(&self, cue_id: String) {
        if let Some(id) = parse_id(&cue_id) {
            self.sync_blocked();
            lock(&self.engine).audition(id);
        }
    }

    /// Loads a cue (and its audio) to `time` without starting it or moving the playhead.
    pub fn load_cue(&self, cue_id: String, time: f64) {
        if let Some(id) = parse_id(&cue_id) {
            lock(&self.engine).load_cue(id, time);
        }
    }

    /// Stops the cue, drops the loaded position and reverts temporary Arm/Target changes.
    pub fn reset_cue(&self, cue_id: String) {
        if let Some(id) = parse_id(&cue_id) {
            lock(&self.engine).reset_cue(id);
        }
    }

    /// Moves the playhead to a cue without starting it.
    pub fn goto_cue(&self, cue_id: String) {
        if let Some(id) = parse_id(&cue_id) {
            lock(&self.engine).goto_cue(id);
        }
    }

    /// Panics one cue (`S`): fades its audio out, stops non-audio descendants.
    pub fn panic_cue(&self, cue_id: String) {
        if let Some(id) = parse_id(&cue_id) {
            lock(&self.engine).panic_cue(id);
        }
    }

    /// Handles one inbound OSC packet: standard remote-control commands (`/go`, `/panic`,
    /// `/stop`, `/pause`, `/resume`, `/reset`, `/playhead/next|previous`, `/cue/N/start|stop`)
    /// and custom per-cue triggers. Returns `true` when the packet triggered anything.
    pub fn handle_osc_packet(&self, packet: Vec<u8>) -> bool {
        if packet.len() > 4096 {
            return false;
        }
        let addresses: Vec<String> = fineq_io::proto::decode_osc_packet(&packet)
            .into_iter()
            .map(|message| message.address)
            .collect();
        self.sync_blocked();
        let mut engine = lock(&self.engine);
        let mut handled = false;
        for address in addresses {
            handled |= engine.handle_osc_address(&address);
        }
        handled
    }

    // Show settings used by the UI and by ShowInput/ShowOutput.
    pub fn set_osc_enabled(&self, enabled: bool) {
        lock(&self.engine).edit(|show| show.settings.osc_enabled = enabled);
    }

    pub fn set_osc_listen_port(&self, port: u16) {
        lock(&self.engine).edit(|show| show.settings.osc_listen_port = port);
    }

    pub fn set_audition_device(&self, uid: Option<String>) {
        lock(&self.engine).edit(|show| {
            show.settings.audition_device_uid =
                uid.map(|uid| uid.trim().to_owned()).filter(|uid| !uid.is_empty());
        });
    }

    pub fn set_panic_duration(&self, seconds: f64) {
        lock(&self.engine).edit(|show| {
            show.settings.panic_duration_secs =
                if seconds.is_finite() { seconds.clamp(0.0, 60.0) } else { 1.0 };
        });
    }

    pub fn set_min_go_interval(&self, seconds: f64) {
        lock(&self.engine).edit(|show| {
            show.settings.min_go_interval_secs =
                if seconds.is_finite() { seconds.clamp(0.0, 60.0) } else { 0.0 };
        });
    }

    pub fn set_require_key_up_before_rearm(&self, required: bool) {
        lock(&self.engine).edit(|show| show.settings.require_key_up_before_rearm = required);
        lock(&self.engine).rearm_go();
    }

    pub fn set_auto_number_new_cues(&self, enabled: bool) {
        lock(&self.engine).edit(|show| show.settings.auto_number_new_cues = enabled);
    }

    pub fn set_auto_load_new_cues(&self, enabled: bool) {
        lock(&self.engine).edit(|show| show.settings.auto_load_new_cues = enabled);
    }

    pub fn set_lock_playhead_to_selection(&self, locked: bool) {
        lock(&self.engine).edit(|show| show.settings.lock_playhead_to_selection = locked);
    }

    /// Records the output devices the frontend currently sees so broken/warning checks can
    /// flag offline devices and unavailable MIDI destinations. Call after device changes.
    pub fn report_output_devices(&self, audio_device_uids: Vec<String>, midi_destinations: Vec<String>) {
        let devices = OutputDevices {
            audio: Some(audio_device_uids.into_iter().collect()),
            midi: Some(midi_destinations.into_iter().collect()),
        };
        *lock(&self.devices) = devices;
        *lock(&self.broken) = BrokenCache::default();
    }

    /// Records the post-mix peak levels (linear amplitude) the frontend's audio engine measured.
    /// Values are clamped to `0...1` for display; an empty list clears the meters. The UI polls
    /// the snapshot, so this is a cheap write into a small buffer, not an event stream.
    pub fn report_output_levels(&self, levels: Vec<f32>) {
        let mut sanitized: Vec<f32> = levels
            .into_iter()
            .take(32)
            .map(|level| {
                if level.is_finite() {
                    level.clamp(0.0, 1.0)
                } else {
                    0.0
                }
            })
            .collect();
        if sanitized.iter().all(|&level| level == 0.0) {
            sanitized.clear();
        }
        *lock(&self.levels) = sanitized;
    }
    pub fn stop_cue(&self, cue_id: String) {
        if let Some(id) = parse_id(&cue_id) {
            lock(&self.engine).stop_cue(id);
        }
    }
    pub fn pause_cue(&self, cue_id: String) {
        if let Some(id) = parse_id(&cue_id) {
            lock(&self.engine).pause_cue(id);
        }
    }
    pub fn resume_cue(&self, cue_id: String) {
        if let Some(id) = parse_id(&cue_id) {
            lock(&self.engine).resume_cue(id);
        }
    }
    pub fn toggle_pause(&self, cue_id: String) {
        if let Some(id) = parse_id(&cue_id) {
            lock(&self.engine).toggle_pause(id);
        }
    }

    /// Applies the cue's second-trigger action on trigger release (hotkey/MIDI note off).
    pub fn release_cue(&self, cue_id: String) {
        if let Some(id) = parse_id(&cue_id) {
            lock(&self.engine).release_cue(id);
        }
    }

    // Editing
    pub fn add_child(&self, parent: String, kind: KindDto) -> Option<String> {
        let parent = parse_id(&parent)?;
        let mut engine = lock(&self.engine);
        if !engine.cue(parent)?.is_group() {
            return None;
        }
        engine.edit(|show| {
            let cue = new_cue(kind.into(), next_number(show), show);
            let id = cue.id.to_string();
            show.cue_lists[0].insert_cue(Some(parent), usize::MAX, cue).ok()?;
            Some(id)
        })
    }

    /// Adds a cue after `after_id` (or at the end) and returns the new cue's id.
    pub fn add_cue(&self, kind: KindDto, after_id: Option<String>) -> String {
        let anchor = after_id.as_deref().and_then(parse_id);
        let mut e = lock(&self.engine);
        let id = e.edit(|show| {
            let number = next_number(show);
            let cue = new_cue(kind.into(), number, show);
            let id = cue.id;
            show.cue_lists[0].insert_after(anchor, cue);
            id
        });
        if e.playhead.is_none() {
            e.set_playhead(Some(id));
        }
        id.to_string()
    }

    /// Adds a Control cue with `action` preset after `after_id` (or at the end), in a single
    /// undo step. The UI exposes one command per transport action so creating a Stop cue does
    /// not require adding a generic Control cue and then editing its action.
    pub fn add_control_cue(&self, action: ControlActionDto, after_id: Option<String>) -> String {
        let anchor = after_id.as_deref().and_then(parse_id);
        let action = ControlAction::from(action);
        let mut e = lock(&self.engine);
        let id = e.edit(|show| {
            let number = next_number(show);
            let mut cue = new_cue(CueKind::Control, number, show);
            cue.name = format!("New {} cue", action.label());
            if let CuePayload::Control(control) = &mut cue.payload {
                control.action = action;
            }
            let id = cue.id;
            show.cue_lists[0].insert_after(anchor, cue);
            id
        });
        if e.playhead.is_none() {
            e.set_playhead(Some(id));
        }
        id.to_string()
    }

    pub fn add_audio_cues(&self, paths: Vec<String>, after_id: Option<String>) -> Option<String> {
        self.add_audio_cues_in(None, paths, after_id)
    }

    /// True for a cue with non-default content or a changed cue number.
    pub fn cue_needs_delete_confirmation(&self, cue_id: String) -> bool {
        let Some(id) = parse_id(&cue_id) else { return true };
        let engine = lock(&self.engine);
        let Some(cue) = engine.cue(id) else { return true };
        let mut empty = new_cue(cue.kind(), cue.number.clone(), &engine.show);
        empty.id = id;
        if let (CuePayload::Control(control), CuePayload::Control(default)) =
            (&cue.payload, &mut empty.payload)
        {
            default.action = control.action;
            if control.action != ControlAction::Start || cue.name == "New Start cue" {
                empty.name = format!("New {} cue", control.action.label());
            }
        }
        *cue != empty || engine.cue_was_renumbered(id, &cue.number)
    }

    /// Adds one Audio cue per dropped file in a single undo step.
    ///
    /// `parent_id` inserts the batch as children of that Group (appended in drop order);
    /// otherwise cues are inserted after `after_id` in `after_id`'s own container, or at the
    /// end of the root list. Returns the first new cue's id. An unknown or non-Group parent,
    /// or an empty path list, is rejected without editing the show.
    pub fn add_audio_cues_in(
        &self,
        parent_id: Option<String>,
        paths: Vec<String>,
        after_id: Option<String>,
    ) -> Option<String> {
        if paths.is_empty() {
            return None;
        }
        let parent = match parent_id.as_deref() {
            Some(raw) => Some(parse_id(raw)?),
            None => None,
        };
        let mut e = lock(&self.engine);
        if let Some(group) = parent
            && !e.cue(group)?.is_group()
        {
            return None;
        }
        // A root-level batch keeps the anchor's own container (dropping after a group child
        // must insert siblings, not top-level cues). Group drops always append to the group.
        let mut anchor = match (parent, after_id.as_deref().and_then(parse_id)) {
            (None, Some(anchor)) if e.show.cue_lists[0].locate(anchor).is_some() => Some(anchor),
            _ => None,
        };
        let inserted_as_root = parent.is_none();
        let first = e.edit(|show| {
            let mut first = None;
            for path in paths {
                let number = next_number(show);
                let mut cue = new_cue(CueKind::Audio, number, show);
                cue.name = Path::new(&path)
                    .file_stem()
                    .and_then(|stem| stem.to_str())
                    .unwrap_or("Audio")
                    .to_owned();
                if let CuePayload::Audio(audio) = &mut cue.payload {
                    audio.file_path = Some(path.into());
                }
                let id = cue.id;
                match parent {
                    // The UI validates the Group before importing; if the tree changed in the
                    // meantime, stop instead of silently placing the cue somewhere else.
                    Some(group) => {
                        let inserted = show.cue_lists[0]
                            .insert_cue(Some(group), usize::MAX, cue)
                            .is_ok();
                        if !inserted {
                            return first;
                        }
                    }
                    None => {
                        show.cue_lists[0].insert_after(anchor, cue);
                        anchor = Some(id);
                    }
                }
                first.get_or_insert(id);
            }
            first
        });
        if inserted_as_root && e.playhead.is_none() {
            e.set_playhead(first);
        }
        first.map(|id| id.to_string())
    }

    pub fn delete_cue(&self, cue_id: String) {
        if let Some(id) = parse_id(&cue_id) {
            lock(&self.engine).edit(|s| {
                s.cue_lists[0].remove_cue(id);
            });
        }
    }

    /// Moves a cue up (`-1`) or down (`+1`) within its parent.
    pub fn move_cue(&self, cue_id: String, delta: i32) {
        if let Some(id) = parse_id(&cue_id) {
            lock(&self.engine).edit(|s| {
                s.cue_lists[0].nudge_cue(id, delta as isize);
            });
        }
    }

    /// Moves a batch of cues to a new position in one undo step (cue drag and multi-select).
    ///
    /// `parent_id = None` means the root list. `before_id` is a sibling cue in that parent: the
    /// block is inserted immediately before it, or appended when `None` (a drop on a Group row
    /// sends the group as `parent_id` and no `before_id`). An invalid request, or one that asks
    /// for a position the cues already occupy, changes nothing and adds no undo step.
    /// Returns the number of cues whose parent or index actually changed.
    ///
    /// UniFFI has no `usize` type, so the count crosses the bridge as `u64`.
    pub fn move_cues(
        &self,
        cue_ids: Vec<String>,
        parent_id: Option<String>,
        before_id: Option<String>,
    ) -> u64 {
        let Some(parent) = parse_id_opt(parent_id.as_deref()) else {
            return 0;
        };
        let Some(before) = parse_id_opt(before_id.as_deref()) else {
            return 0;
        };
        let mut ids = Vec::with_capacity(cue_ids.len());
        for raw in &cue_ids {
            match parse_id(raw) {
                Some(id) => ids.push(id),
                None => return 0,
            }
        }
        if ids.is_empty() {
            return 0;
        }
        let mut e = lock(&self.engine);
        let would_move = match e.show.cue_lists.first() {
            Some(list) => match list.plan_move_cues(&ids, parent, before) {
                Ok(count) => count,
                Err(_) => return 0,
            },
            None => return 0,
        };
        if would_move == 0 {
            return 0;
        }
        e.edit(|show| {
            show.cue_lists
                .first_mut()
                .and_then(|list| list.move_cues(&ids, parent, before).ok())
                .map_or(0, |count| count as u64)
        })
    }

    /// Applies edited fields; a no-op (and no undo entry) when nothing changed.
    ///
    /// Returns `false` when a changed cue number is already used. The previous
    /// number is kept in that case; the rest of the edit still applies.
    pub fn update_cue(&self, dto: CueDto) -> bool {
        let Some(id) = parse_id(&dto.id) else {
            return false;
        };
        let mut e = lock(&self.engine);
        let Some(current) = e.cue(id) else {
            return false;
        };
        let mut updated = current.clone();
        let number_accepted = {
            let list = &e.show.cue_lists[0];
            apply_dto(&mut updated, &dto, list, &e.show)
        };
        if &updated == current {
            return number_accepted;
        }
        e.edit(|s| {
            if let Some(c) = s.cue_lists[0].find_cue_mut(id) {
                *c = updated;
            }
        });
        number_accepted
    }

    /// Duplicates a cue subtree, regenerates IDs, remaps internal targets and returns the new
    /// cue's ID. Deep-cloned on the model so slices, patch IDs and all other fields survive.
    pub fn duplicate_cue(&self, cue_id: String) -> Option<String> {
        let id = parse_id(&cue_id)?;
        let mut e = lock(&self.engine);
        if e.cue(id).is_none() {
            return None;
        }
        let new_id = e.edit(|show| {
            show.cue_lists
                .first_mut()
                .and_then(|list| list.duplicate_cue(id))
        })?;
        Some(new_id.to_string())
    }

    pub fn set_title(&self, title: String) {
        lock(&self.engine).edit(|s| s.title = title);
    }

    pub fn undo(&self) -> bool {
        lock(&self.engine).undo()
    }
    pub fn redo(&self) -> bool {
        lock(&self.engine).redo()
    }

    // Persistence
    pub fn save(&self, path: String) -> Result<(), CoreError> {
        self.ensure_save_allowed()?;
        let p = PathBuf::from(path);
        // Holding persist across read/write/adopt keeps autosave, Open and New from
        // interleaving an older show or baseline over this save.
        let _guard = lock(&self.persist);
        let (show, revision) = {
            let e = lock(&self.engine);
            (e.show.clone(), e.revision())
        };
        let (dir, persisted) = save_bundle_with_show(&p, &show).map_err(fail)?;
        {
            let mut e = lock(&self.engine);
            if e.revision() == revision {
                // Adopt the exact normalized document written to disk, including
                // bundle-relative media paths, without repeating media I/O under the lock.
                e.adopt_saved(persisted);
            } else {
                e.mark_saved_as(&show, persisted);
            }
            *lock(&self.path) = Some(dir);
            *lock(&self.saved_revision) = Some(revision);
            *lock(&self.recovery) = None;
        }
        Ok(())
    }

    /// Saves to the path used by the last `save`/`open`.
    pub fn save_current(&self) -> Result<(), CoreError> {
        self.ensure_save_allowed()?;
        let _guard = lock(&self.persist);
        let dir = lock(&self.path)
            .clone()
            .ok_or_else(|| fail("no file path chosen yet"))?;
        let (show, revision) = {
            let e = lock(&self.engine);
            (e.show.clone(), e.revision())
        };
        let (dir, persisted) = save_bundle_with_show(&dir, &show).map_err(fail)?;
        {
            let mut e = lock(&self.engine);
            if e.revision() == revision {
                e.adopt_saved(persisted);
            } else {
                e.mark_saved_as(&show, persisted);
            }
            *lock(&self.path) = Some(dir);
            *lock(&self.saved_revision) = Some(revision);
            *lock(&self.recovery) = None;
        }
        Ok(())
    }

    pub fn open(&self, path: String) -> Result<(), CoreError> {
        let _guard = lock(&self.persist);
        let loaded = load_bundle(Path::new(&path)).map_err(fail)?;
        if loaded.show.primary_cue_list().is_none() {
            return Err(fail("The show has no cue list."));
        }
        let notice = loaded.recovery_notice();
        let bundle_dir = loaded.bundle_dir;
        let mut engine = lock(&self.engine);
        engine.replace_show(loaded.show);
        let revision = engine.revision();
        *lock(&self.path) = Some(bundle_dir);
        *lock(&self.saved_revision) = Some(revision);
        *lock(&self.recovery) = notice;
        Ok(())
    }

    pub fn new_show(&self) {
        let _guard = lock(&self.persist);
        let mut engine = lock(&self.engine);
        engine.replace_show(Show::new("Untitled Show"));
        let revision = engine.revision();
        *lock(&self.path) = None;
        *lock(&self.saved_revision) = Some(revision);
        *lock(&self.recovery) = None;
    }

    /// Converts a `.musicue` workspace archive into a `.fineq` bundle and opens it in this core.
    pub fn import_musicue(
        &self,
        source_path: String,
        destination_path: String,
    ) -> Result<MusicueImportResultDto, CoreError> {
        let _guard = lock(&self.persist);
        let imported = convert_musicue(Path::new(&source_path), Path::new(&destination_path))
            .map_err(fail)?;
        let summary = MusicueImportResultDto::from(&imported);
        let mut engine = lock(&self.engine);
        engine.replace_show(imported.show);
        if let Some(standby) = imported.standby_cue_id {
            engine.set_playhead(Some(standby));
        }
        let revision = engine.revision();
        *lock(&self.path) = Some(imported.bundle_dir);
        *lock(&self.saved_revision) = Some(revision);
        *lock(&self.recovery) = None;
        Ok(summary)
    }

    /// Dismisses the "Recovered from backup" banner.
    pub fn clear_recovery_notice(&self) {
        *lock(&self.recovery) = None;
    }
}

#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct MusicuePreviewCueDto {
    pub id: i32,
    pub depth: u32,
    pub kind_label: String,
    pub number: String,
    pub name: String,
    pub summary: String,
    pub duration_secs: f64,
    pub pre_wait_secs: f64,
    pub post_wait_secs: f64,
    pub armed: bool,
    pub flagged: bool,
    pub loop_enabled: bool,
    pub has_embedded_audio: bool,
    pub audio_missing: bool,
    pub warnings: Vec<String>,
}

impl From<MusicuePreviewCue> for MusicuePreviewCueDto {
    fn from(c: MusicuePreviewCue) -> Self {
        Self {
            id: c.id,
            depth: c.depth as u32,
            kind_label: c.kind.label().to_owned(),
            number: c.number,
            name: c.name,
            summary: c.summary,
            duration_secs: c.duration_secs,
            pre_wait_secs: c.pre_wait_secs,
            post_wait_secs: c.post_wait_secs,
            armed: c.armed,
            flagged: c.flagged,
            loop_enabled: c.loop_enabled,
            has_embedded_audio: c.has_embedded_audio,
            audio_missing: c.audio_missing,
            warnings: c.warnings,
        }
    }
}

#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct MusicuePreviewDto {
    pub title: String,
    pub version: i32,
    pub master_gain: f32,
    pub standby_cue_id: Option<i32>,
    pub notes: String,
    pub total_cues: u32,
    pub audio_cues: u32,
    pub group_cues: u32,
    pub fade_cues: u32,
    pub embedded_audio_count: u32,
    pub missing_audio_count: u32,
    pub total_embedded_bytes: u64,
    pub cues: Vec<MusicuePreviewCueDto>,
    pub warnings: Vec<String>,
}

impl From<MusicuePreview> for MusicuePreviewDto {
    fn from(p: MusicuePreview) -> Self {
        Self {
            title: p.title,
            version: p.version,
            master_gain: p.master_gain,
            standby_cue_id: p.standby_cue_id,
            notes: p.notes,
            total_cues: p.total_cues as u32,
            audio_cues: p.audio_cues as u32,
            group_cues: p.group_cues as u32,
            fade_cues: p.fade_cues as u32,
            embedded_audio_count: p.embedded_audio_count as u32,
            missing_audio_count: p.missing_audio_count as u32,
            total_embedded_bytes: p.total_embedded_bytes,
            cues: p.cues.into_iter().map(Into::into).collect(),
            warnings: p.warnings,
        }
    }
}

#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct MusicueImportResultDto {
    pub bundle_path: String,
    pub warnings: Vec<String>,
    pub extracted_audio_count: u32,
    pub missing_audio_count: u32,
}

impl From<&MusicueImportResult> for MusicueImportResultDto {
    fn from(r: &MusicueImportResult) -> Self {
        Self {
            bundle_path: r.bundle_dir.to_string_lossy().into_owned(),
            warnings: r.warnings.clone(),
            extracted_audio_count: r.extracted_audio_count as u32,
            missing_audio_count: r.missing_audio_count as u32,
        }
    }
}

/// Reads a `.musicue` workspace archive and returns a preview without extracting audio.
#[uniffi::export]
pub fn preview_musicue(path: String) -> Result<MusicuePreviewDto, CoreError> {
    model_preview_musicue(Path::new(&path))
        .map(Into::into)
        .map_err(fail)
}

/// Converts a `.musicue` workspace archive into a portable `.fineq` bundle without opening it.
#[uniffi::export]
pub fn convert_musicue_to_fineq(
    source_path: String,
    destination_path: String,
) -> Result<MusicueImportResultDto, CoreError> {
    convert_musicue(Path::new(&source_path), Path::new(&destination_path))
        .map(|ref res| res.into())
        .map_err(fail)
}

#[cfg(test)]
mod tests {
    use super::*;
    use fineq_model::save_bundle;

    #[test]
    fn clock_step_is_clamped_after_process_suspension() {
        // Normal 5 ms ticks pass through unchanged.
        let normal = frame_dt(Duration::from_millis(5));
        assert!((normal - 0.005).abs() < 1e-9, "got {normal}");
        // A multi-second jump (App Nap, laptop sleep, debugger break) is bounded.
        assert_eq!(frame_dt(Duration::from_secs(30)), MAX_TICK_SECS);
        assert_eq!(frame_dt(Duration::from_secs(3600)), MAX_TICK_SECS);
    }

    #[test]
    fn live_state_matches_snapshot_and_is_cheaper_to_reason_about() {
        let core = Core::new();
        let snap = core.snapshot();
        let live = core.live_state();
        assert_eq!(live.running, snap.running);
        assert_eq!(live.go_blocked, snap.go_blocked);
        assert_eq!(live.panicking, snap.panicking);
        assert_eq!(live.is_dirty, snap.is_dirty);

        let wait = core.add_cue(KindDto::Wait, snap.playhead.clone());
        let mut cue = core.snapshot().cues.into_iter().find(|c| c.id == wait).unwrap();
        cue.duration_secs = 5.0;
        assert!(core.update_cue(cue));
        core.start_cue(wait.clone());
        let live = core.live_state();
        let running = live.running.iter().find(|r| r.cue_id == wait).expect("wait running");
        assert!(running.progress >= 0.0 && running.progress < 1.0);
    }

    #[test]
    fn audio_drop_preserves_order_parent_and_standby_in_one_edit() {
        let core = Core::new();
        let before = core.snapshot();
        let i = before.cues.iter().position(|c| c.depth == 1).unwrap();
        let anchor = &before.cues[i];
        let paths = vec!["/music/B.wav".into(), "/music/A.wav".into()];
        let first = core.add_audio_cues(paths, Some(anchor.id.clone())).unwrap();
        let after = core.snapshot();
        assert_eq!(after.playhead, before.playhead);
        assert_eq!(after.cues[i + 1].id, first);
        assert_eq!(after.cues[i + 1].name, "B");
        assert_eq!(after.cues[i + 2].file_path.as_deref(), Some("/music/A.wav"));
        assert_eq!(after.cues[i + 2].parent_id, anchor.parent_id);
        assert!(core.undo());
        assert_eq!(core.snapshot().cues.len(), before.cues.len());
    }

    #[test]
    fn audio_drop_into_group_appends_children_in_one_undo_step() {
        let core = Core::new();
        let before = core.snapshot();
        let group = before
            .cues
            .iter()
            .find(|c| c.is_group && c.depth == 0)
            .unwrap()
            .clone();
        let child_count = before
            .cues
            .iter()
            .filter(|c| c.parent_id.as_deref() == Some(group.id.as_str()))
            .count();
        let paths = vec!["/music/B.wav".into(), "/music/A.wav".into()];
        let first = core
            .add_audio_cues_in(Some(group.id.clone()), paths, None)
            .unwrap();
        let after = core.snapshot();
        let children: Vec<_> = after
            .cues
            .iter()
            .filter(|c| c.parent_id.as_deref() == Some(group.id.as_str()))
            .collect();
        assert_eq!(children.len(), child_count + 2);
        assert_eq!(children[child_count].id, first);
        assert_eq!(children[child_count].name, "B");
        assert_eq!(children[child_count].kind, KindDto::Audio);
        assert_eq!(
            children[child_count + 1].file_path.as_deref(),
            Some("/music/A.wav")
        );
        // Group child drops must not steal the standby cue.
        assert_eq!(after.playhead, before.playhead);
        assert!(core.undo());
        assert_eq!(core.snapshot().cues.len(), before.cues.len());
        assert!(!core.snapshot().can_undo);
    }

    #[test]
    fn audio_drop_rejects_empty_inputs_and_non_groups_without_an_undo_step() {
        let core = Core::new();
        let before = core.snapshot();
        assert!(core.add_audio_cues_in(None, vec![], None).is_none());
        assert!(!core.snapshot().can_undo);

        let unknown = CueId::new().to_string();
        assert!(
            core.add_audio_cues_in(Some(unknown), vec!["/x.wav".into()], None)
                .is_none()
        );
        assert!(!core.snapshot().can_undo);

        let audio = before
            .cues
            .iter()
            .find(|c| c.kind == KindDto::Audio)
            .unwrap();
        assert!(
            core.add_audio_cues_in(Some(audio.id.clone()), vec!["/x.wav".into()], None)
                .is_none()
        );
        assert!(!core.snapshot().can_undo);
        assert_eq!(core.snapshot().cues.len(), before.cues.len());
    }

    /// Starter template root cues, in list order, as `(id, is_group)`.
    fn root_cues(core: &Core) -> Vec<(String, bool)> {
        core.snapshot()
            .cues
            .iter()
            .filter(|cue| cue.parent_id.is_none())
            .map(|cue| (cue.id.clone(), cue.is_group))
            .collect()
    }

    #[test]
    fn move_cues_reorders_in_one_undo_step_and_keeps_the_playhead() {
        let core = Core::new();
        let roots = root_cues(&core);
        let first = roots[0].0.clone();
        let last = roots[roots.len() - 1].0.clone();
        // Standby on a cue that is not part of the move.
        let playhead = roots[2].0.clone();
        core.set_playhead(Some(playhead.clone()));
        let before = core.snapshot();
        assert_eq!(before.playhead.as_deref(), Some(playhead.as_str()));

        assert_eq!(
            core.move_cues(vec![last.clone()], None, Some(first.clone())),
            1,
            "one cue changed position"
        );
        let after = core.snapshot();
        let after_roots: Vec<String> = after
            .cues
            .iter()
            .filter(|cue| cue.parent_id.is_none())
            .map(|cue| cue.id.clone())
            .collect();
        assert_eq!(after_roots[0], last);
        assert_eq!(after_roots[1], first);
        assert_eq!(after.playhead, Some(playhead.clone()), "playhead stays valid");

        // The whole move is one undo step.
        assert!(core.undo());
        let undone = core.snapshot();
        assert_eq!(undone.cues, before.cues);
        assert_eq!(undone.playhead, Some(playhead));
        assert!(!undone.can_undo, "the move added exactly one history entry");
    }

    #[test]
    fn move_cues_moves_into_a_group_and_back_out_to_the_root() {
        let core = Core::new();
        let before = core.snapshot();
        let group = before
            .cues
            .iter()
            .find(|cue| cue.is_group && cue.depth == 0)
            .unwrap()
            .clone();
        let root_cue = before
            .cues
            .iter()
            .find(|cue| cue.parent_id.is_none() && !cue.is_group)
            .unwrap()
            .clone();
        let child = before
            .cues
            .iter()
            .find(|cue| cue.parent_id.as_deref() == Some(group.id.as_str()))
            .unwrap()
            .clone();

        // Dropping on a Group row sends the group as parent and no anchor: append.
        assert_eq!(
            core.move_cues(vec![root_cue.id.clone()], Some(group.id.clone()), None),
            1
        );
        let after = core.snapshot();
        let children: Vec<_> = after
            .cues
            .iter()
            .filter(|cue| cue.parent_id.as_deref() == Some(group.id.as_str()))
            .collect();
        assert_eq!(children.last().unwrap().id, root_cue.id);
        assert_eq!(
            after.cues.iter().find(|cue| cue.id == root_cue.id).unwrap().depth,
            1
        );

        // Moving a child out to the root preserves it and its payload.
        assert_eq!(
            core.move_cues(vec![child.id.clone()], None, Some(group.id.clone())),
            1
        );
        let after = core.snapshot();
        let roots: Vec<String> = after
            .cues
            .iter()
            .filter(|cue| cue.parent_id.is_none())
            .map(|cue| cue.id.clone())
            .collect();
        assert_eq!(roots[0], child.id);
        assert_eq!(roots[1], group.id);
        let moved = after.cues.iter().find(|cue| cue.id == child.id).unwrap();
        assert_eq!(moved.depth, 0);
        assert_eq!(moved.kind, child.kind);
        assert_eq!(moved.number, child.number);
        assert_eq!(moved.name, child.name);
        assert!(after.cues.iter().any(|cue| cue.id == root_cue.id), "nothing was lost");
    }

    #[test]
    fn move_cues_rejects_invalid_requests_without_an_undo_step() {
        let core = Core::new();
        let before = core.snapshot();
        let group = before
            .cues
            .iter()
            .find(|cue| cue.is_group && cue.depth == 0)
            .unwrap()
            .clone();
        let child = before
            .cues
            .iter()
            .find(|cue| cue.parent_id.as_deref() == Some(group.id.as_str()))
            .unwrap()
            .clone();
        let roots = root_cues(&core);
        let pair = (roots[1].0.clone(), roots[2].0.clone());

        // Into itself, into a wait (not a group), a bad anchor, an unknown id, an empty batch.
        assert_eq!(core.move_cues(vec![group.id.clone()], Some(group.id.clone()), None), 0);
        assert_eq!(core.move_cues(vec![group.id.clone()], Some(child.id.clone()), None), 0);
        assert_eq!(core.move_cues(vec![group.id.clone()], None, Some(child.id.clone())), 0);
        assert_eq!(core.move_cues(vec![CueId::new().to_string()], None, None), 0);
        assert_eq!(core.move_cues(vec![], None, None), 0);

        // None of the rejections touched the show or the undo history.
        assert!(!core.snapshot().can_undo, "rejections add no undo step");
        assert_eq!(core.snapshot().cues, before.cues);

        // A genuine move of the same shape still works (positive control).
        assert_eq!(
            core.move_cues(vec![pair.1.clone()], None, Some(pair.0.clone())),
            1
        );
        assert!(core.undo());
        assert_eq!(core.snapshot().cues, before.cues);
    }

    #[test]
    fn add_control_cue_presets_action_after_anchor_in_one_undo_step() {
        let core = Core::new();
        let before = core.snapshot();
        let anchor = before.cues.iter().find(|cue| cue.depth == 1).unwrap().clone();

        let id = core.add_control_cue(ControlActionDto::Stop, Some(anchor.id.clone()));
        let after = core.snapshot();
        let cue = after
            .cues
            .iter()
            .find(|cue| cue.id == id)
            .expect("new control cue");

        assert_eq!(cue.kind, KindDto::Control);
        assert_eq!(cue.control_action, ControlActionDto::Stop);
        assert_eq!(cue.name, "New Stop cue");
        assert!(cue.target_cue_id.is_none(), "a new transport cue has no target");
        assert!(cue.assigned_number.is_empty());
        assert!(!cue.number.is_empty(), "auto-numbering assigns a number");
        assert_eq!(
            after.cues.iter().filter(|c| c.number == cue.number).count(),
            1,
            "cue numbers are unique"
        );
        assert_eq!(after.cues.iter().filter(|c| c.id == id).count(), 1);

        // Inserted immediately after the anchor, in the anchor's own container.
        let anchor_index = after.cues.iter().position(|c| c.id == anchor.id).unwrap();
        assert_eq!(after.cues[anchor_index + 1].id, id);
        assert_eq!(after.cues[anchor_index + 1].parent_id, anchor.parent_id);

        // Creating the cue (action preset included) is exactly one undo step.
        assert!(core.undo());
        let undone = core.snapshot();
        assert_eq!(undone.cues.len(), before.cues.len());
        assert!(undone.cues.iter().all(|c| c.id != id));
    }

    #[test]
    fn add_control_cue_appends_without_anchor_and_presets_every_action() {
        let core = Core::new();
        let before = core.snapshot();
        let actions = [
            ControlActionDto::Start,
            ControlActionDto::Stop,
            ControlActionDto::Pause,
            ControlActionDto::Load,
            ControlActionDto::Reset,
            ControlActionDto::GoTo,
            ControlActionDto::Arm,
            ControlActionDto::Disarm,
            ControlActionDto::Devamp,
            ControlActionDto::Target,
        ];
        let mut ids = HashSet::new();
        let mut numbers = HashSet::new();
        for action in actions {
            let id = core.add_control_cue(action, None);
            assert!(ids.insert(id.clone()), "cue ids are unique");
            let cue = core
                .snapshot()
                .cues
                .into_iter()
                .find(|cue| cue.id == id)
                .expect("new control cue");
            assert_eq!(cue.control_action, action);
            assert!(cue.target_cue_id.is_none());
            assert!(numbers.insert(cue.number), "cue numbers are unique");
        }
        let after = core.snapshot();
        assert_eq!(after.cues.len(), before.cues.len() + actions.len());
        assert_eq!(
            after.cues[after.cues.len() - 1].control_action,
            ControlActionDto::Target,
            "a cue without an anchor appends at the end"
        );
    }


    #[test]
    fn go_does_not_fire_when_displayed_standby_is_stale() {
        let core = Core::new();
        let displayed = core.snapshot().playhead.unwrap();
        core.playhead_next();
        let current = core.snapshot().playhead;

        core.go_if_on_standby(displayed);
        assert_eq!(core.snapshot().playhead, current);
        assert!(core.snapshot().running.is_empty());

        core.go_if_on_standby(current.clone().unwrap());
        assert_ne!(core.snapshot().playhead, current);
    }

    #[test]
    fn snapshot_go_edit_undo_roundtrip() {
        let core = Core::new();
        let snap = core.snapshot();
        assert!(snap.cues.iter().any(|c| c.is_group && c.depth == 0));
        assert!(snap.cues.iter().any(|c| c.depth == 1 && c.parent_id.is_some()));

        let id = core.add_cue(KindDto::Wait, snap.playhead.clone());
        let mut cue = core.snapshot().cues.into_iter().find(|c| c.id == id).unwrap();
        assert_eq!(cue.duration_secs, 3.0);
        cue.duration_secs = 0.2;
        cue.name = "Beat".into();
        core.update_cue(cue.clone());
        core.update_cue(cue); // unchanged: must not create another undo step

        core.start_cue(id.clone());
        assert!(core.snapshot().running.iter().any(|r| r.cue_id == id));
        std::thread::sleep(Duration::from_millis(400));
        assert!(
            !core.snapshot().running.iter().any(|r| r.cue_id == id),
            "clock thread ticks"
        );

        assert!(core.undo()); // name/duration edit
        let c = core.snapshot().cues.into_iter().find(|c| c.id == id).unwrap();
        assert_eq!(c.duration_secs, 3.0);
        assert!(core.undo()); // add
        assert!(core.snapshot().cues.iter().all(|c| c.id != id));
    }

    #[test]
    fn live_inspector_roundtrip_preserves_unset_fade_level() {
        let core = Core::new();
        let id = core.add_cue(KindDto::Fade, None);
        let cue_id = parse_id(&id).unwrap();
        {
            let mut e = lock(&core.engine);
            let cue = e.show.cue_lists[0].find_cue_mut(cue_id).unwrap();
            let CuePayload::Fade(f) = &mut cue.payload else {
                panic!("fade cue")
            };
            f.target_master_db = None; // no level target: the fade does nothing
            f.relative = true;
            f.stop_target_when_done = false;
        }

        // The inspector edits only the name, sending back the rest of the snapshot verbatim.
        let mut dto = core.snapshot().cues.into_iter().find(|c| c.id == id).unwrap();
        assert_eq!(
            dto.fade_to_db, FADE_TO_DB_UNSET,
            "unset level is displayed as sentinel"
        );
        dto.name = "Renamed fade".into();
        core.update_cue(dto);

        let e = lock(&core.engine);
        let cue = e.cue(cue_id).unwrap();
        assert_eq!(cue.name, "Renamed fade");
        let CuePayload::Fade(f) = &cue.payload else {
            panic!("fade cue")
        };
        assert_eq!(
            f.target_master_db, None,
            "roundtrip must not set an unset fade level"
        );
        assert!(f.relative, "roundtrip must not mutate fields absent from the DTO");
        assert!(!f.stop_target_when_done);

        // An explicit level enable + change from the inspector is applied.
        drop(e);
        let mut dto = core.snapshot().cues.into_iter().find(|c| c.id == id).unwrap();
        dto.fade_level_enabled = true;
        dto.fade_to_db = -12.0;
        core.update_cue(dto);
        let e = lock(&core.engine);
        let CuePayload::Fade(f) = &e.cue(cue_id).unwrap().payload else {
            panic!("fade cue")
        };
        assert_eq!(f.target_master_db, Some(-12.0));
        drop(e);

        // Clearing fade_level_enabled removes the level target again.
        let mut dto = core.snapshot().cues.into_iter().find(|c| c.id == id).unwrap();
        dto.fade_level_enabled = false;
        core.update_cue(dto);
        let e = lock(&core.engine);
        let CuePayload::Fade(f) = &e.cue(cue_id).unwrap().payload else {
            panic!("fade cue")
        };
        assert_eq!(f.target_master_db, None);
    }

    #[test]
    fn live_inspector_rename_preserves_audio_properties() {
        let core = Core::new();
        let id = core
            .add_audio_cues(vec!["/Assets/icon.png".into()], None)
            .unwrap();
        let cue_id = parse_id(&id).unwrap();
        {
            let mut e = lock(&core.engine);
            let cue = e.show.cue_lists[0].find_cue_mut(cue_id).unwrap();
            let CuePayload::Audio(a) = &mut cue.payload else {
                panic!("audio cue")
            };
            a.start_time_secs = 1.5;
            a.end_time_secs = Some(9.25);
            a.rate = 0.5;
            a.levels.master_db = -6.0;
            a.levels.matrix = vec![vec![-3.0]];
        }

        // The inspector edits only the name, keeping the target media property untouched.
        let mut dto = core.snapshot().cues.into_iter().find(|c| c.id == id).unwrap();
        assert_eq!(dto.name, "icon");
        assert_eq!(dto.file_path.as_deref(), Some("/Assets/icon.png"));
        dto.name = "salsa".into();
        core.update_cue(dto);

        let e = lock(&core.engine);
        let cue = e.cue(cue_id).unwrap();
        assert_eq!(cue.name, "salsa");
        let CuePayload::Audio(a) = &cue.payload else {
            panic!("audio cue")
        };
        assert_eq!(a.file_path.as_deref(), Some(Path::new("/Assets/icon.png")));
        assert_eq!(a.levels.master_db, -6.0);
        assert_eq!(a.levels.matrix, vec![vec![-3.0]]);
        assert_eq!(a.start_time_secs, 1.5);
        assert_eq!(a.end_time_secs, Some(9.25));
        assert_eq!(a.rate, 0.5);
        assert!(
            a.patch_id.is_some(),
            "patch is not exposed by the DTO and must survive"
        );
    }

    #[test]
    fn broken_audio_and_group_state_is_reported() {
        let core = Core::new();
        let group = core.add_cue(KindDto::Group, None);
        let child = core.add_child(group.clone(), KindDto::Audio).unwrap();
        let snap = core.snapshot();
        assert!(snap.cues.iter().find(|c| c.id == child).unwrap().broken);
        assert!(
            snap.cues.iter().find(|c| c.id == group).unwrap().broken,
            "a group containing a broken cue reports broken"
        );

        let mut cue = snap.cues.into_iter().find(|c| c.id == child).unwrap();
        cue.file_path = Some(std::env::current_exe().unwrap().display().to_string());
        core.update_cue(cue);
        let snap = core.snapshot();
        assert!(!snap.cues.iter().find(|c| c.id == child).unwrap().broken);
        assert!(!snap.cues.iter().find(|c| c.id == group).unwrap().broken);
    }

    #[test]
    fn new_audio_and_group_inspector_fields_roundtrip() {
        let core = Core::new();
        let patch = core.snapshot().audio_patches[0].id.clone();
        let audio = core.add_cue(KindDto::Audio, None);
        let mut cue = core.snapshot().cues.into_iter().find(|c| c.id == audio).unwrap();
        cue.preserve_pitch = true;
        cue.integrated_fade = true;
        cue.integrated_fade_curve = CurveDto::Linear;
        cue.integrated_fade_locked = true;
        cue.audio_patch_id = Some(patch.clone());
        cue.level_matrix = vec![vec![-6.0, -96.0], vec![-96.0, -3.0]];
        cue.second_trigger_action = SecondTriggerDto::HardStop;
        cue.second_trigger_on_release = true;
        cue.file_path = Some(std::env::current_exe().unwrap().display().to_string());
        core.update_cue(cue.clone());
        let after = core.snapshot().cues.into_iter().find(|c| c.id == audio).unwrap();
        assert_eq!(after.preserve_pitch, true);
        assert_eq!(after.integrated_fade, true);
        assert_eq!(after.integrated_fade_curve, CurveDto::Linear);
        assert_eq!(after.integrated_fade_locked, true);
        assert_eq!(after.audio_patch_id.as_deref(), Some(patch.as_str()));
        assert_eq!(after.level_matrix, cue.level_matrix);
        assert_eq!(after.second_trigger_action, SecondTriggerDto::HardStop);
        assert!(after.second_trigger_on_release);

        let group = core.add_cue(KindDto::Group, None);
        let mut cue = core.snapshot().cues.into_iter().find(|c| c.id == group).unwrap();
        cue.group_mode = GroupModeDto::Playlist;
        cue.shuffle = true;
        cue.loop_playlist = true;
        cue.crossfade = true;
        cue.crossfade_secs = 2.5;
        cue.crossfade_fade_out_curve = CurveDto::Logarithmic;
        cue.crossfade_fade_in_curve = CurveDto::SCurve;
        cue.second_trigger_action = SecondTriggerDto::PlayNext;
        core.update_cue(cue.clone());
        let after = core.snapshot().cues.into_iter().find(|c| c.id == group).unwrap();
        assert_eq!(after.group_mode, GroupModeDto::Playlist);
        assert!(after.shuffle && after.loop_playlist && after.crossfade);
        assert_eq!(after.crossfade_secs, 2.5);
        assert_eq!(after.crossfade_fade_out_curve, CurveDto::Logarithmic);
        assert_eq!(after.crossfade_fade_in_curve, CurveDto::SCurve);
        assert_eq!(after.second_trigger_action, SecondTriggerDto::PlayNext);
    }

    #[test]
    fn snapshot_roundtrip_of_every_cue_is_a_no_op() {
        let core = Core::new();
        let before = core.snapshot();
        for dto in before.cues.clone() {
            core.update_cue(dto); // no undo entries, no field mutations
        }
        assert_eq!(core.snapshot(), before);
        assert!(!core.undo());
    }

    #[test]
    fn save_and_open() {
        let dir = std::env::temp_dir().join(format!("fineq_ffi_{}", uuid::Uuid::new_v4()));
        let core = Core::new();
        core.set_title("T".into());
        core.save(dir.join("S.fineq").display().to_string()).unwrap();
        core.new_show();
        assert!(core.snapshot().cues.is_empty());
        core.open(dir.join("S.fineq").display().to_string()).unwrap();
        assert_eq!(core.snapshot().title, "T");
        assert!(core.open("/nonexistent/x".into()).is_err());
        let empty_path = dir.join("Empty.fineq");
        let mut empty = Show::new("No cue lists");
        empty.cue_lists.clear();
        save_bundle(&empty_path, &empty).unwrap();
        assert!(core.open(empty_path.display().to_string()).is_err());
        assert_eq!(core.snapshot().title, "T");
        let _ = std::fs::remove_dir_all(dir);
    }

    #[test]
    fn save_stores_the_resolved_bundle_directory() {
        let dir = std::env::temp_dir().join(format!("fineq_resolve_{}", uuid::Uuid::new_v4()));
        let bundle = dir.join("S.fineq");
        let core = Core::new();
        // Saving through a show.json path must remember the bundle directory, not the file.
        core.save(bundle.join("show.json").display().to_string())
            .unwrap();
        assert_eq!(
            core.snapshot().file_path.as_deref(),
            Some(bundle.to_string_lossy().as_ref())
        );
        core.set_title("Resaved".into());
        core.save_current().unwrap();
        core.new_show();
        core.open(bundle.display().to_string()).unwrap();
        assert_eq!(core.snapshot().title, "Resaved");
        let _ = std::fs::remove_dir_all(dir);
    }

    #[test]
    fn save_as_keeps_undo_media_in_the_new_bundle() {
        let dir = std::env::temp_dir().join(format!("fineq_save_as_{}", uuid::Uuid::new_v4()));
        std::fs::create_dir_all(&dir).unwrap();
        let source = dir.join("clip.wav");
        let original = dir.join("Original.fineq");
        let destination = dir.join("Copy.fineq");
        std::fs::write(&source, b"audio bytes").unwrap();

        let core = Core::new();
        let id = core.add_audio_cues(vec![source.display().to_string()], None).unwrap();
        core.set_title("Before Save".into());
        core.save(original.display().to_string()).unwrap();
        core.save(destination.display().to_string()).unwrap();
        std::fs::remove_file(source).unwrap();
        std::fs::remove_dir_all(original).unwrap();

        assert!(core.undo());
        let snapshot = core.snapshot();
        let audio = snapshot.cues.iter().find(|cue| cue.id == id).unwrap();
        assert_eq!(std::fs::read(audio.file_path.as_deref().unwrap()).unwrap(), b"audio bytes");
        assert!(core.redo());
        assert!(!core.snapshot().is_dirty);
        drop(core);
        std::fs::remove_dir_all(dir).unwrap();
    }

    #[test]
    fn dirty_state_tracks_persisted_show_equality() {
        let dir = std::env::temp_dir().join(format!("fineq_dirty_{}", uuid::Uuid::new_v4()));
        std::fs::create_dir_all(&dir).unwrap();
        let bundle = dir.join("Dirty.fineq");
        let source = dir.join("clip.wav");
        std::fs::write(&source, b"media bytes").unwrap();

        let core = Core::new();
        assert!(!core.snapshot().is_dirty, "launch show starts clean");
        core.new_show();
        assert!(!core.snapshot().is_dirty, "new show starts clean");

        core.add_cue(KindDto::Memo, None);
        assert!(core.snapshot().is_dirty, "editing marks the show dirty");
        assert!(core.undo());
        assert!(!core.snapshot().is_dirty, "undo back to baseline clears dirty");
        assert!(core.redo());
        assert!(core.snapshot().is_dirty, "redo past baseline is dirty");
        assert!(core.undo());
        assert!(!core.snapshot().is_dirty);

        core.set_panic_duration(2.5);
        assert!(core.snapshot().is_dirty, "show settings are persisted data");
        core.set_panic_duration(1.0);
        assert!(!core.snapshot().is_dirty, "restoring the setting matches baseline");
        core.set_osc_enabled(false);
        assert!(core.snapshot().is_dirty);
        core.set_osc_enabled(true);
        assert!(!core.snapshot().is_dirty);

        let wait = core.add_cue(KindDto::Wait, None);
        core.save(bundle.display().to_string()).unwrap();
        assert!(!core.snapshot().is_dirty, "save records the persisted baseline");

        // Runtime-only state must never dirty the persisted document.
        core.set_playhead(None);
        core.report_output_devices(vec![], vec![]);
        core.report_output_levels(vec![0.5]);
        core.start_cue(wait.clone());
        core.stop_cue(wait.clone());
        core.load_cue(wait.clone(), 0.0);
        assert!(!core.snapshot().is_dirty, "runtime fields do not dirty the show");

        // Adding external media and saving rewrites it to a bundle-relative path in memory;
        // that normalization must still leave the show clean.
        core.add_audio_cues(vec![source.display().to_string()], None)
            .unwrap();
        assert!(core.snapshot().is_dirty);
        core.save_current().unwrap();
        assert!(!core.snapshot().is_dirty, "media import does not leave a false dirty state");

        core.set_auto_load_new_cues(true);
        assert!(core.snapshot().is_dirty);
        core.save_current().unwrap();
        assert!(!core.snapshot().is_dirty, "settings-only change saves cleanly");

        core.new_show();
        assert!(!core.snapshot().is_dirty, "new show resets the baseline");
        core.open(bundle.display().to_string()).unwrap();
        let reopened = core.snapshot();
        assert!(!reopened.is_dirty, "open resets the baseline");
        assert_eq!(reopened.title, "Untitled Show");
        assert!(reopened.auto_load_new_cues);
        assert!(reopened.cues.iter().any(|cue| cue.id == wait));

        let _ = std::fs::remove_dir_all(dir);
    }

    #[test]
    fn autosave_updates_the_persisted_dirty_baseline() {
        let dir = std::env::temp_dir().join(format!("fineq_autosave_dirty_{}", uuid::Uuid::new_v4()));
        let bundle = dir.join("Auto.fineq");
        let core = Core::new();
        core.save(bundle.display().to_string()).unwrap();
        assert!(!core.snapshot().is_dirty);
        assert!(!core.live_state().is_dirty);

        let memo = core.add_cue(KindDto::Memo, None);
        core.set_auto_load_new_cues(true);
        assert!(core.snapshot().is_dirty);
        assert!(core.live_state().is_dirty);

        let deadline = Instant::now() + Duration::from_secs(5);
        while core.snapshot().is_dirty && Instant::now() < deadline {
            std::thread::sleep(Duration::from_millis(25));
        }
        assert!(!core.snapshot().is_dirty, "autosave records the persisted baseline");
        assert!(!core.live_state().is_dirty, "live state observes autosave dirty changes");

        let saved = load_bundle(&bundle).unwrap();
        assert!(saved.show.settings.auto_load_new_cues);
        assert!(saved
            .show
            .primary_cue_list()
            .unwrap()
            .flatten_all()
            .iter()
            .any(|entry| entry.cue.id.to_string() == memo));

        assert!(core.undo());
        assert!(core.snapshot().is_dirty, "undo below the autosaved baseline is dirty");
        assert!(core.undo());
        assert!(core.snapshot().is_dirty);
        assert!(core.redo());
        assert!(core.redo());
        assert!(!core.snapshot().is_dirty, "redo back to the autosaved baseline is clean");

        let _ = std::fs::remove_dir_all(dir);
    }

    fn wait_until_clean(core: &Core) {
        let deadline = Instant::now() + Duration::from_secs(5);
        while core.snapshot().is_dirty && Instant::now() < deadline {
            std::thread::sleep(Duration::from_millis(25));
        }
        assert!(!core.snapshot().is_dirty, "autosave did not settle");
    }

    #[test]
    fn autosave_rechecks_show_after_waiting_for_persist_lock() {
        let dir = std::env::temp_dir().join(format!("fineq_save_race_{}", uuid::Uuid::new_v4()));
        let bundle = dir.join("Race.fineq");
        let core = Core::new();
        core.set_title("Initial".into());
        core.save(bundle.display().to_string()).unwrap();
        core.set_title("Before".into());

        let guard = lock(&core.persist);
        std::thread::sleep(AUTOSAVE_POLL * 2 + Duration::from_millis(200));
        // A newer edit lands while autosave is waiting for the persist lock. The autosave
        // must write this show, not the snapshot it saw before blocking.
        core.set_title("After".into());
        drop(guard);

        wait_until_clean(&core);
        assert_eq!(core.snapshot().title, "After");
        assert_eq!(load_bundle(&bundle).unwrap().show.title, "After");
        let _ = std::fs::remove_dir_all(dir);
    }

    #[test]
    fn autosave_does_not_write_stale_path_after_new_show() {
        let dir = std::env::temp_dir().join(format!("fineq_new_race_{}", uuid::Uuid::new_v4()));
        let bundle = dir.join("Old.fineq");
        let core = Core::new();
        core.set_title("Old".into());
        core.save(bundle.display().to_string()).unwrap();
        core.set_title("Stale".into());

        let guard = lock(&core.persist);
        std::thread::sleep(AUTOSAVE_POLL * 2 + Duration::from_millis(200));
        {
            let mut e = lock(&core.engine);
            e.replace_show(Show::new("Fresh"));
            let revision = e.revision();
            *lock(&core.path) = None;
            *lock(&core.saved_revision) = Some(revision);
            *lock(&core.recovery) = None;
        }
        drop(guard);
        std::thread::sleep(AUTOSAVE_POLL * 2);

        assert_eq!(
            load_bundle(&bundle).unwrap().show.title,
            "Old",
            "autosave must not overwrite the old bundle after New"
        );
        assert!(!core.snapshot().is_dirty);
        assert_eq!(core.snapshot().title, "Fresh");
        let _ = std::fs::remove_dir_all(dir);
    }

    #[test]
    fn autosave_does_not_write_stale_show_after_open() {
        let dir = std::env::temp_dir().join(format!("fineq_open_race_{}", uuid::Uuid::new_v4()));
        let old_bundle = dir.join("Old.fineq");
        let new_bundle = dir.join("New.fineq");
        let core = Core::new();
        core.set_title("Old".into());
        core.save(old_bundle.display().to_string()).unwrap();
        core.set_title("Stale".into());
        save_bundle(&new_bundle, &Show::new("New")).unwrap();
        let loaded = load_bundle(&new_bundle).unwrap();

        let guard = lock(&core.persist);
        std::thread::sleep(AUTOSAVE_POLL * 2 + Duration::from_millis(200));
        {
            let mut e = lock(&core.engine);
            e.replace_show(loaded.show);
            let revision = e.revision();
            *lock(&core.path) = Some(loaded.bundle_dir);
            *lock(&core.saved_revision) = Some(revision);
            *lock(&core.recovery) = None;
        }
        drop(guard);
        std::thread::sleep(AUTOSAVE_POLL * 2);

        assert_eq!(
            load_bundle(&old_bundle).unwrap().show.title,
            "Old",
            "autosave must not overwrite the previous bundle after Open"
        );
        assert_eq!(load_bundle(&new_bundle).unwrap().show.title, "New");
        assert!(!core.snapshot().is_dirty);
        assert_eq!(core.snapshot().title, "New");
        let _ = std::fs::remove_dir_all(dir);
    }

    #[test]
    fn corrupt_show_recovers_and_surfaces_notice() {
        let dir = std::env::temp_dir().join(format!("fineq_recover_{}", uuid::Uuid::new_v4()));
        let bundle = dir.join("R.fineq");
        let core = Core::new();
        core.set_title("First".into());
        core.save(bundle.display().to_string()).unwrap();
        core.set_title("Latest".into());
        core.save_current().unwrap();

        std::fs::write(bundle.join("show.json"), b"corrupt").unwrap();
        core.new_show();
        core.open(bundle.display().to_string()).unwrap();
        let snapshot = core.snapshot();
        assert_eq!(snapshot.title, "Latest");
        assert!(
            snapshot
                .recovery_notice
                .as_deref()
                .is_some_and(|notice| notice.starts_with("Recovered from backup")),
            "recovery notice should be surfaced: {:?}",
            snapshot.recovery_notice
        );
        core.clear_recovery_notice();
        assert!(core.snapshot().recovery_notice.is_none());
        let _ = std::fs::remove_dir_all(dir);
    }

    #[test]
    fn open_refuses_future_schema_duplicate_ids_and_multiple_lists() {
        let dir = std::env::temp_dir().join(format!("fineq_bad_{}", uuid::Uuid::new_v4()));
        std::fs::create_dir_all(&dir).unwrap();
        let core = Core::new();

        let future_path = dir.join("Future.fineq");
        std::fs::create_dir_all(&future_path).unwrap();
        let mut future = Show::new("Future");
        future.schema_version = fineq_model::show::CURRENT_SCHEMA_VERSION + 1;
        std::fs::write(
            future_path.join("show.json"),
            serde_json::to_string(&future).unwrap(),
        )
        .unwrap();
        assert!(core.open(future_path.display().to_string()).is_err());

        let dup_path = dir.join("Dup.fineq");
        std::fs::create_dir_all(&dup_path).unwrap();
        let mut dup = Show::new("Dup");
        let cue = Cue::wait("1", "a", 1.0);
        dup.cue_lists[0].cues = vec![cue.clone(), cue];
        std::fs::write(
            dup_path.join("show.json"),
            serde_json::to_string(&dup).unwrap(),
        )
        .unwrap();
        assert!(core.open(dup_path.display().to_string()).is_err());

        let multi_path = dir.join("Multi.fineq");
        std::fs::create_dir_all(&multi_path).unwrap();
        let mut multi = Show::new("Multi");
        multi.cue_lists.push(CueList::new("Second"));
        std::fs::write(
            multi_path.join("show.json"),
            serde_json::to_string(&multi).unwrap(),
        )
        .unwrap();
        assert!(core.open(multi_path.display().to_string()).is_err());

        let _ = std::fs::remove_dir_all(dir);
    }

    #[test]
    fn update_cue_rejects_empty_and_duplicate_numbers_but_keeps_other_edits() {
        let core = Core::new();
        let first = core.add_cue(KindDto::Wait, None);
        let second = core.add_cue(KindDto::Wait, None);
        let first_number = core
            .snapshot()
            .cues
            .iter()
            .find(|c| c.id == first)
            .unwrap()
            .number
            .clone();
        let second_number = core
            .snapshot()
            .cues
            .iter()
            .find(|c| c.id == second)
            .unwrap()
            .number
            .clone();

        let mut duplicate = core
            .snapshot()
            .cues
            .into_iter()
            .find(|c| c.id == second)
            .unwrap();
        duplicate.number = first_number.clone();
        duplicate.name = "renamed".into();
        assert!(!core.update_cue(duplicate), "duplicate number is rejected");
        let after = core
            .snapshot()
            .cues
            .into_iter()
            .find(|c| c.id == second)
            .unwrap();
        assert_eq!(after.number, second_number);
        assert_eq!(after.name, "renamed", "other fields still apply");

        let mut blank = after;
        blank.number = "   ".into();
        blank.name = "blank number".into();
        assert!(core.update_cue(blank), "cue numbers are optional");
        let after = core
            .snapshot()
            .cues
            .into_iter()
            .find(|c| c.id == second)
            .unwrap();
        assert_eq!(after.number, "");
        assert_eq!(after.name, "blank number");

        // Two blank numbers do not collide with each other.
        let third = core.add_cue(KindDto::Wait, None);
        let mut first_cue = core
            .snapshot()
            .cues
            .into_iter()
            .find(|c| c.id == first)
            .unwrap();
        first_cue.number = String::new();
        assert!(core.update_cue(first_cue));
        assert_eq!(
            core.snapshot()
                .cues
                .into_iter()
                .find(|c| c.id == third)
                .unwrap()
                .number
                .is_empty(),
            false
        );
    }

    #[test]
    fn duplicate_cue_is_deep_cloned_and_undoable() {
        let core = Core::new();
        let before = core.snapshot();
        let group = before.cues.iter().find(|c| c.is_group).unwrap().clone();
        let new_id = core.duplicate_cue(group.id.clone()).expect("duplicate");
        assert_ne!(new_id, group.id);
        let after = core.snapshot();
        assert!(after.cues.len() > before.cues.len());
        let cloned_group = after.cues.iter().find(|c| c.id == new_id).unwrap();
        assert!(cloned_group.is_group);
        let cloned_children: Vec<_> = after
            .cues
            .iter()
            .filter(|c| c.parent_id.as_deref() == Some(new_id.as_str()))
            .collect();
        let original_children: Vec<_> = before
            .cues
            .iter()
            .filter(|c| c.parent_id.as_deref() == Some(group.id.as_str()))
            .collect();
        assert_eq!(cloned_children.len(), original_children.len());
        assert!(cloned_children.iter().all(|c| before.cues.iter().all(|o| o.id != c.id)));
        assert!(core.undo());
        assert_eq!(core.snapshot().cues.len(), before.cues.len());
    }

    #[test]
    fn invalid_playhead_id_is_ignored_by_core() {
        let core = Core::new();
        let standby = core.snapshot().playhead.unwrap();
        core.set_playhead(Some("not-a-uuid".into()));
        assert_eq!(core.snapshot().playhead, Some(standby.clone()));
        core.set_playhead(Some(uuid::Uuid::new_v4().to_string()));
        assert_eq!(core.snapshot().playhead, Some(standby));
    }

    #[test]
    fn unsafe_audio_timing_is_clamped_on_edit() {
        let core = Core::new();
        let id = core
            .add_audio_cues(vec![std::env::current_exe().unwrap().display().to_string()], None)
            .unwrap();
        let mut cue = core.snapshot().cues.into_iter().find(|c| c.id == id).unwrap();
        cue.start_secs = -5.0;
        cue.end_secs = Some(-1.0);
        cue.rate = 9.0;
        cue.pan = 3.0;
        cue.device_uid = Some("   ".into());
        core.update_cue(cue);

        let after = core.snapshot().cues.into_iter().find(|c| c.id == id).unwrap();
        assert_eq!(after.start_secs, 0.0, "negative start is clamped");
        assert_eq!(after.end_secs, None, "end at/before start is dropped");
        assert_eq!(after.rate, 2.0, "rate is clamped to the supported range");
        assert_eq!(after.pan, 1.0);
        assert_eq!(after.device_uid, None, "blank device UID is ignored");

        // A valid range survives untouched.
        let mut cue = after;
        cue.start_secs = 1.0;
        cue.end_secs = Some(4.0);
        cue.rate = 0.75;
        core.update_cue(cue);
        let after = core.snapshot().cues.into_iter().find(|c| c.id == id).unwrap();
        assert_eq!(after.start_secs, 1.0);
        assert_eq!(after.end_secs, Some(4.0));
        assert_eq!(after.rate, 0.75);
    }

    #[test]
    fn standard_osc_packets_drive_transport_and_custom_triggers() {
        let core = Core::new();
        let packet = |address: &str| {
            fineq_io::proto::encode_osc(&fineq_io::proto::OscMessage {
                address: address.into(),
                args: vec![],
            })
        };
        // The starter template is intentionally broken (its Audio cue has no media), so give
        // GO something playable to start.
        let wait_id = core.add_cue(KindDto::Wait, None);
        core.set_playhead(Some(wait_id.clone()));
        let standby = core.snapshot().playhead.unwrap();
        assert!(core.handle_osc_packet(packet("/go")));
        assert_ne!(core.snapshot().playhead.as_deref(), Some(standby.as_str()));
        assert!(!core.snapshot().running.is_empty());

        assert!(core.handle_osc_packet(packet("/stop")));
        assert!(core.snapshot().running.is_empty());
        assert!(core.handle_osc_packet(packet("/playhead/next")));
        assert!(core.handle_osc_packet(packet("/playhead/previous")));
        assert!(!core.handle_osc_packet(packet("/unknown")));

        // Custom per-cue triggers still resolve through the same entry point.
        let id = core.add_cue(KindDto::Wait, None);
        let mut cue = core.snapshot().cues.into_iter().find(|c| c.id == id).unwrap();
        cue.osc_trigger = Some("/custom/fire".into());
        core.update_cue(cue);
        assert!(core.handle_osc_packet(packet("/custom/fire")));
        assert!(core.snapshot().running.iter().any(|r| r.cue_id == id));
    }

    #[test]
    fn broken_and_warning_validation_covers_devices_patches_and_destinations() {
        let core = Core::new();
        let audio = core
            .add_audio_cues(vec![std::env::current_exe().unwrap().display().to_string()], None)
            .unwrap();
        let mut cue = core.snapshot().cues.into_iter().find(|c| c.id == audio).unwrap();
        assert!(!cue.broken);

        // Explicit offline device: broken plus an explanatory warning.
        cue.device_uid = Some("Ghost Device".into());
        core.update_cue(cue);
        core.report_output_devices(vec!["Real Device".into()], vec![]);
        let cue = core.snapshot().cues.into_iter().find(|c| c.id == audio).unwrap();
        assert!(cue.broken, "offline explicit device is broken");
        assert!(cue.warnings.iter().any(|w| w.contains("offline")), "{:?}", cue.warnings);

        // Missing audio patch / incomplete channel routing is broken.
        core.report_output_devices(vec![], vec![]);
        lock(&core.engine).edit(|show| {
            show.patches.audio[0].channels = 4;
            show.patches.audio[0].channel_routing = vec![0, 1];
        });
        assert!(
            core.snapshot().cues.into_iter().find(|c| c.id == audio).unwrap().broken,
            "short channel routing is broken"
        );
        lock(&core.engine).edit(|show| show.patches.audio.clear());
        assert!(
            core.snapshot().cues.into_iter().find(|c| c.id == audio).unwrap().broken,
            "missing patch is broken"
        );

        // OSC cue with an empty host / zero port is broken.
        let network = core.add_cue(KindDto::Network, None);
        let mut cue = core.snapshot().cues.into_iter().find(|c| c.id == network).unwrap();
        cue.osc_host = Some(String::new());
        cue.osc_port = 0;
        core.update_cue(cue);
        assert!(core.snapshot().cues.into_iter().find(|c| c.id == network).unwrap().broken);

        // MIDI destination that is no longer present is a warning.
        let midi = core.add_cue(KindDto::Midi, None);
        let mut cue = core.snapshot().cues.into_iter().find(|c| c.id == midi).unwrap();
        cue.midi_destination = Some("Missing Synth".into());
        core.update_cue(cue);
        core.report_output_devices(vec![], vec!["Other Synth".into()]);
        let cue = core.snapshot().cues.into_iter().find(|c| c.id == midi).unwrap();
        assert!(
            cue.warnings.iter().any(|w| w.contains("unavailable")),
            "{:?}",
            cue.warnings
        );
    }

    #[test]
    fn scheduled_duration_is_exposed_for_waits_and_timeline_groups() {
        let core = Core::new();
        let wait = core.add_cue(KindDto::Wait, None);
        let mut cue = core.snapshot().cues.into_iter().find(|c| c.id == wait).unwrap();
        assert_eq!(cue.scheduled_duration_secs, 3.0);
        cue.duration_secs = 4.0;
        core.update_cue(cue);

        let group = core.add_cue(KindDto::Group, None);
        let child = core.add_child(group.clone(), KindDto::Wait).unwrap();
        let mut child = core.snapshot().cues.into_iter().find(|c| c.id == child).unwrap();
        child.pre_wait_secs = 0.5;
        child.duration_secs = 2.0;
        core.update_cue(child);

        let snapshot = core.snapshot();
        assert_eq!(
            snapshot.cues.iter().find(|c| c.id == wait).unwrap().scheduled_duration_secs,
            4.0
        );
        assert_eq!(
            snapshot.cues.iter().find(|c| c.id == group).unwrap().scheduled_duration_secs,
            2.5,
            "a Timeline group reports its longest child span"
        );
    }

    #[test]
    fn reported_output_levels_are_sanitized_and_surfaced() {
        let core = Core::new();
        assert!(core.snapshot().output_levels.is_empty());

        core.report_output_levels(vec![0.25, -1.0, 9.0, f32::NAN]);
        let levels = core.snapshot().output_levels;
        assert_eq!(levels.len(), 4);
        assert!((levels[0] - 0.25).abs() < f32::EPSILON);
        assert_eq!(levels[1], 0.0, "negative levels clamp to silence");
        assert_eq!(levels[2], 1.0, "levels clamp to full scale");
        assert_eq!(levels[3], 0.0, "NaN is treated as silence");

        core.report_output_levels(vec![0.0, 0.0]);
        assert!(
            core.snapshot().output_levels.is_empty(),
            "silence clears the meters instead of drawing flat bars"
        );
    }

    #[test]
    fn settings_and_audition_hooks_surface_in_the_snapshot() {
        let core = Core::new();
        core.set_osc_enabled(false);
        core.set_osc_listen_port(54001);
        core.set_audition_device(Some("Audition UID".into()));
        core.set_panic_duration(1.25);
        let snapshot = core.snapshot();
        assert!(!snapshot.osc_enabled);
        assert_eq!(snapshot.osc_listen_port, 54001);
        assert_eq!(snapshot.audition_device.as_deref(), Some("Audition UID"));
        assert_eq!(snapshot.panic_duration_secs, 1.25);

        let id = core.add_cue(KindDto::Audio, None);
        let mut cue = core.snapshot().cues.into_iter().find(|c| c.id == id).unwrap();
        cue.file_path = Some(std::env::current_exe().unwrap().display().to_string());
        assert!(core.update_cue(cue));
        core.audition_cue(id.clone());
        let running = core.snapshot().running;
        assert_eq!(running.len(), 1);
        assert!(running[0].audition);
        assert_eq!(running[0].cue_id, id);
    }

    #[test]
    fn saving_imports_audio_into_the_bundle_and_reopen_resolves_it() {
        let dir = std::env::temp_dir().join(format!("fineq_media_{}", uuid::Uuid::new_v4()));
        std::fs::create_dir_all(&dir).unwrap();
        let source = dir.join("clip.wav");
        std::fs::write(&source, b"media bytes").unwrap();
        let bundle = dir.join("Media.fineq");

        let core = Core::new();
        let id = core
            .add_audio_cues(vec![source.display().to_string()], None)
            .unwrap();
        core.save(bundle.display().to_string()).unwrap();
        assert!(bundle.join("audio").join("clip.wav").is_file());
        let stored = std::fs::read_to_string(bundle.join("show.json")).unwrap();
        assert!(stored.contains("\"audio/clip.wav\""), "stored relative: {stored}");

        // Remove the original file: the bundled copy keeps the show playable after reopening.
        std::fs::remove_file(&source).unwrap();
        core.new_show();
        core.open(bundle.display().to_string()).unwrap();
        let cue = core.snapshot().cues.into_iter().find(|c| c.id == id).unwrap();
        let path = PathBuf::from(cue.file_path.unwrap());
        assert!(path.is_absolute(), "the UI sees a resolved absolute path");
        assert!(path.is_file(), "media resolves inside the bundle");
        assert!(!cue.broken);
        let _ = std::fs::remove_dir_all(dir);
    }

    #[test]
    fn transport_settings_surface_and_key_go_rearms() {
        let core = Core::new();
        core.new_show();
        let a = core.add_cue(KindDto::Wait, None);
        let b = core.add_cue(KindDto::Wait, None);
        core.set_playhead(Some(a.clone()));
        core.set_min_go_interval(0.0);
        let snapshot = core.snapshot();
        assert_eq!(snapshot.min_go_interval_secs, 0.0);
        assert!(snapshot.require_key_up_before_rearm);
        assert!(snapshot.lock_playhead_to_selection);
        assert!(!snapshot.go_blocked);

        assert!(core.key_go(), "GO fires on the first key press");
        assert_eq!(core.snapshot().playhead.as_deref(), Some(b.as_str()));
        assert!(!core.key_go(), "the key must be released before another GO");
        core.rearm_go();
        assert!(core.key_go(), "GO is re-armed after key up");
        assert_eq!(core.snapshot().playhead, None);
    }

    #[test]
    fn reset_all_rewinds_and_loads_the_first_cue() {
        let core = Core::new();
        core.new_show();
        let a = core.add_cue(KindDto::Wait, None);
        let b = core.add_cue(KindDto::Wait, None);
        core.start_cue(a.clone());
        core.start_cue(b.clone());
        assert_eq!(core.snapshot().running.len(), 2);

        core.pause_all();
        assert!(core.snapshot().running.iter().all(|run| run.paused));
        core.resume_all();
        assert!(core.snapshot().running.iter().all(|run| !run.paused));

        core.reset_all();
        let snapshot = core.snapshot();
        assert!(snapshot.running.is_empty());
        assert_eq!(snapshot.playhead.as_deref(), Some(a.as_str()));
        assert!(
            snapshot.cues.iter().find(|cue| cue.id == a).unwrap().loaded,
            "Reset All loads the first cue"
        );
    }

    #[test]
    fn load_cue_is_visible_without_moving_the_playhead() {
        let core = Core::new();
        core.new_show();
        let a = core.add_cue(KindDto::Wait, None);
        let b = core.add_cue(KindDto::Wait, None);
        core.set_playhead(Some(b.clone()));
        core.load_cue(a.clone(), 0.5);

        let snapshot = core.snapshot();
        assert!(snapshot.cues.iter().find(|cue| cue.id == a).unwrap().loaded);
        assert_eq!(snapshot.playhead.as_deref(), Some(b.as_str()));
        assert!(snapshot.running.is_empty());

        core.start_cue(a.clone());
        assert!(!core.snapshot().cues.iter().find(|cue| cue.id == a).unwrap().loaded);
    }

    #[test]
    fn new_cue_numbering_and_auto_load_follow_show_settings() {
        let core = Core::new();
        core.new_show();
        core.set_auto_number_new_cues(false);
        let blank = core.add_cue(KindDto::Wait, None);
        let cue = core.snapshot().cues.into_iter().find(|c| c.id == blank).unwrap();
        assert!(cue.number.is_empty(), "auto-numbering off leaves the number blank");
        assert!(!cue.auto_load);

        core.set_auto_load_new_cues(true);
        let loaded = core.add_cue(KindDto::Wait, None);
        let cue = core.snapshot().cues.into_iter().find(|c| c.id == loaded).unwrap();
        assert!(cue.auto_load, "new cues inherit the auto-load default");
        assert!(cue.number.is_empty());
    }

    #[test]
    fn control_and_fade_target_states_are_broken_when_incomplete() {
        let core = Core::new();
        core.new_show();
        let first = core.add_cue(KindDto::Wait, None);
        let second = core.add_cue(KindDto::Wait, None);
        let second_number = core
            .snapshot()
            .cues
            .into_iter()
            .find(|c| c.id == second)
            .unwrap()
            .number;

        let control = core.add_cue(KindDto::Control, None);
        let mut cue = core.snapshot().cues.into_iter().find(|c| c.id == control).unwrap();
        cue.target_cue_id = Some(first.clone());
        cue.control_action = ControlActionDto::Target;
        cue.assigned_number = String::new();
        core.update_cue(cue.clone());
        assert!(
            core.snapshot().cues.into_iter().find(|c| c.id == control).unwrap().broken,
            "a Target cue without a new cue number is broken"
        );

        cue.assigned_number = second_number;
        core.update_cue(cue);
        assert!(
            !core.snapshot().cues.into_iter().find(|c| c.id == control).unwrap().broken,
            "a resolvable new target makes the cue playable"
        );

        let fade = core.add_cue(KindDto::Fade, None);
        let fade_id = parse_id(&fade).unwrap();
        let mut cue = core.snapshot().cues.into_iter().find(|c| c.id == fade).unwrap();
        cue.target_cue_id = Some(first);
        core.update_cue(cue.clone());
        // The DTO cannot clear a level, so put the fade into "no parameters" through the model.
        {
            let mut e = lock(&core.engine);
            if let Some(CuePayload::Fade(f)) = e.show.cue_lists[0]
                .find_cue_mut(fade_id)
                .map(|c| &mut c.payload)
            {
                f.target_master_db = None;
            }
        }
        assert!(
            core.snapshot().cues.into_iter().find(|c| c.id == fade).unwrap().broken,
            "no fade parameter is broken"
        );
        cue.fade_level_enabled = true;
        cue.fade_to_db = -12.0;
        core.update_cue(cue);
        assert!(!core.snapshot().cues.into_iter().find(|c| c.id == fade).unwrap().broken);
    }

    #[test]
    fn engine_fault_is_surfaced_and_blocks_saving() {        let dir = std::env::temp_dir().join(format!("fineq_fault_{}", uuid::Uuid::new_v4()));
        let core = Core::new();
        core.faulted.store(true, Ordering::SeqCst);
        assert!(core.snapshot().engine_faulted);
        assert!(core.save(dir.join("F.fineq").display().to_string()).is_err());
        assert!(core.save_current().is_err());
        let _ = std::fs::remove_dir_all(dir);
    }
}
