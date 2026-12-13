//! Dependency-free OSC 1.0 codec, MIDI/MSC byte encoding, and a UDP transport.

use fineq_model::{MidiMessageSpec, OscArg};

/// A decoded OSC message.
#[derive(Debug, Clone, PartialEq)]
pub struct OscMessage {
    pub address: String,
    pub args: Vec<OscArg>,
}

fn pad4(buf: &mut Vec<u8>) {
    while buf.len() % 4 != 0 {
        buf.push(0);
    }
}

fn put_str(buf: &mut Vec<u8>, s: &str) {
    buf.extend_from_slice(s.as_bytes());
    buf.push(0);
    pad4(buf);
}

pub fn encode_osc(msg: &OscMessage) -> Vec<u8> {
    let mut b = Vec::new();
    put_str(&mut b, &msg.address);
    let mut tags = String::from(",");
    for a in &msg.args {
        tags.push(match a {
            OscArg::Int(_) => 'i',
            OscArg::Float(_) => 'f',
            OscArg::String(_) => 's',
            OscArg::Bool(true) => 'T',
            OscArg::Bool(false) => 'F',
        });
    }
    put_str(&mut b, &tags);
    for a in &msg.args {
        match a {
            OscArg::Int(i) => b.extend(i.to_be_bytes()),
            OscArg::Float(f) => b.extend(f.to_be_bytes()),
            OscArg::String(s) => put_str(&mut b, s),
            OscArg::Bool(_) => {}
        }
    }
    b
}

fn read_str(data: &[u8], pos: &mut usize) -> Option<String> {
    let rest = data.get(*pos..)?;
    let end = rest.iter().position(|&c| c == 0)?;
    let s = std::str::from_utf8(&rest[..end]).ok()?.to_owned();
    *pos += (end + 1).div_ceil(4) * 4;
    Some(s)
}

/// Decodes one OSC message; bundles are flattened into their contained messages.
pub fn decode_osc_packet(data: &[u8]) -> Vec<OscMessage> {
    decode_nested(data, 0)
}

fn decode_nested(data: &[u8], depth: usize) -> Vec<OscMessage> {
    if depth > 16 {
        return Vec::new();
    }
    if data.starts_with(b"#bundle\0") {
        let mut out = Vec::new();
        let mut pos = 16;
        while pos + 4 <= data.len() {
            let len = u32::from_be_bytes(data[pos..pos + 4].try_into().unwrap()) as usize;
            pos += 4;
            let Some(el) = data.get(pos..pos + len) else { break };
            out.extend(decode_nested(el, depth + 1));
            pos += len;
        }
        return out;
    }
    decode_osc_message(data).into_iter().collect()
}

fn decode_osc_message(data: &[u8]) -> Option<OscMessage> {
    let mut pos = 0;
    let address = read_str(data, &mut pos)?;
    if !address.starts_with('/') {
        return None;
    }
    let tags = if pos < data.len() {
        read_str(data, &mut pos)?
    } else {
        ",".into()
    };
    let mut args = Vec::new();
    for t in tags.strip_prefix(',')?.chars() {
        match t {
            'i' => {
                args.push(OscArg::Int(i32::from_be_bytes(
                    data.get(pos..pos + 4)?.try_into().ok()?,
                )));
                pos += 4;
            }
            'f' => {
                args.push(OscArg::Float(f32::from_be_bytes(
                    data.get(pos..pos + 4)?.try_into().ok()?,
                )));
                pos += 4;
            }
            's' => args.push(OscArg::String(read_str(data, &mut pos)?)),
            'T' => args.push(OscArg::Bool(true)),
            'F' => args.push(OscArg::Bool(false)),
            _ => return None,
        }
    }
    Some(OscMessage { address, args })
}

/// Maps a remote-control OSC message onto an engine trigger.
pub fn osc_to_trigger(msg: &OscMessage) -> Option<crate::InboundTriggerEvent> {
    use crate::InboundTriggerEvent as E;
    let parts: Vec<&str> = msg.address.trim_matches('/').split('/').collect();
    match parts.as_slice() {
        ["go"] => Some(E::Go),
        ["panic"] => Some(E::Panic),
        ["stop"] | ["workspace", "stopAll"] => Some(E::StopAll),
        ["pause"] | ["workspace", "pauseAll"] => Some(E::PauseAll),
        ["resume"] | ["workspace", "resumeAll"] => Some(E::ResumeAll),
        ["reset"] | ["workspace", "resetAll"] => Some(E::ResetAll),
        ["playhead", "next"] => Some(E::PlayheadNext),
        ["playhead", "previous"] => Some(E::PlayheadPrev),
        ["cue", n, "start"] => Some(E::StartCueByNumber((*n).to_owned())),
        ["cue", n, "stop"] => Some(E::StopCueByNumber((*n).to_owned())),
        _ => None,
    }
}

/// Encodes a MIDI message to wire bytes (channels are 1-based in the model).
pub fn midi_bytes(spec: &MidiMessageSpec) -> Vec<u8> {
    let ch = |c: u8| c.clamp(1, 16) - 1;
    let d = |v: u8| v & 0x7F;
    match spec {
        MidiMessageSpec::NoteOn {
            channel,
            note,
            velocity,
        } => vec![0x90 | ch(*channel), d(*note), d(*velocity)],
        MidiMessageSpec::NoteOff {
            channel,
            note,
            velocity,
        } => vec![0x80 | ch(*channel), d(*note), d(*velocity)],
        MidiMessageSpec::ControlChange {
            channel,
            controller,
            value,
        } => {
            vec![0xB0 | ch(*channel), d(*controller), d(*value)]
        }
        MidiMessageSpec::ProgramChange { channel, program } => vec![0xC0 | ch(*channel), d(*program)],
        MidiMessageSpec::Msc {
            device_id,
            command_format,
            command,
            cue_number,
        } => {
            let mut v = vec![0xF0, 0x7F, d(*device_id), 0x02, d(*command_format), d(*command)];
            v.extend(cue_number.bytes().filter(|b| b.is_ascii_graphic()));
            v.push(0xF7);
            v
        }
    }
}

/// Parses an inbound 3-byte MIDI message into `(is_cc, channel_1_based, number)`.
pub fn parse_midi_trigger(bytes: &[u8]) -> Option<(bool, u8, u8)> {
    let (&status, rest) = bytes.split_first()?;
    let channel = (status & 0x0F) + 1;
    match (status & 0xF0, rest) {
        (0x90, [n, v, ..]) if *v > 0 => Some((false, channel, *n)),
        (0xB0, [c, v, ..]) if *v > 0 => Some((true, channel, *c)),
        _ => None,
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::InboundTriggerEvent as E;

    #[test]
    fn osc_round_trip() {
        let m = OscMessage {
            address: "/eos/cue/1/fire".into(),
            args: vec![
                OscArg::Int(-7),
                OscArg::Float(1.5),
                OscArg::String("hi".into()),
                OscArg::Bool(true),
            ],
        };
        let bytes = encode_osc(&m);
        assert_eq!(bytes.len() % 4, 0);
        assert_eq!(decode_osc_packet(&bytes), vec![m]);
    }

    #[test]
    fn osc_known_wire_format() {
        let b = encode_osc(&OscMessage {
            address: "/go".into(),
            args: vec![],
        });
        assert_eq!(b, b"/go\0,\0\0\0");
    }

    #[test]
    fn osc_bundle_flattens() {
        let m1 = encode_osc(&OscMessage {
            address: "/go".into(),
            args: vec![],
        });
        let m2 = encode_osc(&OscMessage {
            address: "/panic".into(),
            args: vec![],
        });
        let mut b = b"#bundle\0".to_vec();
        b.extend([0u8; 8]);
        for m in [&m1, &m2] {
            b.extend((m.len() as u32).to_be_bytes());
            b.extend(m.iter());
        }
        assert_eq!(decode_osc_packet(&b).len(), 2);
    }

    #[test]
    fn remote_control_mapping() {
        let msg = |a: &str| OscMessage {
            address: a.into(),
            args: vec![],
        };
        assert_eq!(osc_to_trigger(&msg("/go")), Some(E::Go));
        assert_eq!(
            osc_to_trigger(&msg("/cue/2.1/start")),
            Some(E::StartCueByNumber("2.1".into()))
        );
        assert_eq!(osc_to_trigger(&msg("/playhead/previous")), Some(E::PlayheadPrev));
        assert_eq!(osc_to_trigger(&msg("/pause")), Some(E::PauseAll));
        assert_eq!(osc_to_trigger(&msg("/resume")), Some(E::ResumeAll));
        assert_eq!(osc_to_trigger(&msg("/workspace/resetAll")), Some(E::ResetAll));
        assert_eq!(osc_to_trigger(&msg("/nope")), None);
    }

    #[test]
    fn midi_encoding() {
        assert_eq!(
            midi_bytes(&MidiMessageSpec::NoteOn {
                channel: 1,
                note: 60,
                velocity: 100
            }),
            [0x90, 60, 100]
        );
        assert_eq!(
            midi_bytes(&MidiMessageSpec::ProgramChange {
                channel: 16,
                program: 5
            }),
            [0xCF, 5]
        );
        let msc = midi_bytes(&MidiMessageSpec::Msc {
            device_id: 1,
            command_format: 1,
            command: 1,
            cue_number: "12".into(),
        });
        assert_eq!(msc, [0xF0, 0x7F, 1, 2, 1, 1, b'1', b'2', 0xF7]);
        assert_eq!(parse_midi_trigger(&[0x90, 60, 100]), Some((false, 1, 60)));
        assert_eq!(parse_midi_trigger(&[0x90, 60, 0]), None);
    }
}
