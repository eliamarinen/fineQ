//! Real-time audio engine interfaces and Phase 1 headless backend for fineQ.
//!
//! Phase 2 replaces the stub playback tracker with a lock-free `cpal` + `symphonia` + `rubato`
//! real-time voice pool and disk streaming thread while keeping this public contract intact.

pub mod dsp;

use fineq_model::{AudioCueData, AudioPatch, CueId, FadeCurve, FadeCurveSpec};
use std::collections::HashMap;
use thiserror::Error;
use tracing::debug;

#[derive(Debug, Error)]
pub enum AudioError {
    #[error("audio device error: {0}")]
    Device(String),
    #[error("failed to decode audio file: {0}")]
    Decode(String),
}

/// Snapshot of peak/RMS output levels in linear `[0.0, 1.0+]` amplitude.
#[derive(Debug, Clone, Copy, Default)]
pub struct ChannelMeter {
    pub peak: f32,
    pub rms: f32,
}

/// Commands dispatched from `fineq-engine` to the audio engine.
#[derive(Debug, Clone)]
pub enum AudioCommand {
    Devamp {
        cue_id: CueId,
    },
    LoadCue {
        cue_id: CueId,
        data: AudioCueData,
        patch: Option<AudioPatch>,
    },
    StartCue {
        cue_id: CueId,
        data: AudioCueData,
        patch: Option<AudioPatch>,
        /// Audition output device override (preview playback on a separate device).
        audition_device: Option<String>,
    },
    PauseCue {
        cue_id: CueId,
    },
    ResumeCue {
        cue_id: CueId,
    },
    StopCue {
        cue_id: CueId,
    },
    FadeCue {
        fade_id: CueId,
        relative: bool,
        cue_id: CueId,
        target_master_db: f32,
        duration_secs: f64,
        curve: FadeCurve,
        stop_on_complete: bool,
        /// Seeds the fade from a known gain (used for crossfade fade-in).
        from_master_db: Option<f32>,
        /// Optional QLab-style curve shape, audio domain, parametric intensity, and Bézier points.
        spec: Option<FadeCurveSpec>,
    },
    PanicFadeAll {
        duration_secs: f64,
    },
    HardStopAll,
}

/// Trait abstracting the audio backend so `fineq-engine` can run headless or on real hardware.
pub trait AudioBackend: Send {
    fn send(&mut self, command: AudioCommand) -> Result<(), AudioError>;
    fn active_voice_count(&self) -> usize;
    fn master_meters(&self) -> Vec<ChannelMeter>;
    fn is_cue_playing(&self, cue_id: CueId) -> bool;
}

/// Lightweight in-memory audio backend used in Phase 1 and headless engine tests.
#[derive(Debug, Default)]
pub struct StubAudioBackend {
    active_cues: HashMap<CueId, bool>,
    master_channels: Vec<ChannelMeter>,
}

impl StubAudioBackend {
    pub fn new(output_channels: usize) -> Self {
        Self {
            active_cues: HashMap::new(),
            master_channels: vec![ChannelMeter::default(); output_channels.max(2)],
        }
    }
}

impl AudioBackend for StubAudioBackend {
    fn send(&mut self, command: AudioCommand) -> Result<(), AudioError> {
        match command {
            AudioCommand::Devamp { .. } => {}
            AudioCommand::LoadCue { cue_id, .. } => {
                debug!(%cue_id, "audio stub: pre-load cue");
            }
            AudioCommand::StartCue { cue_id, .. } => {
                debug!(%cue_id, "audio stub: start cue");
                self.active_cues.insert(cue_id, true);
            }
            AudioCommand::PauseCue { cue_id } => {
                if let Some(playing) = self.active_cues.get_mut(&cue_id) {
                    *playing = false;
                }
            }
            AudioCommand::ResumeCue { cue_id } => {
                if let Some(playing) = self.active_cues.get_mut(&cue_id) {
                    *playing = true;
                }
            }
            AudioCommand::StopCue { cue_id } => {
                self.active_cues.remove(&cue_id);
            }
            AudioCommand::FadeCue { cue_id, .. } => {
                debug!(%cue_id, "audio stub: fade cue");
            }
            AudioCommand::PanicFadeAll { duration_secs } => {
                debug!(duration_secs, "audio stub: panic fade all");
            }
            AudioCommand::HardStopAll => {
                self.active_cues.clear();
            }
        }
        Ok(())
    }

    fn active_voice_count(&self) -> usize {
        self.active_cues.values().filter(|&&playing| playing).count()
    }

    fn master_meters(&self) -> Vec<ChannelMeter> {
        self.master_channels.clone()
    }

    fn is_cue_playing(&self, cue_id: CueId) -> bool {
        self.active_cues.get(&cue_id).copied().unwrap_or(false)
    }
}
