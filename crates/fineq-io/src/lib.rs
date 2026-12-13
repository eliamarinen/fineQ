//! MIDI and OSC / Network I/O interfaces for fineQ.
//!
//! Phase 5 integrates `midir` (CoreMIDI / WinMM) and `rosc` (UDP/TCP) behind this interface.

pub mod proto;
pub mod udp;

use fineq_model::{CueId, MidiCueData, MidiPatch, NetworkCueData, NetworkPatch};
use thiserror::Error;
use tracing::debug;

#[derive(Debug, Error)]
pub enum IoError {
    #[error("network/OSC error: {0}")]
    Network(String),
    #[error("MIDI error: {0}")]
    Midi(String),
}

/// Outbound control commands dispatched when MIDI or Network cues fire.
#[derive(Debug, Clone)]
pub enum OutboundControl {
    SendOsc {
        cue_id: CueId,
        data: NetworkCueData,
        patch: Option<NetworkPatch>,
    },
    SendMidi {
        cue_id: CueId,
        data: MidiCueData,
        patch: Option<MidiPatch>,
    },
}

/// Inbound show-control events received from OSC remotes, MIDI triggers, or hotkeys.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum InboundTriggerEvent {
    Go,
    Panic,
    StopAll,
    PauseAll,
    ResumeAll,
    ResetAll,
    StartCueByNumber(String),
    StopCueByNumber(String),
    PlayheadNext,
    PlayheadPrev,
}

/// Trait abstracting outbound/inbound MIDI & OSC transport.
pub trait IoTransport: Send {
    fn send(&mut self, command: OutboundControl) -> Result<(), IoError>;
    fn poll_inbound(&mut self) -> Vec<InboundTriggerEvent>;
}

/// In-memory / logging transport used in Phase 1 and headless testing.
#[derive(Debug, Default)]
pub struct StubIoTransport {
    pub sent_log: Vec<OutboundControl>,
}

impl IoTransport for StubIoTransport {
    fn send(&mut self, command: OutboundControl) -> Result<(), IoError> {
        debug!(?command, "io stub: outbound control");
        self.sent_log.push(command);
        Ok(())
    }

    fn poll_inbound(&mut self) -> Vec<InboundTriggerEvent> {
        Vec::new()
    }
}
