//! Dependency-free real-time DSP core: voice pool, matrix mixer, sample-accurate fades, meters.
//!
//! `render` never allocates: all voices live in a pre-sized pool and buffers are caller-provided.
//! A device layer (`cpal`) only needs to call [`Mixer::render`] from its output callback.

use fineq_model::{AudioLevels, CueId, FadeCurve};
use std::sync::Arc;

pub const MAX_VOICES: usize = 128;
const SILENCE_DB: f32 = -60.0;

/// Converts dB to linear gain; anything at or below -60 dB is treated as silence.
pub fn db_to_gain(db: f32) -> f32 {
    if db <= SILENCE_DB { 0.0 } else { 10f32.powf(db / 20.0) }
}

/// Decoded interleaved f32 PCM, shared between voices without copying.
#[derive(Debug, Clone)]
pub struct Pcm {
    pub samples: Arc<Vec<f32>>,
    pub channels: usize,
    pub sample_rate: u32,
}

impl Pcm {
    pub fn frames(&self) -> usize {
        self.samples.len() / self.channels.max(1)
    }
}

#[derive(Debug, Clone, Copy)]
struct Ramp {
    start: f32,
    end: f32,
    total: u64,
    pos: u64,
    curve: FadeCurve,
    stop_on_complete: bool,
}

struct Voice {
    cue_id: CueId,
    pcm: Pcm,
    pos: usize,
    looping: bool,
    paused: bool,
    gain: f32,
    ramp: Option<Ramp>,
    /// Flat `[in_ch * out_ch]` linear crosspoint gains.
    matrix: Vec<f32>,
    out_ch: usize,
}

impl Voice {
    /// Adds this voice into `out`; returns `false` when the voice has finished.
    fn render(&mut self, out: &mut [f32]) -> bool {
        if self.paused {
            return true;
        }
        let in_ch = self.pcm.channels;
        let frames = out.len() / self.out_ch;
        let total = self.pcm.frames();
        for f in 0..frames {
            if self.pos >= total {
                if self.looping && total > 0 {
                    self.pos = 0;
                } else {
                    return false;
                }
            }
            if let Some(r) = &mut self.ramp {
                let t = if r.total == 0 { 1.0 } else { r.pos as f64 / r.total as f64 };
                self.gain = r.start + (r.end - r.start) * r.curve.evaluate(t) as f32;
                r.pos += 1;
                if r.pos > r.total {
                    self.gain = r.end;
                    let stop = r.stop_on_complete;
                    self.ramp = None;
                    if stop {
                        return false;
                    }
                }
            }
            let base = self.pos * in_ch;
            for ic in 0..in_ch {
                let s = self.pcm.samples[base + ic] * self.gain;
                let row = &self.matrix[ic * self.out_ch..(ic + 1) * self.out_ch];
                let o = &mut out[f * self.out_ch..(f + 1) * self.out_ch];
                for (dst, g) in o.iter_mut().zip(row) {
                    *dst += s * g;
                }
            }
            self.pos += 1;
        }
        true
    }
}

/// Per-output-channel level readout.
#[derive(Debug, Clone, Copy, Default, PartialEq)]
pub struct Meter {
    pub peak: f32,
    pub rms: f32,
}

/// Real-time voice mixer.
pub struct Mixer {
    sample_rate: u32,
    out_ch: usize,
    voices: Vec<Voice>,
    pub meters: Vec<Meter>,
}

impl Mixer {
    pub fn new(sample_rate: u32, out_channels: usize) -> Self {
        Self {
            sample_rate,
            out_ch: out_channels.max(1),
            voices: Vec::with_capacity(MAX_VOICES),
            meters: vec![Meter::default(); out_channels.max(1)],
        }
    }

    pub fn voice_count(&self) -> usize {
        self.voices.len()
    }

    pub fn is_playing(&self, cue_id: CueId) -> bool {
        self.voices.iter().any(|v| v.cue_id == cue_id && !v.paused)
    }

    /// Starts a voice, replacing any voice already playing for the same cue.
    /// `patch_routing[i]` is the physical output channel for logical channel `i`.
    /// Returns `false` if the pool is full.
    pub fn start(
        &mut self,
        cue_id: CueId,
        pcm: Pcm,
        levels: &AudioLevels,
        patch_routing: &[u16],
        looping: bool,
        start_frame: usize,
    ) -> bool {
        self.stop(cue_id);
        if self.voices.len() >= MAX_VOICES {
            return false;
        }
        let in_ch = pcm.channels;
        let mut matrix = vec![0.0; in_ch * self.out_ch];
        for ic in 0..in_ch {
            for (logical, &phys) in patch_routing.iter().enumerate() {
                let phys = phys as usize;
                if phys >= self.out_ch {
                    continue;
                }
                let db = levels
                    .matrix
                    .get(ic)
                    .and_then(|r| r.get(logical))
                    .copied()
                    .unwrap_or(SILENCE_DB);
                matrix[ic * self.out_ch + phys] += db_to_gain(db);
            }
        }
        self.voices.push(Voice {
            cue_id,
            pcm,
            pos: start_frame,
            looping,
            paused: false,
            gain: db_to_gain(levels.master_db),
            ramp: None,
            matrix,
            out_ch: self.out_ch,
        });
        true
    }

    pub fn stop(&mut self, cue_id: CueId) {
        self.voices.retain(|v| v.cue_id != cue_id);
    }

    pub fn set_paused(&mut self, cue_id: CueId, paused: bool) {
        for v in self.voices.iter_mut().filter(|v| v.cue_id == cue_id) {
            v.paused = paused;
        }
    }

    pub fn stop_all(&mut self) {
        self.voices.clear();
    }

    pub fn fade(
        &mut self,
        cue_id: CueId,
        target_db: f32,
        duration_secs: f64,
        curve: FadeCurve,
        stop_on_complete: bool,
    ) {
        let total = (duration_secs.max(0.0) * self.sample_rate as f64) as u64;
        for v in self.voices.iter_mut().filter(|v| v.cue_id == cue_id) {
            v.ramp = Some(Ramp {
                start: v.gain,
                end: db_to_gain(target_db),
                total,
                pos: 0,
                curve,
                stop_on_complete,
            });
        }
    }

    pub fn panic_fade(&mut self, duration_secs: f64) {
        let total = (duration_secs.max(0.0) * self.sample_rate as f64) as u64;
        for v in &mut self.voices {
            v.ramp = Some(Ramp {
                start: v.gain,
                end: 0.0,
                total,
                pos: 0,
                curve: FadeCurve::EqualPower,
                stop_on_complete: true,
            });
        }
    }

    /// Renders one interleaved block (`out.len()` must be a multiple of the channel count).
    pub fn render(&mut self, out: &mut [f32]) {
        out.fill(0.0);
        self.voices.retain_mut(|v| v.render(out));
        let frames = (out.len() / self.out_ch).max(1);
        for (c, m) in self.meters.iter_mut().enumerate() {
            let (mut peak, mut sum) = (0.0f32, 0.0f32);
            for f in 0..out.len() / self.out_ch {
                let s = out[f * self.out_ch + c];
                peak = peak.max(s.abs());
                sum += s * s;
            }
            m.peak = peak;
            m.rms = (sum / frames as f32).sqrt();
        }
    }
}

/// Minimal WAV decoder (PCM 8/16/24/32-bit and IEEE float32) into interleaved f32.
pub fn decode_wav(bytes: &[u8]) -> Result<Pcm, String> {
    if bytes.len() < 12 || &bytes[0..4] != b"RIFF" || &bytes[8..12] != b"WAVE" {
        return Err("not a RIFF/WAVE file".into());
    }
    let (mut fmt, mut data): (Option<(u16, usize, u32, u16)>, Option<&[u8]>) = (None, None);
    let mut i = 12;
    while i + 8 <= bytes.len() {
        let id = &bytes[i..i + 4];
        let size = u32::from_le_bytes(bytes[i + 4..i + 8].try_into().unwrap()) as usize;
        let body = &bytes[i + 8..(i + 8 + size).min(bytes.len())];
        match id {
            b"fmt " if body.len() >= 16 => {
                let tag = u16::from_le_bytes([body[0], body[1]]);
                let ch = u16::from_le_bytes([body[2], body[3]]) as usize;
                let rate = u32::from_le_bytes(body[4..8].try_into().unwrap());
                let bits = u16::from_le_bytes([body[14], body[15]]);
                fmt = Some((tag, ch, rate, bits));
            }
            b"data" => data = Some(body),
            _ => {}
        }
        i += 8 + size + (size & 1);
    }
    let ((tag, ch, rate, bits), data) = fmt.zip(data).ok_or("missing fmt or data chunk")?;
    if ch == 0 {
        return Err("zero channels".into());
    }
    let samples: Vec<f32> = match (tag, bits) {
        (1, 8) => data.iter().map(|&b| (b as f32 - 128.0) / 128.0).collect(),
        (1, 16) => data
            .chunks_exact(2)
            .map(|b| i16::from_le_bytes([b[0], b[1]]) as f32 / 32768.0)
            .collect(),
        (1, 24) => data
            .chunks_exact(3)
            .map(|b| (i32::from_le_bytes([0, b[0], b[1], b[2]]) >> 8) as f32 / 8_388_608.0)
            .collect(),
        (1, 32) => data
            .chunks_exact(4)
            .map(|b| i32::from_le_bytes(b.try_into().unwrap()) as f32 / 2_147_483_648.0)
            .collect(),
        (3, 32) => data
            .chunks_exact(4)
            .map(|b| f32::from_le_bytes(b.try_into().unwrap()))
            .collect(),
        _ => return Err(format!("unsupported WAV format tag {tag} / {bits} bit")),
    };
    Ok(Pcm { samples: Arc::new(samples), channels: ch, sample_rate: rate })
}

#[cfg(test)]
mod tests {
    use super::*;

    fn mono_const(frames: usize, v: f32) -> Pcm {
        Pcm { samples: Arc::new(vec![v; frames]), channels: 1, sample_rate: 48_000 }
    }

    fn levels_mono_to_stereo(left_db: f32, right_db: f32) -> AudioLevels {
        AudioLevels { master_db: 0.0, matrix: vec![vec![left_db, right_db]] }
    }

    #[test]
    fn matrix_routes_to_selected_outputs() {
        let mut m = Mixer::new(48_000, 2);
        let id = CueId::new();
        m.start(id, mono_const(64, 0.5), &levels_mono_to_stereo(0.0, -96.0), &[0, 1], false, 0);
        let mut out = vec![0.0; 32];
        m.render(&mut out);
        assert!((out[0] - 0.5).abs() < 1e-6 && out[1] == 0.0);
    }

    #[test]
    fn patch_routing_remaps_physical_channels() {
        let mut m = Mixer::new(48_000, 4);
        let id = CueId::new();
        m.start(id, mono_const(16, 1.0), &levels_mono_to_stereo(0.0, -96.0), &[2, 3], false, 0);
        let mut out = vec![0.0; 8];
        m.render(&mut out);
        assert_eq!(&out[0..4], &[0.0, 0.0, 1.0, 0.0]);
    }

    #[test]
    fn voice_ends_without_loop_and_wraps_with_loop() {
        let mut m = Mixer::new(48_000, 2);
        let (a, b) = (CueId::new(), CueId::new());
        let lv = levels_mono_to_stereo(0.0, 0.0);
        m.start(a, mono_const(4, 1.0), &lv, &[0, 1], false, 0);
        m.start(b, mono_const(4, 1.0), &lv, &[0, 1], true, 0);
        let mut out = vec![0.0; 2 * 16];
        m.render(&mut out);
        assert_eq!(m.voice_count(), 1);
        assert!(m.is_playing(b));
        assert!(out[2 * 15] > 0.0, "looping voice still sounding at end of block");
    }

    #[test]
    fn fade_reaches_target_and_stops() {
        let mut m = Mixer::new(1000, 2);
        let id = CueId::new();
        m.start(id, mono_const(5000, 1.0), &levels_mono_to_stereo(0.0, 0.0), &[0, 1], false, 0);
        m.fade(id, -60.0, 1.0, FadeCurve::Linear, true);
        let mut out = vec![0.0; 2 * 1000];
        m.render(&mut out);
        let mid = out[2 * 500];
        assert!((mid - 0.5).abs() < 0.01, "half-way linear fade, got {mid}");
        m.render(&mut out);
        assert_eq!(m.voice_count(), 0);
    }

    #[test]
    fn panic_fade_silences_everything() {
        let mut m = Mixer::new(1000, 2);
        for _ in 0..3 {
            m.start(CueId::new(), mono_const(10_000, 1.0), &levels_mono_to_stereo(0.0, 0.0), &[0, 1], true, 0);
        }
        m.panic_fade(0.1);
        let mut out = vec![0.0; 2 * 200];
        m.render(&mut out);
        assert_eq!(m.voice_count(), 0);
    }

    #[test]
    fn meters_report_peak() {
        let mut m = Mixer::new(48_000, 2);
        m.start(CueId::new(), mono_const(8, 0.25), &levels_mono_to_stereo(0.0, 0.0), &[0, 1], false, 0);
        let mut out = vec![0.0; 16];
        m.render(&mut out);
        assert!((m.meters[0].peak - 0.25).abs() < 1e-6);
    }

    #[test]
    fn wav_decode_16bit_stereo() {
        let mut w = Vec::new();
        let data: Vec<u8> = [16384i16, -16384, 0, 32767].iter().flat_map(|s| s.to_le_bytes()).collect();
        w.extend(b"RIFF");
        w.extend((36 + data.len() as u32).to_le_bytes());
        w.extend(b"WAVEfmt ");
        w.extend(16u32.to_le_bytes());
        w.extend(1u16.to_le_bytes());
        w.extend(2u16.to_le_bytes());
        w.extend(44100u32.to_le_bytes());
        w.extend((44100u32 * 4).to_le_bytes());
        w.extend(4u16.to_le_bytes());
        w.extend(16u16.to_le_bytes());
        w.extend(b"data");
        w.extend((data.len() as u32).to_le_bytes());
        w.extend(&data);
        let pcm = decode_wav(&w).unwrap();
        assert_eq!((pcm.channels, pcm.sample_rate, pcm.frames()), (2, 44100, 2));
        assert!((pcm.samples[0] - 0.5).abs() < 1e-4);
    }
}
