//! Minimal, safe, zero-dependency ZIP reader supporting Stored (0) and Deflate (8).

use crate::error::ModelError;
use std::collections::HashMap;
use std::fs::File;
use std::io::{self, Read, Seek, SeekFrom, Write};
use std::path::Path;

const EOCD_SIG: u32 = 0x0605_4b50;
const CD_SIG: u32 = 0x0201_4b50;
const LFH_SIG: u32 = 0x0403_4b50;
const MAX_COMMENT_LEN: usize = 65_535;
const MAX_ENTRIES: usize = 10_000;
const MAX_NAME_LEN: usize = 1_024;
const WINDOW_SIZE: usize = 32_768;

/// Metadata for a single file entry from the ZIP central directory.
#[derive(Debug, Clone)]
pub struct ZipEntry {
    pub name: String,
    pub method: u16,
    pub crc32: u32,
    pub compressed_size: u64,
    pub uncompressed_size: u64,
    local_header_offset: u64,
}

/// Read-only handle over a `.musicue` ZIP archive.
pub struct ZipArchive<R: Read + Seek> {
    reader: R,
    entries: HashMap<String, ZipEntry>,
}

impl ZipArchive<File> {
    pub fn open(path: &Path) -> Result<Self, ModelError> {
        let file = File::open(path).map_err(|source| ModelError::Io {
            path: path.to_path_buf(),
            source,
        })?;
        Self::new(file)
    }
}

impl<R: Read + Seek> ZipArchive<R> {
    pub fn new(mut reader: R) -> Result<Self, ModelError> {
        let file_len = reader
            .seek(SeekFrom::End(0))
            .map_err(|e| ModelError::Musicue(format!("Could not read archive size: {e}")))?;
        if file_len < 22 {
            return Err(ModelError::Musicue(
                "Not a valid MusiCue workspace (file is too small to be a ZIP archive).".into(),
            ));
        }

        let search_len = file_len.min((MAX_COMMENT_LEN + 22) as u64) as usize;
        let search_start = file_len - search_len as u64;
        reader
            .seek(SeekFrom::Start(search_start))
            .map_err(|e| ModelError::Musicue(format!("Could not seek in archive: {e}")))?;
        let mut tail = vec![0u8; search_len];
        reader
            .read_exact(&mut tail)
            .map_err(|e| ModelError::Musicue(format!("Could not read archive footer: {e}")))?;

        let eocd_pos = find_eocd(&tail).ok_or_else(|| {
            ModelError::Musicue(
                "Not a valid MusiCue workspace (missing ZIP directory record).".into(),
            )
        })?;
        let eocd = &tail[eocd_pos..];
        let total_entries = read_u16(eocd, 10) as usize;
        let cd_size = read_u32(eocd, 12) as u64;
        let cd_offset = read_u32(eocd, 16) as u64;

        if total_entries == 0xFFFF || cd_size == 0xFFFF_FFFF || cd_offset == 0xFFFF_FFFF {
            return Err(ModelError::Musicue(
                "ZIP64 archives are not supported for MusiCue workspaces.".into(),
            ));
        }
        if total_entries > MAX_ENTRIES {
            return Err(ModelError::Musicue(format!(
                "Archive contains too many entries ({total_entries})."
            )));
        }
        if cd_offset.saturating_add(cd_size) > file_len {
            return Err(ModelError::Musicue(
                "Archive central directory extends past the end of the file.".into(),
            ));
        }

        reader
            .seek(SeekFrom::Start(cd_offset))
            .map_err(|e| ModelError::Musicue(format!("Could not seek to archive directory: {e}")))?;
        let mut cd_buf = vec![0u8; cd_size as usize];
        reader
            .read_exact(&mut cd_buf)
            .map_err(|e| ModelError::Musicue(format!("Could not read archive directory: {e}")))?;

        let mut entries = HashMap::with_capacity(total_entries);
        let mut pos = 0usize;
        for _ in 0..total_entries {
            if pos + 46 > cd_buf.len() {
                return Err(ModelError::Musicue(
                    "Truncated ZIP central directory entry.".into(),
                ));
            }
            if read_u32(&cd_buf, pos) != CD_SIG {
                return Err(ModelError::Musicue(
                    "Invalid ZIP central directory signature.".into(),
                ));
            }
            let flags = read_u16(&cd_buf, pos + 8);
            let method = read_u16(&cd_buf, pos + 10);
            let crc32 = read_u32(&cd_buf, pos + 16);
            let compressed_size = read_u32(&cd_buf, pos + 20) as u64;
            let uncompressed_size = read_u32(&cd_buf, pos + 24) as u64;
            let name_len = read_u16(&cd_buf, pos + 28) as usize;
            let extra_len = read_u16(&cd_buf, pos + 30) as usize;
            let comment_len = read_u16(&cd_buf, pos + 32) as usize;
            let local_header_offset = read_u32(&cd_buf, pos + 42) as u64;

            let header_end = pos + 46 + name_len + extra_len + comment_len;
            if header_end > cd_buf.len() {
                return Err(ModelError::Musicue(
                    "Truncated ZIP central directory metadata.".into(),
                ));
            }
            if flags & 0x0001 != 0 {
                return Err(ModelError::Musicue(
                    "Encrypted MusiCue archives are not supported.".into(),
                ));
            }
            if name_len > MAX_NAME_LEN {
                return Err(ModelError::Musicue(
                    "Archive entry name exceeds maximum allowed length.".into(),
                ));
            }
            let name = String::from_utf8(cd_buf[pos + 46..pos + 46 + name_len].to_vec())
                .map_err(|_| ModelError::Musicue("Archive entry name is not valid UTF-8.".into()))?;
            // Reject duplicate names after normalization to prevent ambiguity.
            let normalized = name.replace('\\', "/");
            if is_safe_entry_name(&normalized) && !normalized.ends_with('/') {
                if entries.contains_key(&normalized) {
                    return Err(ModelError::Musicue(format!(
                        "Archive contains duplicate entry “{normalized}”."
                    )));
                }
                entries.insert(
                    normalized.clone(),
                    ZipEntry {
                        name: normalized,
                        method,
                        crc32,
                        compressed_size,
                        uncompressed_size,
                        local_header_offset,
                    },
                );
            }
            pos = header_end;
        }

        Ok(Self { reader, entries })
    }

    pub fn entry(&self, name: &str) -> Option<&ZipEntry> {
        self.entries.get(name)
    }

    pub fn read_entry_bytes(&mut self, name: &str, max_bytes: u64) -> Result<Vec<u8>, ModelError> {
        let entry = self
            .entries
            .get(name)
            .cloned()
            .ok_or_else(|| ModelError::Musicue(format!("Archive entry not found: {name}")))?;
        if entry.uncompressed_size > max_bytes {
            return Err(ModelError::Musicue(format!(
                "Archive entry “{name}” exceeds the {max_bytes}-byte limit."
            )));
        }
        let mut out = Vec::with_capacity(entry.uncompressed_size.min(1024 * 1024) as usize);
        self.extract_to_writer(&entry, &mut out, max_bytes)?;
        Ok(out)
    }

    pub fn extract_entry_to_writer<W: Write>(
        &mut self,
        name: &str,
        writer: &mut W,
        max_bytes: u64,
    ) -> Result<u64, ModelError> {
        let entry = self
            .entries
            .get(name)
            .cloned()
            .ok_or_else(|| ModelError::Musicue(format!("Archive entry not found: {name}")))?;
        if entry.uncompressed_size > max_bytes {
            return Err(ModelError::Musicue(format!(
                "Archive entry “{name}” exceeds the {max_bytes}-byte limit."
            )));
        }
        self.extract_to_writer(&entry, writer, max_bytes)
    }

    fn extract_to_writer<W: Write>(
        &mut self,
        entry: &ZipEntry,
        writer: &mut W,
        max_bytes: u64,
    ) -> Result<u64, ModelError> {
        self.reader
            .seek(SeekFrom::Start(entry.local_header_offset))
            .map_err(|e| ModelError::Musicue(format!("Could not seek to entry “{}”: {e}", entry.name)))?;
        let mut lfh = [0u8; 30];
        self.reader
            .read_exact(&mut lfh)
            .map_err(|e| ModelError::Musicue(format!("Could not read entry header for “{}”: {e}", entry.name)))?;
        if read_u32(&lfh, 0) != LFH_SIG {
            return Err(ModelError::Musicue(format!(
                "Invalid local file header for “{}”.",
                entry.name
            )));
        }
        let name_len = read_u16(&lfh, 26) as u64;
        let extra_len = read_u16(&lfh, 28) as u64;
        let data_offset = entry
            .local_header_offset
            .saturating_add(30)
            .saturating_add(name_len)
            .saturating_add(extra_len);
        self.reader
            .seek(SeekFrom::Start(data_offset))
            .map_err(|e| ModelError::Musicue(format!("Could not seek to entry data for “{}”: {e}", entry.name)))?;

        let mut limited = (&mut self.reader).take(entry.compressed_size);
        let mut sink = CrcLimitWriter::new(writer, max_bytes);

        match entry.method {
            0 => {
                io::copy(&mut limited, &mut sink)
                    .map_err(|e| ModelError::Musicue(format!("Failed to extract “{}”: {e}", entry.name)))?;
            }
            8 => {
                inflate(&mut limited, &mut sink).map_err(|msg| {
                    ModelError::Musicue(format!("Failed to decompress “{}”: {msg}", entry.name))
                })?;
            }
            other => {
                return Err(ModelError::Musicue(format!(
                    "Unsupported ZIP compression method ({other}) for “{}”.",
                    entry.name
                )));
            }
        }

        sink.flush()
            .map_err(|e| ModelError::Musicue(format!("Failed to flush “{}”: {e}", entry.name)))?;
        let (written, actual_crc) = sink.finish();
        if actual_crc != entry.crc32 {
            return Err(ModelError::Musicue(format!(
                "Checksum mismatch for “{}” (archive may be corrupted).",
                entry.name
            )));
        }
        Ok(written)
    }
}

fn is_safe_entry_name(name: &str) -> bool {
    if name.is_empty() || name.contains('\0') || name.starts_with('/') {
        return false;
    }
    // Reject Windows drive-prefixed paths such as "C:/foo".
    let bytes = name.as_bytes();
    if bytes.len() >= 2 && bytes[1] == b':' {
        return false;
    }
    !name.split('/').any(|part| part == "..")
}

fn find_eocd(tail: &[u8]) -> Option<usize> {
    if tail.len() < 22 {
        return None;
    }
    for i in (0..=tail.len() - 22).rev() {
        if read_u32(tail, i) == EOCD_SIG {
            let comment_len = read_u16(tail, i + 20) as usize;
            if i + 22 + comment_len == tail.len() {
                return Some(i);
            }
        }
    }
    None
}

fn read_u16(buf: &[u8], offset: usize) -> u16 {
    u16::from_le_bytes([buf[offset], buf[offset + 1]])
}

fn read_u32(buf: &[u8], offset: usize) -> u32 {
    u32::from_le_bytes([
        buf[offset],
        buf[offset + 1],
        buf[offset + 2],
        buf[offset + 3],
    ])
}

// ---- CRC-32 (IEEE 802.3 / ZIP) -----------------------------------------------------------

struct CrcLimitWriter<W: Write> {
    inner: W,
    crc: u32,
    written: u64,
    limit: u64,
}

impl<W: Write> CrcLimitWriter<W> {
    fn new(inner: W, limit: u64) -> Self {
        Self {
            inner,
            crc: 0xFFFF_FFFF,
            written: 0,
            limit,
        }
    }

    fn finish(self) -> (u64, u32) {
        (self.written, !self.crc)
    }
}

impl<W: Write> Write for CrcLimitWriter<W> {
    fn write(&mut self, buf: &[u8]) -> io::Result<usize> {
        let next = self
            .written
            .checked_add(buf.len() as u64)
            .ok_or_else(|| io::Error::new(io::ErrorKind::InvalidData, "decompressed size overflow"))?;
        if next > self.limit {
            return Err(io::Error::new(
                io::ErrorKind::InvalidData,
                "decompressed entry exceeds safety limit",
            ));
        }
        self.inner.write_all(buf)?;
        self.crc = update_crc32(self.crc, buf);
        self.written = next;
        Ok(buf.len())
    }

    fn flush(&mut self) -> io::Result<()> {
        self.inner.flush()
    }
}

fn update_crc32(mut crc: u32, bytes: &[u8]) -> u32 {
    for &b in bytes {
        crc ^= b as u32;
        for _ in 0..8 {
            let mask = (crc & 1).wrapping_neg();
            crc = (crc >> 1) ^ (0xEDB8_8320 & mask);
        }
    }
    crc
}

// ---- RFC 1951 DEFLATE decompressor -------------------------------------------------------

const LENGTH_BASE: [u16; 29] = [
    3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115,
    131, 163, 195, 227, 258,
];
const LENGTH_EXTRA: [u8; 29] = [
    0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0,
];
const DIST_BASE: [u16; 30] = [
    1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537,
    2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577,
];
const DIST_EXTRA: [u8; 30] = [
    0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12,
    13, 13,
];
const CODE_LEN_ORDER: [usize; 19] = [
    16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15,
];

struct BitReader<R: Read> {
    inner: R,
    buf: [u8; 16 * 1024],
    pos: usize,
    len: usize,
    bits: u64,
    bit_count: u32,
}

impl<R: Read> BitReader<R> {
    fn new(inner: R) -> Self {
        Self {
            inner,
            buf: [0u8; 16 * 1024],
            pos: 0,
            len: 0,
            bits: 0,
            bit_count: 0,
        }
    }

    fn next_byte(&mut self) -> Result<Option<u8>, String> {
        if self.pos >= self.len {
            self.len = self
                .inner
                .read(&mut self.buf)
                .map_err(|e| format!("read error: {e}"))?;
            self.pos = 0;
            if self.len == 0 {
                return Ok(None);
            }
        }
        let b = self.buf[self.pos];
        self.pos += 1;
        Ok(Some(b))
    }

    fn fill(&mut self, n: u32) -> Result<(), String> {
        while self.bit_count < n {
            match self.next_byte()? {
                Some(b) => {
                    self.bits |= (b as u64) << self.bit_count;
                    self.bit_count += 8;
                }
                None => break,
            }
        }
        Ok(())
    }

    fn read_bits(&mut self, n: u32) -> Result<u32, String> {
        if n == 0 {
            return Ok(0);
        }
        self.fill(n)?;
        if self.bit_count < n {
            return Err("unexpected end of compressed stream".into());
        }
        let mask = (1u64 << n) - 1;
        let val = (self.bits & mask) as u32;
        self.bits >>= n;
        self.bit_count -= n;
        Ok(val)
    }

    fn align_to_byte(&mut self) {
        let drop = self.bit_count % 8;
        self.bits >>= drop;
        self.bit_count -= drop;
    }

    fn read_aligned_bytes(&mut self, out: &mut [u8]) -> Result<(), String> {
        let mut idx = 0;
        while idx < out.len() && self.bit_count >= 8 {
            out[idx] = (self.bits & 0xFF) as u8;
            self.bits >>= 8;
            self.bit_count -= 8;
            idx += 1;
        }
        while idx < out.len() {
            let b = self
                .next_byte()?
                .ok_or_else(|| "unexpected end of stored block".to_owned())?;
            out[idx] = b;
            idx += 1;
        }
        Ok(())
    }
}

/// Canonical Huffman table supporting up to 15-bit codes.
struct Huffman {
    counts: [u16; 16],
    symbols: Vec<u16>,
}

impl Huffman {
    fn from_lengths(lengths: &[u8]) -> Result<Self, String> {
        let mut counts = [0u16; 16];
        for &len in lengths {
            if len as usize >= counts.len() {
                return Err("Huffman code length exceeds 15 bits".into());
            }
            if len > 0 {
                counts[len as usize] += 1;
            }
        }
        let mut offsets = [0usize; 16];
        let mut sum = 0usize;
        for bits in 1..16 {
            offsets[bits] = sum;
            sum += counts[bits] as usize;
        }
        let mut symbols = vec![0u16; sum];
        for (sym, &len) in lengths.iter().enumerate() {
            if len > 0 {
                symbols[offsets[len as usize]] = sym as u16;
                offsets[len as usize] += 1;
            }
        }
        Ok(Self { counts, symbols })
    }

    fn decode<R: Read>(&self, br: &mut BitReader<R>) -> Result<u16, String> {
        let mut code = 0i32;
        let mut first = 0i32;
        let mut index = 0usize;
        for len in 1..=15 {
            code |= br.read_bits(1)? as i32;
            let count = self.counts[len] as i32;
            if code - count < first {
                let pos = index + (code - first) as usize;
                return self
                    .symbols
                    .get(pos)
                    .copied()
                    .ok_or_else(|| "corrupt Huffman symbol index".into());
            }
            index += count as usize;
            first = (first + count) << 1;
            code <<= 1;
        }
        Err("invalid Huffman code".into())
    }
}

struct Window<W: Write> {
    buf: Vec<u8>,
    pos: usize,
    out: W,
}

impl<W: Write> Window<W> {
    fn new(out: W) -> Self {
        Self {
            buf: vec![0u8; WINDOW_SIZE],
            pos: 0,
            out,
        }
    }

    fn flush_window(&mut self) -> Result<(), String> {
        if self.pos > 0 {
            self.out
                .write_all(&self.buf[..self.pos])
                .map_err(|e| format!("write error: {e}"))?;
            self.pos = 0;
        }
        Ok(())
    }

    fn push(&mut self, byte: u8) -> Result<(), String> {
        self.buf[self.pos] = byte;
        self.pos += 1;
        if self.pos == WINDOW_SIZE {
            self.flush_window()?;
        }
        Ok(())
    }

    fn copy_back(&mut self, dist: usize, len: usize) -> Result<(), String> {
        if dist == 0 || dist > WINDOW_SIZE {
            return Err("invalid deflate back-reference distance".into());
        }
        for _ in 0..len {
            let src = (self.pos + WINDOW_SIZE - dist) % WINDOW_SIZE;
            let b = self.buf[src];
            self.push(b)?;
        }
        Ok(())
    }

    fn write_slice(&mut self, bytes: &[u8]) -> Result<(), String> {
        for &b in bytes {
            self.push(b)?;
        }
        Ok(())
    }
}

fn fixed_tables() -> Result<(Huffman, Huffman), String> {
    let mut lit_len = [0u8; 288];
    lit_len[..144].fill(8);
    lit_len[144..256].fill(9);
    lit_len[256..280].fill(7);
    lit_len[280..288].fill(8);
    let dist = [5u8; 32];
    Ok((Huffman::from_lengths(&lit_len)?, Huffman::from_lengths(&dist)?))
}

fn dynamic_tables<R: Read>(br: &mut BitReader<R>) -> Result<(Huffman, Huffman), String> {
    let hlit = br.read_bits(5)? as usize + 257;
    let hdist = br.read_bits(5)? as usize + 1;
    let hclen = br.read_bits(4)? as usize + 4;
    if hlit > 286 || hdist > 30 {
        return Err("invalid dynamic Huffman table dimensions".into());
    }
    let mut cl_lengths = [0u8; 19];
    for &slot in CODE_LEN_ORDER.iter().take(hclen) {
        cl_lengths[slot] = br.read_bits(3)? as u8;
    }
    let cl_table = Huffman::from_lengths(&cl_lengths)?;

    let total = hlit + hdist;
    let mut lengths = Vec::with_capacity(total);
    while lengths.len() < total {
        let sym = cl_table.decode(br)?;
        match sym {
            0..=15 => lengths.push(sym as u8),
            16 => {
                let prev = *lengths
                    .last()
                    .ok_or_else(|| "repeat code with no previous length".to_owned())?;
                let repeat = br.read_bits(2)? as usize + 3;
                if lengths.len() + repeat > total {
                    return Err("code length repeat overflows table".into());
                }
                lengths.resize(lengths.len() + repeat, prev);
            }
            17 => {
                let repeat = br.read_bits(3)? as usize + 3;
                if lengths.len() + repeat > total {
                    return Err("zero-length repeat overflows table".into());
                }
                lengths.resize(lengths.len() + repeat, 0);
            }
            18 => {
                let repeat = br.read_bits(7)? as usize + 11;
                if lengths.len() + repeat > total {
                    return Err("long zero-length repeat overflows table".into());
                }
                lengths.resize(lengths.len() + repeat, 0);
            }
            _ => return Err("invalid code length symbol".into()),
        }
    }
    Ok((
        Huffman::from_lengths(&lengths[..hlit])?,
        Huffman::from_lengths(&lengths[hlit..])?,
    ))
}

fn inflate<R: Read, W: Write>(reader: R, writer: W) -> Result<(), String> {
    let mut br = BitReader::new(reader);
    let mut win = Window::new(writer);
    let mut fixed_cache: Option<(Huffman, Huffman)> = None;

    loop {
        let bfinal = br.read_bits(1)?;
        let btype = br.read_bits(2)?;
        match btype {
            0 => {
                br.align_to_byte();
                let mut hdr = [0u8; 4];
                br.read_aligned_bytes(&mut hdr)?;
                let len = u16::from_le_bytes([hdr[0], hdr[1]]);
                let nlen = u16::from_le_bytes([hdr[2], hdr[3]]);
                if len != !nlen {
                    return Err("stored block length check failed".into());
                }
                let mut raw = vec![0u8; len as usize];
                br.read_aligned_bytes(&mut raw)?;
                win.write_slice(&raw)?;
            }
            1 | 2 => {
                let dynamic;
                let (lit_table, dist_table) = if btype == 1 {
                    if fixed_cache.is_none() {
                        fixed_cache = Some(fixed_tables()?);
                    }
                    let pair = fixed_cache.as_ref().unwrap();
                    (&pair.0, &pair.1)
                } else {
                    dynamic = dynamic_tables(&mut br)?;
                    (&dynamic.0, &dynamic.1)
                };
                loop {
                    let sym = lit_table.decode(&mut br)? as usize;
                    if sym < 256 {
                        win.push(sym as u8)?;
                    } else if sym == 256 {
                        break;
                    } else if sym <= 285 {
                        let len_idx = sym - 257;
                        let length = LENGTH_BASE[len_idx] as usize
                            + br.read_bits(LENGTH_EXTRA[len_idx] as u32)? as usize;
                        let dist_sym = dist_table.decode(&mut br)? as usize;
                        if dist_sym >= DIST_BASE.len() {
                            return Err("invalid distance symbol".into());
                        }
                        let dist = DIST_BASE[dist_sym] as usize
                            + br.read_bits(DIST_EXTRA[dist_sym] as u32)? as usize;
                        win.copy_back(dist, length)?;
                    } else {
                        return Err("invalid literal/length symbol".into());
                    }
                }
            }
            _ => return Err("reserved deflate block type".into()),
        }
        if bfinal != 0 {
            break;
        }
    }

    win.flush_window()
}
