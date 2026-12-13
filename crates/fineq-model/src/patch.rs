use crate::ids::PatchId;
use serde::{Deserialize, Serialize};

/// Logical multi-channel audio output patch mapped to a physical device.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct AudioPatch {
    pub id: PatchId,
    pub name: String,
    /// Physical audio output device name (`None` uses the OS default output device).
    pub device_name: Option<String>,
    /// Logical channel count exposed by this patch (e.g. 2 for stereo, 8 for 8-out).
    pub channels: u16,
    /// Maps logical patch channel index -> 0-based physical device channel index.
    pub channel_routing: Vec<u16>,
}

impl AudioPatch {
    /// Creates a default stereo patch targeting the system default output device.
    pub fn default_stereo() -> Self {
        Self {
            id: PatchId::new(),
            name: "Main Stereo".to_owned(),
            device_name: None,
            channels: 2,
            channel_routing: vec![0, 1],
        }
    }
}

/// Logical MIDI output patch mapped to a physical or virtual MIDI port.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct MidiPatch {
    pub id: PatchId,
    pub name: String,
    pub port_name: Option<String>,
}

impl MidiPatch {
    pub fn default_patch() -> Self {
        Self {
            id: PatchId::new(),
            name: "MIDI Out 1".to_owned(),
            port_name: None,
        }
    }
}

/// Logical OSC/UDP network destination patch.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct NetworkPatch {
    pub id: PatchId,
    pub name: String,
    pub host: String,
    pub port: u16,
}

impl NetworkPatch {
    pub fn default_local() -> Self {
        Self {
            id: PatchId::new(),
            name: "Localhost OSC".to_owned(),
            host: "127.0.0.1".to_owned(),
            port: 53000,
        }
    }
}

/// Collection of logical hardware patches for a show.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct PatchBank {
    pub audio: Vec<AudioPatch>,
    pub midi: Vec<MidiPatch>,
    pub network: Vec<NetworkPatch>,
}

impl Default for PatchBank {
    fn default() -> Self {
        Self {
            audio: vec![AudioPatch::default_stereo()],
            midi: vec![MidiPatch::default_patch()],
            network: vec![NetworkPatch::default_local()],
        }
    }
}

impl PatchBank {
    /// Returns the ID of the primary (first) audio patch, if one exists.
    pub fn default_audio_patch_id(&self) -> Option<PatchId> {
        self.audio.first().map(|p| p.id)
    }

    pub fn default_midi_patch_id(&self) -> Option<PatchId> {
        self.midi.first().map(|p| p.id)
    }

    pub fn default_network_patch_id(&self) -> Option<PatchId> {
        self.network.first().map(|p| p.id)
    }
}
