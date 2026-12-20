use super::*;
use fineq_audio::{AudioBackend, AudioCommand, AudioError, ChannelMeter};
use fineq_io::{InboundTriggerEvent, IoError, IoTransport, OutboundControl, proto};
use std::collections::HashMap;

#[derive(Clone, Debug, uniffi::Enum)]
pub enum OutputEvent {
    Devamp {
        id: String,
    },
    Audio {
        id: String,
        token: u64,
        path: String,
        start: f64,
        end: Option<f64>,
        rate: f64,
        looping: bool,
        level: f32,
        /// Independent cue volume trim in dB; Fade cues never modify this gain.
        trim_db: f32,
        integrated_fade: bool,
        integrated_fade_curve: CurveDto,
        integrated_fade_locked: bool,
        integrated_fade_points: Vec<FadeCurvePointDto>,
        load_only: bool,
        device: Option<String>,
        pan: f32,
        repeats: u16,
        preserve_pitch: bool,
        /// Playback is an audition/preview routed to the audition device.
        audition: bool,
    },
    Fade {
        id: String,
        target: String,
        db: f32,
        duration: f64,
        curve: CurveDto,
        relative: bool,
        /// Stop the target when the fade completes.
        stop_at_end: bool,
        /// When set, the fade starts from this gain instead of the voice's current level.
        from_db: Option<f32>,
        /// Optional QLab-style shaping spec for Fade cues.
        spec: Option<FadeCurveSpecDto>,
    },
    Pause {
        id: String,
        paused: bool,
    },
    Stop {
        id: String,
    },
    Panic {
        duration: f64,
    },
    StopAll,
    Osc {
        id: String,
        host: String,
        port: u16,
        packet: Vec<u8>,
    },
    Midi {
        id: String,
        destination: Option<String>,
        packet: Vec<u8>,
    },
}

/// Implementations must enqueue work, never call back into Core under the engine lock.
#[uniffi::export(callback_interface)]
pub trait OutputSink: Send + Sync {
    fn enqueue(&self, event: OutputEvent);
}

pub type Voices = Arc<Mutex<HashMap<CueId, u64>>>;

pub struct Audio {
    pub sink: Arc<dyn OutputSink>,
    pub voices: Voices,
    pub token: u64,
}

impl AudioBackend for Audio {
    fn send(&mut self, command: AudioCommand) -> Result<(), AudioError> {
        let paused = matches!(command, AudioCommand::PauseCue { .. });
        let event = match command {
            AudioCommand::Devamp { cue_id } => OutputEvent::Devamp {
                id: cue_id.to_string(),
            },
            AudioCommand::StartCue {
                cue_id,
                data,
                patch,
                audition_device,
            } => {
                self.token = self.token.wrapping_add(1);
                lock(&self.voices).insert(cue_id, self.token);
                let audition = audition_device.is_some();
                let device = audition_device
                    .or_else(|| data.device_uid.clone())
                    .or_else(|| patch.as_ref().and_then(|p| p.device_name.clone()));
                OutputEvent::Audio {
                    id: cue_id.to_string(),
                    token: self.token,
                    load_only: false,
                    path: data.file_path.unwrap_or_default().display().to_string(),
                    start: data.start_time_secs,
                    end: data.end_time_secs,
                    rate: data.rate,
                    looping: data.infinite_loop,
                    level: data.levels.master_db,
                    trim_db: data.trim_db,
                    integrated_fade: data.integrated_fade,
                    integrated_fade_curve: data.integrated_fade_curve.into(),
                    integrated_fade_locked: data.integrated_fade_locked,
                    integrated_fade_points: data
                        .integrated_fade_points
                        .iter()
                        .copied()
                        .map(Into::into)
                        .collect(),
                    device,
                    pan: data.pan,
                    repeats: data.repeats,
                    preserve_pitch: data.preserve_pitch,
                    audition,
                }
            }
            AudioCommand::LoadCue {
                cue_id,
                data,
                patch,
            } => {
                self.token = self.token.wrapping_add(1);
                let device = data
                    .device_uid
                    .clone()
                    .or_else(|| patch.as_ref().and_then(|p| p.device_name.clone()));
                OutputEvent::Audio {
                    id: cue_id.to_string(),
                    token: self.token,
                    load_only: true,
                    path: data.file_path.unwrap_or_default().display().to_string(),
                    start: data.start_time_secs,
                    end: data.end_time_secs,
                    rate: data.rate,
                    looping: data.infinite_loop,
                    level: data.levels.master_db,
                    trim_db: data.trim_db,
                    integrated_fade: data.integrated_fade,
                    integrated_fade_curve: data.integrated_fade_curve.into(),
                    integrated_fade_locked: data.integrated_fade_locked,
                    integrated_fade_points: data
                        .integrated_fade_points
                        .iter()
                        .copied()
                        .map(Into::into)
                        .collect(),
                    device,
                    pan: data.pan,
                    repeats: data.repeats,
                    preserve_pitch: data.preserve_pitch,
                    audition: false,
                }
            }
            AudioCommand::PauseCue { cue_id } | AudioCommand::ResumeCue { cue_id } => OutputEvent::Pause {
                id: cue_id.to_string(),
                paused,
            },
            AudioCommand::StopCue { cue_id } => {
                lock(&self.voices).remove(&cue_id);
                OutputEvent::Stop {
                    id: cue_id.to_string(),
                }
            }
            AudioCommand::FadeCue {
                fade_id,
                cue_id,
                target_master_db,
                duration_secs,
                curve,
                relative,
                stop_on_complete,
                from_master_db,
                spec,
            } => OutputEvent::Fade {
                id: fade_id.to_string(),
                target: cue_id.to_string(),
                db: target_master_db,
                duration: duration_secs,
                curve: curve.into(),
                relative,
                stop_at_end: stop_on_complete,
                from_db: from_master_db,
                spec: spec.map(Into::into),
            },
            AudioCommand::PanicFadeAll { duration_secs } => OutputEvent::Panic {
                duration: duration_secs,
            },
            AudioCommand::HardStopAll => {
                lock(&self.voices).clear();
                OutputEvent::StopAll
            }
        };
        self.sink.enqueue(event);
        Ok(())
    }

    fn is_cue_playing(&self, id: CueId) -> bool {
        lock(&self.voices).contains_key(&id)
    }
    fn active_voice_count(&self) -> usize {
        lock(&self.voices).len()
    }
    fn master_meters(&self) -> Vec<ChannelMeter> {
        vec![]
    }
}

pub struct Control(pub Arc<dyn OutputSink>);

impl IoTransport for Control {
    fn send(&mut self, command: OutboundControl) -> Result<(), IoError> {
        self.0.enqueue(match command {
            OutboundControl::SendOsc { cue_id, data, patch } => {
                let (host, port) = data
                    .destination
                    .or_else(|| patch.map(|p| (p.host, p.port)))
                    .unwrap_or_default();
                let packet = proto::encode_osc(&proto::OscMessage {
                    address: data.osc_address,
                    args: data.args,
                });
                OutputEvent::Osc {
                    id: cue_id.to_string(),
                    host,
                    port,
                    packet,
                }
            }
            OutboundControl::SendMidi { cue_id, data, patch } => OutputEvent::Midi {
                id: cue_id.to_string(),
                destination: data.destination.or_else(|| patch.and_then(|p| p.port_name)),
                packet: proto::midi_bytes(&data.message),
            },
        });
        Ok(())
    }

    fn poll_inbound(&mut self) -> Vec<InboundTriggerEvent> {
        vec![]
    }
}
