use crate::ids::{CueId, PatchId};
use serde::{Deserialize, Serialize};
use std::path::PathBuf;
use uuid::Uuid;

/// High-contrast stage-booth color tag for a cue row.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub enum CueColor {
    #[default]
    None,
    Red,
    Orange,
    Yellow,
    Green,
    Cyan,
    Blue,
    Purple,
    Pink,
}

impl CueColor {
    pub const ALL: [CueColor; 9] = [
        CueColor::None,
        CueColor::Red,
        CueColor::Orange,
        CueColor::Yellow,
        CueColor::Green,
        CueColor::Cyan,
        CueColor::Blue,
        CueColor::Purple,
        CueColor::Pink,
    ];

    pub fn label(self) -> &'static str {
        match self {
            CueColor::None => "None",
            CueColor::Red => "Red",
            CueColor::Orange => "Orange",
            CueColor::Yellow => "Yellow",
            CueColor::Green => "Green",
            CueColor::Cyan => "Cyan",
            CueColor::Blue => "Blue",
            CueColor::Purple => "Purple",
            CueColor::Pink => "Pink",
        }
    }
}

/// Sequencing behavior after a cue is triggered.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub enum ContinueMode {
    /// Stop and wait for the next manual GO.
    #[default]
    DoNotContinue,
    /// Immediately trigger the next cue after this cue's pre-wait + action starts (after post-wait).
    AutoContinue,
    /// Wait until this cue finishes its action (+ post-wait), then trigger the next cue.
    AutoFollow,
}

impl ContinueMode {
    pub const ALL: [ContinueMode; 3] = [
        ContinueMode::DoNotContinue,
        ContinueMode::AutoContinue,
        ContinueMode::AutoFollow,
    ];

    pub fn label(self) -> &'static str {
        match self {
            ContinueMode::DoNotContinue => "Do Not Continue",
            ContinueMode::AutoContinue => "Auto-Continue",
            ContinueMode::AutoFollow => "Auto-Follow",
        }
    }

    pub fn symbol(self) -> &'static str {
        match self {
            ContinueMode::DoNotContinue => "",
            ContinueMode::AutoContinue => "↓",
            ContinueMode::AutoFollow => "↳",
        }
    }
}

/// Behavior when a cue receives a start signal while it is already running.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub enum SecondTriggerAction {
    /// Ignore the second trigger (QLab's default).
    #[default]
    DoNothing,
    /// Fade out and stop, using the workspace panic duration.
    Panic,
    /// Stop the cue.
    Stop,
    /// Hard stop the cue (stop audio immediately, including effects).
    HardStop,
    /// Hard stop and immediately restart.
    HardStopAndRestart,
    /// Leave the current loop iteration and stop when it completes.
    Devamp,
    /// Playlist Group only: advance to the next child.
    PlayNext,
    /// Playlist Group only: step back to the previous child.
    PlayPrevious,
}

impl SecondTriggerAction {
    pub const ALL: [SecondTriggerAction; 8] = [
        SecondTriggerAction::DoNothing,
        SecondTriggerAction::Panic,
        SecondTriggerAction::Stop,
        SecondTriggerAction::HardStop,
        SecondTriggerAction::HardStopAndRestart,
        SecondTriggerAction::Devamp,
        SecondTriggerAction::PlayNext,
        SecondTriggerAction::PlayPrevious,
    ];

    pub fn label(self) -> &'static str {
        match self {
            SecondTriggerAction::DoNothing => "does nothing",
            SecondTriggerAction::Panic => "panics",
            SecondTriggerAction::Stop => "stops",
            SecondTriggerAction::HardStop => "hard stops",
            SecondTriggerAction::HardStopAndRestart => "hard stops & restarts",
            SecondTriggerAction::Devamp => "devamps",
            SecondTriggerAction::PlayNext => "plays next",
            SecondTriggerAction::PlayPrevious => "plays previous",
        }
    }

    pub fn playlist_only(self) -> bool {
        matches!(self, SecondTriggerAction::PlayNext | SecondTriggerAction::PlayPrevious)
    }
}

/// Interpolation curve for fade cues and panic fade-outs.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub enum FadeCurve {
    Linear,
    #[default]
    EqualPower,
    Logarithmic,
    SCurve,
}

impl FadeCurve {
    pub const ALL: [FadeCurve; 4] = [
        FadeCurve::Linear,
        FadeCurve::EqualPower,
        FadeCurve::Logarithmic,
        FadeCurve::SCurve,
    ];

    pub fn label(self) -> &'static str {
        match self {
            FadeCurve::Linear => "Linear",
            FadeCurve::EqualPower => "Equal Power",
            FadeCurve::Logarithmic => "Logarithmic",
            FadeCurve::SCurve => "S-Curve",
        }
    }

    /// Evaluates normalized fade progress `t` in `[0.0, 1.0]` to `[0.0, 1.0]`.
    pub fn evaluate(self, t: f64) -> f64 {
        let t = t.clamp(0.0, 1.0);
        match self {
            FadeCurve::Linear => t,
            FadeCurve::EqualPower => (t * std::f64::consts::FRAC_PI_2).sin(),
            FadeCurve::Logarithmic => {
                // Smooth exponential-like taper suited to perceptual dB changes.
                let k = 4.0_f64;
                ((k * t).exp() - 1.0) / (k.exp() - 1.0)
            }
            // Cosine S-curve matches QLab's fade-in/fade-out ease envelope.
            FadeCurve::SCurve => 0.5 - 0.5 * (t * std::f64::consts::PI).cos(),
        }
    }
}

/// QLab-style fade curve shape for Fade cues.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub enum FadeCurveShape {
    #[default]
    SCurve,
    Custom,
    Parametric,
    Linear,
}

impl FadeCurveShape {
    pub const ALL: [FadeCurveShape; 4] = [
        FadeCurveShape::SCurve,
        FadeCurveShape::Custom,
        FadeCurveShape::Parametric,
        FadeCurveShape::Linear,
    ];

    pub fn label(self) -> &'static str {
        match self {
            FadeCurveShape::SCurve => "S-Curve",
            FadeCurveShape::Custom => "Custom Curve",
            FadeCurveShape::Parametric => "Parametric Curve",
            FadeCurveShape::Linear => "Linear Curve",
        }
    }
}

/// Mathematical domain over which audio fade levels interpolate.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub enum FadeAudioDomain {
    /// Emulates a console fader throw (`gain = s^3`, `s = cbrt(gain)`).
    #[default]
    Slider,
    /// Linear interpolation in decibels (`-60..0`).
    Decibel,
    /// Linear interpolation in amplitude.
    Linear,
}

impl FadeAudioDomain {
    pub const ALL: [FadeAudioDomain; 3] = [
        FadeAudioDomain::Slider,
        FadeAudioDomain::Decibel,
        FadeAudioDomain::Linear,
    ];

    pub fn label(self) -> &'static str {
        match self {
            FadeAudioDomain::Slider => "Slider",
            FadeAudioDomain::Decibel => "Decibel",
            FadeAudioDomain::Linear => "Linear",
        }
    }
}

/// Interior Bézier control point for a custom fade curve in normalized `[0, 1]` coordinates.
#[derive(Debug, Clone, Copy, PartialEq, Serialize, Deserialize)]
pub struct FadeCurvePoint {
    pub x: f64,
    pub y: f64,
}

impl FadeCurvePoint {
    pub fn clamped(self) -> Self {
        Self {
            x: self.x.clamp(0.0, 1.0),
            y: self.y.clamp(0.0, 1.0),
        }
    }
}

/// Complete fade shaping specification matching QLab's Fade cue Curve tab.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct FadeCurveSpec {
    pub shape: FadeCurveShape,
    pub domain: FadeAudioDomain,
    pub intensity: f64,
    pub mirror_curves: bool,
    pub custom_up_points: Vec<FadeCurvePoint>,
    pub custom_down_points: Vec<FadeCurvePoint>,
}

impl Default for FadeCurveSpec {
    fn default() -> Self {
        Self {
            shape: FadeCurveShape::SCurve,
            domain: FadeAudioDomain::Slider,
            intensity: 1.0,
            mirror_curves: true,
            custom_up_points: Vec::new(),
            custom_down_points: Vec::new(),
        }
    }
}

fn de_casteljau(points: &[(f64, f64)], u: f64) -> (f64, f64) {
    let mut work: Vec<(f64, f64)> = points.to_vec();
    let n = work.len();
    for level in 1..n {
        for i in 0..(n - level) {
            work[i] = (
                work[i].0 + (work[i + 1].0 - work[i].0) * u,
                work[i].1 + (work[i + 1].1 - work[i].1) * u,
            );
        }
    }
    work[0]
}

/// Evaluates a Bézier curve defined by endpoints and interior control points at normalized time `t`.
pub fn evaluate_bezier_at_time(
    start: (f64, f64),
    interior: &[FadeCurvePoint],
    end: (f64, f64),
    t: f64,
) -> f64 {
    let t = t.clamp(0.0, 1.0);
    if interior.is_empty() {
        return start.1 + (end.1 - start.1) * t;
    }
    let mut control = Vec::with_capacity(interior.len() + 2);
    control.push(start);
    for p in interior {
        let p = p.clamped();
        control.push((p.x, p.y));
    }
    control.push(end);

    // Binary search parameter `u` so `B(u).x == t`, which stays exact when control x-coordinates
    // are skewed unevenly (as QLab's control polygon allows).
    let (mut lo, mut hi) = (0.0_f64, 1.0_f64);
    for _ in 0..20 {
        let mid = 0.5 * (lo + hi);
        if de_casteljau(&control, mid).0 < t {
            lo = mid;
        } else {
            hi = mid;
        }
    }
    de_casteljau(&control, 0.5 * (lo + hi)).1.clamp(0.0, 1.0)
}

impl FadeCurveSpec {
    /// Evaluates the Fade Up curve `[0 -> 1]` at normalized time `t ∈ [0, 1]`.
    pub fn evaluate_up(&self, t: f64) -> f64 {
        let t = t.clamp(0.0, 1.0);
        match self.shape {
            FadeCurveShape::Linear => t,
            FadeCurveShape::SCurve => 0.5 - 0.5 * (t * std::f64::consts::PI).cos(),
            FadeCurveShape::Parametric => {
                let i = self.intensity.clamp(-20.0, 20.0);
                if i > 0.0 {
                    1.0 - (1.0 - t).powf(1.0 + i)
                } else if i < 0.0 {
                    t.powf(1.0 - i)
                } else {
                    t
                }
            }
            FadeCurveShape::Custom => {
                evaluate_bezier_at_time((0.0, 0.0), &self.custom_up_points, (1.0, 1.0), t)
            }
        }
    }

    /// Evaluates the Fade Down curve `[1 -> 0]` at normalized time `t ∈ [0, 1]`.
    pub fn evaluate_down(&self, t: f64) -> f64 {
        let t = t.clamp(0.0, 1.0);
        match self.shape {
            FadeCurveShape::Custom if !self.mirror_curves => {
                evaluate_bezier_at_time((0.0, 1.0), &self.custom_down_points, (1.0, 0.0), t)
            }
            // QLab mirrors Fade Down horizontally relative to Fade Up (`down(t) = up(1 - t)`).
            _ => self.evaluate_up(1.0 - t),
        }
    }

    /// Interpolates linear amplitude gain from `from_gain` to `to_gain` at `t ∈ [0, 1]`.
    pub fn interpolate_gain(&self, from_gain: f32, to_gain: f32, t: f64) -> f32 {
        let t = t.clamp(0.0, 1.0);
        let from_g = from_gain.max(0.0) as f64;
        let to_g = to_gain.max(0.0) as f64;
        let going_down = to_g < from_g;
        let y = if going_down {
            self.evaluate_down(t)
        } else {
            self.evaluate_up(t)
        };
        let (a, b) = if going_down { (to_g, from_g) } else { (from_g, to_g) };
        match self.domain {
            FadeAudioDomain::Linear => (a + (b - a) * y) as f32,
            FadeAudioDomain::Slider => {
                let sa = a.cbrt();
                let sb = b.cbrt();
                let s = sa + (sb - sa) * y;
                (s * s * s) as f32
            }
            FadeAudioDomain::Decibel => {
                const FLOOR_DB: f64 = -60.0;
                let to_db = |g: f64| {
                    if g <= 0.001 { FLOOR_DB } else { (20.0 * g.log10()).max(FLOOR_DB) }
                };
                let da = to_db(a);
                let db = to_db(b);
                let d = da + (db - da) * y;
                if d <= FLOOR_DB { 0.0 } else { 10.0_f64.powf(d / 20.0) as f32 }
            }
        }
    }
}

/// Execution strategy for Group container cues.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub enum GroupMode {
    /// Start all armed children simultaneously (honoring their individual pre-waits).
    #[default]
    Timeline,
    /// Start only the first child and move the playhead inside the group.
    StartFirstAndEnter,
    /// Start only the first child and advance playhead past the group.
    StartFirstAndGoToNext,
    /// Play children sequentially until the last completes.
    Playlist,
    /// Pick one child at random on each GO.
    Random,
}

impl GroupMode {
    pub const ALL: [GroupMode; 5] = [
        GroupMode::Timeline,
        GroupMode::StartFirstAndEnter,
        GroupMode::StartFirstAndGoToNext,
        GroupMode::Playlist,
        GroupMode::Random,
    ];

    pub fn label(self) -> &'static str {
        match self {
            GroupMode::Timeline => "Timeline (Start All)",
            GroupMode::StartFirstAndEnter => "Start First & Enter",
            GroupMode::StartFirstAndGoToNext => "Start First & Go to Next",
            GroupMode::Playlist => "Playlist",
            GroupMode::Random => "Random",
        }
    }
}

/// Action performed by a Control cue on its target cue.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub enum ControlAction {
    #[default]
    Start,
    Stop,
    Pause,
    Load,
    Reset,
    GoTo,
    Arm,
    Disarm,
    Devamp,
    Target,
}

impl ControlAction {
    pub const ALL: [ControlAction; 10] = [
        ControlAction::Start,
        ControlAction::Stop,
        ControlAction::Pause,
        ControlAction::Load,
        ControlAction::Reset,
        ControlAction::GoTo,
        ControlAction::Arm,
        ControlAction::Disarm,
        ControlAction::Devamp,
        ControlAction::Target,
    ];

    pub fn label(self) -> &'static str {
        match self {
            ControlAction::Start => "Start",
            ControlAction::Stop => "Stop",
            ControlAction::Pause => "Pause",
            ControlAction::Load => "Load",
            ControlAction::Reset => "Reset",
            ControlAction::GoTo => "Go To",
            ControlAction::Arm => "Arm",
            ControlAction::Disarm => "Disarm",
            ControlAction::Devamp => "Devamp",
            ControlAction::Target => "Target",
        }
    }
}

/// Repeat behavior for a waveform slice region.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub enum LoopCount {
    #[default]
    Once,
    Count(u32),
    Infinite,
}

/// Marker partitioning an audio cue into playable/loopable slices.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct SliceMarker {
    pub id: Uuid,
    pub name: String,
    pub position_secs: f64,
    pub loop_count: LoopCount,
}

/// Gain routing matrix for an Audio cue (master + input-to-output crosspoints in dB).
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct AudioLevels {
    pub master_db: f32,
    /// `matrix[input_ch][output_ch]` gain in dB (`-inf` or `<= -60.0` treated as silent).
    pub matrix: Vec<Vec<f32>>,
}

impl Default for AudioLevels {
    fn default() -> Self {
        Self {
            master_db: 0.0,
            matrix: vec![vec![0.0, -96.0], vec![-96.0, 0.0]],
        }
    }
}

impl AudioLevels {
    /// Ensures the matrix has at least `inputs x outputs` dimensions, initializing
    /// diagonal channels to `0.0 dB` when freshly expanded and off-diagonals to `-96.0 dB`.
    pub fn ensure_dimensions(&mut self, inputs: usize, outputs: usize) {
        let old_inputs = self.matrix.len();
        self.matrix.resize_with(inputs, Vec::new);
        for (i, row) in self.matrix.iter_mut().enumerate() {
            let old_outputs = row.len();
            if old_outputs < outputs {
                row.resize(outputs, -96.0);
                for o in old_outputs..outputs {
                    if i >= old_inputs && i == o {
                        row[o] = 0.0;
                    }
                }
            }
        }
    }
}

fn linear_curve() -> FadeCurve {
    FadeCurve::Linear
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct AudioCueData {
    #[serde(default)]
    pub device_uid: Option<String>,
    #[serde(default)]
    pub pan: f32,
    #[serde(default)]
    pub repeats: u16,
    pub file_path: Option<PathBuf>,
    pub patch_id: Option<PatchId>,
    pub start_time_secs: f64,
    pub end_time_secs: Option<f64>,
    pub rate: f64,
    pub infinite_loop: bool,
    /// QLab's "Preserve pitch" checkbox. The stored flag is always preserved;
    /// the current AVAudioPlayer output path applies playback rate only.
    #[serde(default)]
    pub preserve_pitch: bool,
    /// Overall cue volume trim in dB (`-60..=12`). Fade cues never overwrite trim.
    #[serde(default)]
    pub trim_db: f32,
    /// QLab's "Integrated fade" checkbox.
    #[serde(default)]
    pub integrated_fade: bool,
    #[serde(default = "linear_curve")]
    pub integrated_fade_curve: FadeCurve,
    /// Lock the integrated fade to the cue's start/end rather than the file's natural ends.
    #[serde(default)]
    pub integrated_fade_locked: bool,
    /// Control points `(x, y)` in normalized `[0, 1]` coordinates for the integrated fade envelope.
    /// Empty means flat `1.0` across the whole envelope; endpoints `(0, 1)` and `(1, 1)` are implicit.
    #[serde(default)]
    pub integrated_fade_points: Vec<FadeCurvePoint>,
    pub levels: AudioLevels,
    pub slices: Vec<SliceMarker>,
}

impl Default for AudioCueData {
    fn default() -> Self {
        Self {
            device_uid: None,
            pan: 0.0,
            repeats: 0,
            file_path: None,
            patch_id: None,
            start_time_secs: 0.0,
            end_time_secs: None,
            rate: 1.0,
            infinite_loop: false,
            preserve_pitch: false,
            trim_db: 0.0,
            integrated_fade: false,
            integrated_fade_curve: FadeCurve::Linear,
            integrated_fade_locked: false,
            integrated_fade_points: Vec::new(),
            levels: AudioLevels::default(),
            slices: Vec::new(),
        }
    }
}

fn scurve() -> FadeCurve {
    FadeCurve::SCurve
}

fn default_true() -> bool {
    true
}

fn default_intensity() -> f64 {
    1.0
}

fn default_fade_duration() -> f64 {
    // QLab's Fade cue default duration.
    3.0
}

fn default_fade_db() -> Option<f32> {
    // QLab's Fade cue defaults to a 0 dB target level.
    Some(0.0)
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct FadeCueData {
    #[serde(default)]
    pub target_cue_id: Option<CueId>,
    #[serde(default = "default_fade_duration")]
    pub duration_secs: f64,
    #[serde(default = "scurve")]
    pub curve: FadeCurve,
    #[serde(default)]
    pub curve_shape: FadeCurveShape,
    #[serde(default)]
    pub audio_domain: FadeAudioDomain,
    #[serde(default = "default_intensity")]
    pub curve_intensity: f64,
    #[serde(default = "default_true")]
    pub mirror_curves: bool,
    #[serde(default)]
    pub custom_up_points: Vec<FadeCurvePoint>,
    #[serde(default)]
    pub custom_down_points: Vec<FadeCurvePoint>,
    #[serde(default = "default_fade_db")]
    pub target_master_db: Option<f32>,
    #[serde(default)]
    pub relative: bool,
    #[serde(default)]
    pub stop_target_when_done: bool,
}

impl FadeCueData {
    pub fn curve_spec(&self) -> FadeCurveSpec {
        FadeCurveSpec {
            shape: self.curve_shape,
            domain: self.audio_domain,
            intensity: self.curve_intensity,
            mirror_curves: self.mirror_curves,
            custom_up_points: self.custom_up_points.clone(),
            custom_down_points: self.custom_down_points.clone(),
        }
    }
}

impl Default for FadeCueData {
    fn default() -> Self {
        Self {
            target_cue_id: None,
            duration_secs: default_fade_duration(),
            curve: FadeCurve::SCurve,
            curve_shape: FadeCurveShape::SCurve,
            audio_domain: FadeAudioDomain::Slider,
            curve_intensity: default_intensity(),
            mirror_curves: true,
            custom_up_points: Vec::new(),
            custom_down_points: Vec::new(),
            target_master_db: default_fade_db(),
            relative: false,
            stop_target_when_done: false,
        }
    }
}

fn default_crossfade_secs() -> f64 {
    3.0
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct GroupCueData {
    pub mode: GroupMode,
    #[serde(default)]
    pub shuffle: bool,
    #[serde(default)]
    pub loop_playlist: bool,
    /// Crossfade between consecutive Playlist children.
    #[serde(default)]
    pub crossfade: bool,
    #[serde(default = "default_crossfade_secs")]
    pub crossfade_secs: f64,
    #[serde(default = "scurve")]
    pub crossfade_fade_out_curve: FadeCurve,
    #[serde(default = "scurve")]
    pub crossfade_fade_in_curve: FadeCurve,
    pub children: Vec<Cue>,
}

impl Default for GroupCueData {
    fn default() -> Self {
        Self {
            mode: GroupMode::Timeline,
            shuffle: false,
            loop_playlist: false,
            crossfade: false,
            crossfade_secs: 3.0,
            crossfade_fade_out_curve: FadeCurve::SCurve,
            crossfade_fade_in_curve: FadeCurve::SCurve,
            children: Vec::new(),
        }
    }
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct WaitCueData {
    pub duration_secs: f64,
}

impl Default for WaitCueData {
    fn default() -> Self {
        Self { duration_secs: 3.0 }
    }
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize, Default)]
pub struct ControlCueData {
    #[serde(default)]
    pub load_time: f64,
    #[serde(default)]
    pub assigned_number: String,
    pub action: ControlAction,
    pub target_cue_id: Option<CueId>,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub enum OscArg {
    Int(i32),
    Float(f32),
    String(String),
    Bool(bool),
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct NetworkCueData {
    #[serde(default)]
    pub destination: Option<(String, u16)>,
    pub patch_id: Option<PatchId>,
    pub osc_address: String,
    pub args: Vec<OscArg>,
}

impl Default for NetworkCueData {
    fn default() -> Self {
        Self {
            patch_id: None,
            osc_address: "/cue/go".to_owned(),
            destination: None,
            args: Vec::new(),
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub enum MidiMessageSpec {
    NoteOn {
        channel: u8,
        note: u8,
        velocity: u8,
    },
    NoteOff {
        channel: u8,
        note: u8,
        velocity: u8,
    },
    ControlChange {
        channel: u8,
        controller: u8,
        value: u8,
    },
    ProgramChange {
        channel: u8,
        program: u8,
    },
    Msc {
        device_id: u8,
        command_format: u8,
        command: u8,
        cue_number: String,
    },
}

impl Default for MidiMessageSpec {
    fn default() -> Self {
        Self::NoteOn {
            channel: 1,
            note: 60,
            velocity: 100,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize, Default)]
pub struct MidiCueData {
    #[serde(default)]
    pub destination: Option<String>,
    pub patch_id: Option<PatchId>,
    pub message: MidiMessageSpec,
}

/// Inbound MIDI trigger matching specification for a cue.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct MidiTriggerSpec {
    pub channel: u8,
    pub note_or_cc: u8,
    pub is_cc: bool,
}

/// External trigger configuration attached to any cue.
#[derive(Debug, Clone, PartialEq, Eq, Default, Serialize, Deserialize)]
pub struct TriggerConfig {
    pub hotkey: Option<String>,
    pub midi_trigger: Option<MidiTriggerSpec>,
    pub osc_trigger: Option<String>,
}

/// Discriminant tag for cue types.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
pub enum CueKind {
    Audio,
    Fade,
    Group,
    Wait,
    Control,
    Network,
    Midi,
    Memo,
}

impl CueKind {
    pub const ALL: [CueKind; 8] = [
        CueKind::Audio,
        CueKind::Group,
        CueKind::Fade,
        CueKind::Wait,
        CueKind::Control,
        CueKind::Network,
        CueKind::Midi,
        CueKind::Memo,
    ];

    pub fn label(self) -> &'static str {
        match self {
            CueKind::Audio => "Audio",
            CueKind::Fade => "Fade",
            CueKind::Group => "Group",
            CueKind::Wait => "Wait",
            CueKind::Control => "Control",
            CueKind::Network => "OSC",
            CueKind::Midi => "MIDI",
            CueKind::Memo => "Memo",
        }
    }
}

/// Type-specific payload for a cue.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(tag = "type", content = "data")]
pub enum CuePayload {
    Audio(AudioCueData),
    Fade(FadeCueData),
    Group(GroupCueData),
    Wait(WaitCueData),
    Control(ControlCueData),
    Network(NetworkCueData),
    Midi(MidiCueData),
    Memo,
}

/// A single show cue in a cue list.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct Cue {
    pub id: CueId,
    pub number: String,
    pub name: String,
    pub notes: String,
    pub color: CueColor,
    pub armed: bool,
    pub flagged: bool,
    /// QLab's per-cue "Auto-load" checkbox: load this cue when it becomes the standby cue.
    #[serde(default)]
    pub auto_load: bool,
    /// QLab's "Skip if disarmed": when disarmed, the cue is removed from the sequence
    /// entirely instead of only suppressing its action.
    #[serde(default)]
    pub skip_if_disarmed: bool,
    pub pre_wait_secs: f64,
    pub post_wait_secs: f64,
    pub continue_mode: ContinueMode,
    #[serde(default)]
    pub second_trigger_action: SecondTriggerAction,
    #[serde(default)]
    pub second_trigger_on_release: bool,
    pub triggers: TriggerConfig,
    pub payload: CuePayload,
}

impl Cue {
    fn base(number: impl Into<String>, name: impl Into<String>, payload: CuePayload) -> Self {
        Self {
            id: CueId::new(),
            number: number.into(),
            name: name.into(),
            notes: String::new(),
            color: CueColor::None,
            armed: true,
            flagged: false,
            auto_load: false,
            skip_if_disarmed: false,
            pre_wait_secs: 0.0,
            post_wait_secs: 0.0,
            continue_mode: ContinueMode::DoNotContinue,
            second_trigger_action: SecondTriggerAction::DoNothing,
            second_trigger_on_release: false,
            triggers: TriggerConfig::default(),
            payload,
        }
    }

    pub fn audio(
        number: impl Into<String>,
        name: impl Into<String>,
        file_path: Option<PathBuf>,
        patch_id: Option<PatchId>,
    ) -> Self {
        Self::base(
            number,
            name,
            CuePayload::Audio(AudioCueData {
                file_path,
                patch_id,
                ..Default::default()
            }),
        )
    }

    pub fn fade(number: impl Into<String>, name: impl Into<String>, target: Option<CueId>) -> Self {
        Self::base(
            number,
            name,
            CuePayload::Fade(FadeCueData {
                target_cue_id: target,
                ..Default::default()
            }),
        )
    }

    pub fn group(number: impl Into<String>, name: impl Into<String>, mode: GroupMode) -> Self {
        Self::base(
            number,
            name,
            CuePayload::Group(GroupCueData {
                mode,
                ..Default::default()
            }),
        )
    }

    pub fn wait(number: impl Into<String>, name: impl Into<String>, duration_secs: f64) -> Self {
        Self::base(number, name, CuePayload::Wait(WaitCueData { duration_secs }))
    }

    pub fn control(
        number: impl Into<String>,
        name: impl Into<String>,
        action: ControlAction,
        target: Option<CueId>,
    ) -> Self {
        Self::base(
            number,
            name,
            CuePayload::Control(ControlCueData {
                action,
                target_cue_id: target,
                ..Default::default()
            }),
        )
    }

    pub fn network(number: impl Into<String>, name: impl Into<String>, patch_id: Option<PatchId>) -> Self {
        Self::base(
            number,
            name,
            CuePayload::Network(NetworkCueData {
                patch_id,
                ..Default::default()
            }),
        )
    }

    pub fn midi(number: impl Into<String>, name: impl Into<String>, patch_id: Option<PatchId>) -> Self {
        Self::base(
            number,
            name,
            CuePayload::Midi(MidiCueData {
                patch_id,
                ..Default::default()
            }),
        )
    }

    pub fn memo(number: impl Into<String>, name: impl Into<String>) -> Self {
        Self::base(number, name, CuePayload::Memo)
    }

    /// Returns the cue's kind discriminant.
    pub fn kind(&self) -> CueKind {
        match &self.payload {
            CuePayload::Audio(_) => CueKind::Audio,
            CuePayload::Fade(_) => CueKind::Fade,
            CuePayload::Group(_) => CueKind::Group,
            CuePayload::Wait(_) => CueKind::Wait,
            CuePayload::Control(_) => CueKind::Control,
            CuePayload::Network(_) => CueKind::Network,
            CuePayload::Midi(_) => CueKind::Midi,
            CuePayload::Memo => CueKind::Memo,
        }
    }

    /// Estimated action duration in seconds (`None` when indeterminate or instant).
    pub fn action_duration_secs(&self) -> Option<f64> {
        match &self.payload {
            CuePayload::Audio(a) if a.infinite_loop => None,
            CuePayload::Audio(a) => a.end_time_secs.map(|end| {
                ((end - a.start_time_secs).max(0.0)) * (1.0 + f64::from(a.repeats)) / a.rate.max(0.01)
            }),
            CuePayload::Fade(f) => Some(f.duration_secs.max(0.0)),
            CuePayload::Wait(w) => Some(w.duration_secs.max(0.0)),
            CuePayload::Group(g) => {
                // Timeline group runs children concurrently, taking max child span.
                if g.children.is_empty() {
                    Some(0.0)
                } else {
                    match g.mode {
                        GroupMode::Timeline => g
                            .children
                            .iter()
                            .filter_map(|c| {
                                c.action_duration_secs()
                                    .map(|d| c.pre_wait_secs + d + c.post_wait_secs)
                            })
                            .reduce(f64::max),
                        _ => None,
                    }
                }
            }
            CuePayload::Control(_) | CuePayload::Network(_) | CuePayload::Midi(_) | CuePayload::Memo => None,
        }
    }

    /// Concise human-readable summary of the cue's target or media for cue-list display.
    pub fn target_summary(&self) -> String {
        match &self.payload {
            CuePayload::Audio(a) => match &a.file_path {
                Some(path) => path
                    .file_name()
                    .and_then(|n| n.to_str())
                    .unwrap_or("Audio File")
                    .to_owned(),
                None => "No audio file".to_owned(),
            },
            CuePayload::Fade(f) => {
                let target = if f.target_cue_id.is_some() {
                    "Target cue"
                } else {
                    "No target"
                };
                format!("{target} · {:.1}s", f.duration_secs)
            }
            CuePayload::Group(g) => format!("{} ({} cues)", g.mode.label(), g.children.len()),
            CuePayload::Wait(w) => format!("{:.2}s", w.duration_secs),
            CuePayload::Control(c) => {
                let target = if c.target_cue_id.is_some() {
                    "Target"
                } else {
                    "No target"
                };
                format!("{} → {target}", c.action.label())
            }
            CuePayload::Network(n) => n.osc_address.clone(),
            CuePayload::Midi(m) => match &m.message {
                MidiMessageSpec::NoteOn { channel, note, .. } => {
                    format!("Ch {channel} Note {note}")
                }
                MidiMessageSpec::NoteOff { channel, note, .. } => {
                    format!("Ch {channel} NoteOff {note}")
                }
                MidiMessageSpec::ControlChange {
                    channel,
                    controller,
                    value,
                } => format!("Ch {channel} CC{controller}={value}"),
                MidiMessageSpec::ProgramChange { channel, program } => {
                    format!("Ch {channel} PC {program}")
                }
                MidiMessageSpec::Msc { cue_number, .. } => format!("MSC Q{cue_number}"),
            },
            CuePayload::Memo => "Memo".to_owned(),
        }
    }

    pub fn is_group(&self) -> bool {
        matches!(self.payload, CuePayload::Group(_))
    }

    pub fn children(&self) -> &[Cue] {
        match &self.payload {
            CuePayload::Group(g) => &g.children,
            _ => &[],
        }
    }

    pub fn children_mut(&mut self) -> Option<&mut Vec<Cue>> {
        match &mut self.payload {
            CuePayload::Group(g) => Some(&mut g.children),
            _ => None,
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn older_show_json_defaults_new_inspector_fields() {
        let json = r#"{
            "id":"5f0d7e5a-9f3f-4f9d-bc1b-2fa6a1b2c3d4",
            "number":"1","name":"legacy","notes":"","color":"None",
            "armed":true,"flagged":false,"pre_wait_secs":0.0,"post_wait_secs":0.0,
            "continue_mode":"DoNotContinue",
            "triggers":{"hotkey":null,"midi_trigger":null,"osc_trigger":null},
            "payload":{"type":"Audio","data":{
                "file_path":null,"patch_id":null,"start_time_secs":0.0,
                "end_time_secs":null,"rate":1.0,"infinite_loop":false,
                "levels":{"master_db":0.0,"matrix":[[0.0,-96.0],[-96.0,0.0]]},
                "slices":[]
            }}
        }"#;
        let cue: Cue = serde_json::from_str(json).expect("legacy cue loads");
        assert_eq!(cue.second_trigger_action, SecondTriggerAction::DoNothing);
        assert!(!cue.second_trigger_on_release);
        assert!(!cue.auto_load);
        assert!(!cue.skip_if_disarmed);
        let CuePayload::Audio(audio) = cue.payload else {
            panic!("audio cue")
        };
        assert!(!audio.preserve_pitch);
        assert_eq!(audio.trim_db, 0.0);
        assert!(!audio.integrated_fade);
        assert_eq!(audio.integrated_fade_curve, FadeCurve::Linear);
        assert!(audio.integrated_fade_points.is_empty());
    }

    #[test]
    fn group_defaults_match_qlab_playlist_crossfade_defaults() {
        let group = GroupCueData::default();
        assert!(!group.crossfade);
        assert_eq!(group.crossfade_secs, 3.0);
        assert_eq!(group.crossfade_fade_out_curve, FadeCurve::SCurve);
        assert_eq!(group.crossfade_fade_in_curve, FadeCurve::SCurve);
    }

    #[test]
    fn fade_defaults_match_qlab_and_legacy_json_is_filled_in() {
        let fade = FadeCueData::default();
        assert_eq!(fade.duration_secs, 3.0);
        assert_eq!(fade.curve, FadeCurve::SCurve);
        assert_eq!(fade.target_master_db, Some(0.0));
        assert!(!fade.stop_target_when_done);
        assert!(!fade.relative);

        // A legacy document written before these fields existed still loads.
        let legacy = r#"{
            "id":"5f0d7e5a-9f3f-4f9d-bc1b-2fa6a1b2c3d4",
            "number":"1","name":"legacy fade","notes":"","color":"None",
            "armed":true,"flagged":false,"pre_wait_secs":0.0,"post_wait_secs":0.0,
            "continue_mode":"DoNotContinue",
            "triggers":{"hotkey":null,"midi_trigger":null,"osc_trigger":null},
            "payload":{"type":"Fade","data":{"target_cue_id":null}}
        }"#;
        let cue: Cue = serde_json::from_str(legacy).expect("legacy fade cue loads");
        let CuePayload::Fade(fade) = cue.payload else {
            panic!("fade cue")
        };
        assert_eq!(fade.duration_secs, 3.0);
        assert_eq!(fade.curve, FadeCurve::SCurve);
        assert_eq!(fade.curve_shape, FadeCurveShape::SCurve);
        assert_eq!(fade.audio_domain, FadeAudioDomain::Slider);
        assert_eq!(fade.curve_intensity, 1.0);
        assert!(fade.mirror_curves);
        assert!(fade.custom_up_points.is_empty());
        assert!(fade.custom_down_points.is_empty());
        assert_eq!(fade.target_master_db, Some(0.0));
        assert!(!fade.stop_target_when_done);
    }

    #[test]
    fn qlab_fade_curve_spec_matches_parametric_mirror_and_bezier() {
        let mut spec = FadeCurveSpec {
            shape: FadeCurveShape::Parametric,
            intensity: 1.0,
            ..Default::default()
        };
        assert!((spec.evaluate_up(0.5) - 0.75).abs() < 1e-6);
        assert!((spec.evaluate_up(0.3) - 0.51).abs() < 1e-6);
        assert!((spec.evaluate_down(0.3) - 0.91).abs() < 1e-6);

        spec.intensity = 3.0;
        assert!((spec.evaluate_up(0.3) - 0.7599).abs() < 1e-4);
        assert!((spec.evaluate_up(0.5) - 0.9375).abs() < 1e-4);

        spec.shape = FadeCurveShape::Custom;
        spec.mirror_curves = true;
        spec.custom_up_points = vec![FadeCurvePoint { x: 0.25, y: 0.78 }];
        // Quadratic Bézier at u=0.5 has x=0.375, y=0.64.
        assert!((spec.evaluate_up(0.375) - 0.64).abs() < 1e-3);
        assert!((spec.evaluate_down(0.625) - 0.64).abs() < 1e-3);

        // Unmirrored down curve stays independent.
        spec.mirror_curves = false;
        spec.custom_down_points = Vec::new();
        assert!((spec.evaluate_down(0.5) - 0.5).abs() < 1e-6);

        // Slider domain follows cube-law console taper.
        spec.shape = FadeCurveShape::Linear;
        spec.domain = FadeAudioDomain::Slider;
        assert!((spec.interpolate_gain(0.0, 1.0, 0.5) - 0.125).abs() < 1e-4);
        spec.domain = FadeAudioDomain::Linear;
        assert!((spec.interpolate_gain(0.0, 1.0, 0.5) - 0.5).abs() < 1e-4);
    }
}
