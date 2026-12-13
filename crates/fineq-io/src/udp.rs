//! UDP OSC transport: sends OSC cues and listens for remote-control messages.

use crate::proto::{decode_osc_packet, encode_osc, osc_to_trigger, OscMessage};
use crate::{InboundTriggerEvent, IoError, IoTransport, OutboundControl};
use std::net::UdpSocket;
use std::sync::mpsc::{channel, Receiver};
use std::time::Duration;
use tracing::warn;

pub struct UdpTransport {
    socket: UdpSocket,
    rx: Option<Receiver<InboundTriggerEvent>>,
}

impl UdpTransport {
    /// Creates a transport; when `listen_port` is `Some`, spawns a listener thread.
    pub fn new(listen_port: Option<u16>) -> Result<Self, IoError> {
        let socket = UdpSocket::bind("0.0.0.0:0").map_err(|e| IoError::Network(e.to_string()))?;
        let rx = match listen_port {
            Some(port) => {
                let l = UdpSocket::bind(("0.0.0.0", port)).map_err(|e| IoError::Network(e.to_string()))?;
                l.set_read_timeout(Some(Duration::from_millis(250))).ok();
                let (tx, rx) = channel();
                std::thread::spawn(move || {
                    let mut buf = [0u8; 2048];
                    loop {
                        match l.recv_from(&mut buf) {
                            Ok((n, _)) => {
                                for m in decode_osc_packet(&buf[..n]) {
                                    if let Some(ev) = osc_to_trigger(&m)
                                        && tx.send(ev).is_err()
                                    {
                                        return;
                                    }
                                }
                            }
                            Err(e) if matches!(e.kind(), std::io::ErrorKind::WouldBlock | std::io::ErrorKind::TimedOut) => {}
                            Err(e) => {
                                warn!("osc listener stopped: {e}");
                                return;
                            }
                        }
                    }
                });
                Some(rx)
            }
            None => None,
        };
        Ok(Self { socket, rx })
    }
}

impl IoTransport for UdpTransport {
    fn send(&mut self, command: OutboundControl) -> Result<(), IoError> {
        match command {
            OutboundControl::SendOsc { data, patch, .. } => {
                let Some(p) = patch else {
                    return Err(IoError::Network("no network patch".into()));
                };
                let bytes = encode_osc(&OscMessage { address: data.osc_address, args: data.args });
                self.socket
                    .send_to(&bytes, (p.host.as_str(), p.port))
                    .map_err(|e| IoError::Network(e.to_string()))?;
                Ok(())
            }
            // MIDI device output arrives with the `midir` layer.
            OutboundControl::SendMidi { .. } => Err(IoError::Midi("no MIDI backend attached".into())),
        }
    }

    fn poll_inbound(&mut self) -> Vec<InboundTriggerEvent> {
        self.rx.as_ref().map(|rx| rx.try_iter().collect()).unwrap_or_default()
    }
}
