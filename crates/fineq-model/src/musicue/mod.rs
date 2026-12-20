//! Importer and previewer for MusiCue (`.musicue`) workspace archives.
//!
//! A `.musicue` file (github.com/noyukii/musicue, schema v2/v3) is a ZIP archive containing
//! `workspace.xml` and embedded audio entries under `audio/<index>_<filename>`.

mod xml;
mod zip;

use crate::bundle::save_bundle_with_show;
use crate::cue::{
    ContinueMode, ControlAction, Cue, CuePayload, FadeAudioDomain, FadeCurve, FadeCurvePoint,
    FadeCurveShape, GroupMode,
};
use crate::error::ModelError;
use crate::ids::{CueId, PatchId};
use crate::show::Show;
use std::collections::{HashMap, HashSet};
use std::fs::{self, File};
use std::io::BufWriter;
use std::path::{Path, PathBuf};
use xml::{XmlElement, parse_xml};
use zip::ZipArchive;

const WORKSPACE_XML_NAME: &str = "workspace.xml";
const MAX_XML_BYTES: u64 = 32 * 1024 * 1024;
const MAX_AUDIO_ENTRY_BYTES: u64 = 2 * 1024 * 1024 * 1024;
const MIN_SUPPORTED_VERSION: i32 = 2;

/// Cue kind inside a MusiCue workspace.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum MusicueCueKind {
    Audio,
    Group,
    Fade,
}

impl MusicueCueKind {
    pub fn label(self) -> &'static str {
        match self {
            MusicueCueKind::Audio => "Audio",
            MusicueCueKind::Group => "Group",
            MusicueCueKind::Fade => "Fade",
        }
    }
}

/// Flattened cue row returned by [`preview_musicue`].
#[derive(Debug, Clone, PartialEq)]
pub struct MusicuePreviewCue {
    pub id: i32,
    pub depth: usize,
    pub kind: MusicueCueKind,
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

/// Lightweight preview of a `.musicue` workspace, read without extracting audio files.
#[derive(Debug, Clone, PartialEq)]
pub struct MusicuePreview {
    pub title: String,
    pub version: i32,
    pub master_gain: f32,
    pub standby_cue_id: Option<i32>,
    pub notes: String,
    pub total_cues: usize,
    pub audio_cues: usize,
    pub group_cues: usize,
    pub fade_cues: usize,
    pub embedded_audio_count: usize,
    pub missing_audio_count: usize,
    pub total_embedded_bytes: u64,
    pub cues: Vec<MusicuePreviewCue>,
    pub warnings: Vec<String>,
}

/// Result of converting a `.musicue` workspace into a `.fineq` bundle.
#[derive(Debug, Clone)]
pub struct MusicueImportResult {
    pub bundle_dir: PathBuf,
    pub show: Show,
    pub standby_cue_id: Option<CueId>,
    pub warnings: Vec<String>,
    pub extracted_audio_count: usize,
    pub missing_audio_count: usize,
}

#[derive(Debug, Clone)]
struct ParsedWorkspace {
    version: i32,
    master_gain: f32,
    standby_cue_id: i32,
    notes: String,
    cues: Vec<ParsedCue>,
}

#[derive(Debug, Clone)]
struct ParsedFadeAction {
    target_cue_id: i32,
    delay_secs: f64,
    duration_secs: f64,
    fade_gain: bool,
    target_gain_db: f64,
    fade_pan: bool,
    start_if_stopped: bool,
    start_gain_db: f64,
    stop_at_end: bool,
    curve: i32,
}

#[derive(Debug, Clone)]
struct ParsedCue {
    id: i32,
    parent_id: i32,
    kind: MusicueCueKind,
    group_mode: i32,
    number: String,
    name: String,
    duration_secs: f64,
    pre_wait_secs: f64,
    post_wait_secs: f64,
    continue_mode: i32,
    armed: bool,
    flagged: bool,
    auto_load: bool,
    skip_if_disarmed: bool,
    notes: String,
    gain_db: f64,
    pan: f64,
    trim_start: f64,
    trim_end: f64,
    fade_in: f64,
    fade_out: f64,
    loop_enabled: bool,
    hotkey: String,
    target: String,
    fade_stop_policy: i32,
    fade_actions: Vec<ParsedFadeAction>,
    audio_entry: String,
    original_path: String,
}

/// Reads `workspace.xml` and central directory metadata from a `.musicue` file without
/// extracting any embedded audio.
pub fn preview_musicue(path: &Path) -> Result<MusicuePreview, ModelError> {
    let mut archive = ZipArchive::open(path)?;
    let ws = read_workspace(&mut archive)?;
    let title = workspace_title(path);

    let mut warnings = Vec::new();
    if ws.master_gain.is_finite() && (ws.master_gain - 1.0).abs() > 0.005 {
        let pct = (ws.master_gain * 100.0).round();
        let db = if ws.master_gain <= 0.001 {
            "-∞".to_owned()
        } else {
            format!("{:+.1}", 20.0 * ws.master_gain.log10())
        };
        warnings.push(format!(
            "Workspace master gain is {pct:.0}% ({db} dB). fineQ has no show-wide master gain, so this level is not applied automatically."
        ));
    }
    if !ws.notes.trim().is_empty() {
        warnings.push("Workspace-level notes are shown above and are not imported as cues.".into());
    }

    let ordered = build_tree_order(&ws.cues, &mut warnings);
    let cue_names: HashMap<i32, &str> = ws.cues.iter().map(|c| (c.id, c.name.as_str())).collect();

    let mut audio_cues = 0usize;
    let mut group_cues = 0usize;
    let mut fade_cues = 0usize;
    let mut seen_entries = HashSet::new();
    let mut total_embedded_bytes = 0u64;
    let mut missing_audio_count = 0usize;
    let mut preview_cues = Vec::with_capacity(ordered.len());

    for (cue, depth) in ordered {
        let mut cue_warnings = Vec::new();
        let mut has_embedded_audio = false;
        let mut audio_missing = false;

        match cue.kind {
            MusicueCueKind::Audio => {
                audio_cues += 1;
                let entry_key = normalize_entry_key(&cue.audio_entry);
                if !entry_key.is_empty() {
                    if let Some(entry) = archive.entry(&entry_key) {
                        has_embedded_audio = true;
                        if seen_entries.insert(entry_key) {
                            total_embedded_bytes =
                                total_embedded_bytes.saturating_add(entry.uncompressed_size);
                        }
                    }
                }
                if !has_embedded_audio {
                    let fallback_ok = !cue.original_path.is_empty()
                        && Path::new(&cue.original_path).is_file();
                    if !fallback_ok {
                        audio_missing = true;
                        missing_audio_count += 1;
                        cue_warnings.push("Audio file is missing from the archive and original path.".into());
                    } else {
                        cue_warnings.push("Audio will be imported from its original path on disk.".into());
                    }
                }
                if !cue.target.is_empty() && cue.target != "Main Output" {
                    cue_warnings.push(format!(
                        "Output target “{}” maps to fineQ's default audio patch.",
                        cue.target
                    ));
                }
                if cue.fade_in > 0.0 || cue.fade_out > 0.0 {
                    if effective_audio_duration(cue) <= 0.0 {
                        cue_warnings.push(
                            "Fade-in/fade-out cannot be mapped without a known cue duration.".into(),
                        );
                    }
                }
            }
            MusicueCueKind::Group => {
                group_cues += 1;
            }
            MusicueCueKind::Fade => {
                fade_cues += 1;
                collect_fade_warnings(cue, &mut cue_warnings);
            }
        }

        preview_cues.push(MusicuePreviewCue {
            id: cue.id,
            depth,
            kind: cue.kind,
            number: cue.number.clone(),
            name: cue.name.clone(),
            summary: summarize_cue(cue, &cue_names),
            duration_secs: effective_duration(cue),
            pre_wait_secs: cue.pre_wait_secs.max(0.0),
            post_wait_secs: cue.post_wait_secs.max(0.0),
            armed: cue.armed,
            flagged: cue.flagged,
            loop_enabled: cue.loop_enabled,
            has_embedded_audio,
            audio_missing,
            warnings: cue_warnings,
        });
    }

    let standby = (ws.standby_cue_id > 0 && ws.cues.iter().any(|c| c.id == ws.standby_cue_id))
        .then_some(ws.standby_cue_id);

    Ok(MusicuePreview {
        title,
        version: ws.version,
        master_gain: ws.master_gain,
        standby_cue_id: standby,
        notes: ws.notes,
        total_cues: ws.cues.len(),
        audio_cues,
        group_cues,
        fade_cues,
        embedded_audio_count: seen_entries.len(),
        missing_audio_count,
        total_embedded_bytes,
        cues: preview_cues,
        warnings,
    })
}

/// Converts a `.musicue` workspace archive into a portable `.fineq` bundle at
/// `destination_bundle`.
pub fn convert_musicue(
    source_path: &Path,
    destination_bundle: &Path,
) -> Result<MusicueImportResult, ModelError> {
    if destination_bundle.as_os_str().is_empty() {
        return Err(ModelError::InvalidPath(destination_bundle.to_path_buf()));
    }

    let mut archive = ZipArchive::open(source_path)?;
    let ws = read_workspace(&mut archive)?;
    let title = workspace_title(source_path);

    let staging_dir = std::env::temp_dir().join(format!("fineq_musicue_{}", uuid::Uuid::new_v4()));
    fs::create_dir_all(&staging_dir).map_err(|source| ModelError::Io {
        path: staging_dir.clone(),
        source,
    })?;

    let result = convert_inner(
        &mut archive,
        &ws,
        &title,
        destination_bundle,
        &staging_dir,
    );
    let _ = fs::remove_dir_all(&staging_dir);
    result
}

fn convert_inner<R: std::io::Read + std::io::Seek>(
    archive: &mut ZipArchive<R>,
    ws: &ParsedWorkspace,
    title: &str,
    destination_bundle: &Path,
    staging_dir: &Path,
) -> Result<MusicueImportResult, ModelError> {
    let mut warnings = Vec::new();
    if ws.master_gain.is_finite() && (ws.master_gain - 1.0).abs() > 0.005 {
        let pct = (ws.master_gain * 100.0).round();
        let db = if ws.master_gain <= 0.001 {
            "-∞".to_owned()
        } else {
            format!("{:+.1}", 20.0 * ws.master_gain.log10())
        };
        warnings.push(format!(
            "Workspace master gain ({pct:.0}% / {db} dB) was not applied because fineQ has no show-wide master gain."
        ));
    }

    let mut extracted_entries: HashMap<String, PathBuf> = HashMap::new();
    let mut extract_index = 0usize;
    let mut missing_audio_count = 0usize;

    // Extract embedded audio once per distinct archive entry into a collision-free temp subfolder.
    let mut resolved_audio: HashMap<i32, Option<PathBuf>> = HashMap::new();
    for cue in &ws.cues {
        if cue.kind != MusicueCueKind::Audio {
            continue;
        }
        let entry_key = normalize_entry_key(&cue.audio_entry);
        let path = if !entry_key.is_empty() && archive.entry(&entry_key).is_some() {
            if let Some(cached) = extracted_entries.get(&entry_key) {
                Some(cached.clone())
            } else {
                let clean_name = strip_musicue_prefix(&entry_key);
                let sub = staging_dir.join(format!("e{extract_index}"));
                extract_index += 1;
                fs::create_dir_all(&sub).map_err(|source| ModelError::Io {
                    path: sub.clone(),
                    source,
                })?;
                let dest_file = sub.join(&clean_name);
                let file = File::create(&dest_file).map_err(|source| ModelError::Io {
                    path: dest_file.clone(),
                    source,
                })?;
                let mut writer = BufWriter::new(file);
                archive.extract_entry_to_writer(&entry_key, &mut writer, MAX_AUDIO_ENTRY_BYTES)?;
                extracted_entries.insert(entry_key, dest_file.clone());
                Some(dest_file)
            }
        } else if !cue.original_path.is_empty() && Path::new(&cue.original_path).is_file() {
            warnings.push(format!(
                "“{}”: embedded audio was missing; imported from original path.",
                cue_display_name(cue)
            ));
            Some(PathBuf::from(&cue.original_path))
        } else {
            missing_audio_count += 1;
            warnings.push(format!(
                "“{}”: audio file is missing from the archive and original path.",
                cue_display_name(cue)
            ));
            if !cue.original_path.is_empty() {
                Some(PathBuf::from(&cue.original_path))
            } else {
                None
            }
        };
        resolved_audio.insert(cue.id, path);
    }

    let mut show = Show::new(title);
    let default_audio_patch = show.patches.default_audio_patch_id();

    // Pre-assign a fineQ CueId for every MusiCue cue so forward/backward fade targets resolve.
    let mut id_map: HashMap<i32, CueId> = HashMap::with_capacity(ws.cues.len());
    for cue in &ws.cues {
        id_map.insert(cue.id, CueId::new());
    }

    let children_by_parent = group_children(&ws.cues, &mut warnings);
    let mut visited = HashSet::new();
    let mut root_cues = Vec::new();
    if let Some(roots) = children_by_parent.get(&0) {
        for &idx in roots {
            convert_cue_tree(
                idx,
                &ws.cues,
                &children_by_parent,
                &id_map,
                &resolved_audio,
                default_audio_patch,
                &mut visited,
                &mut warnings,
                &mut root_cues,
            );
        }
    }
    // Recover any cues orphaned in a detached parent cycle.
    for idx in 0..ws.cues.len() {
        if !visited.contains(&idx) {
            warnings.push(format!(
                "“{}”: detached group cycle was flattened to the root cue list.",
                cue_display_name(&ws.cues[idx])
            ));
            convert_cue_tree(
                idx,
                &ws.cues,
                &children_by_parent,
                &id_map,
                &resolved_audio,
                default_audio_patch,
                &mut visited,
                &mut warnings,
                &mut root_cues,
            );
        }
    }

    show.cue_lists[0].cues = root_cues;
    let standby_cue_id = (ws.standby_cue_id > 0)
        .then(|| id_map.get(&ws.standby_cue_id).copied())
        .flatten();

    let (bundle_dir, saved_show) = save_bundle_with_show(destination_bundle, &show)?;
    Ok(MusicueImportResult {
        bundle_dir,
        show: saved_show,
        standby_cue_id,
        warnings,
        extracted_audio_count: extracted_entries.len(),
        missing_audio_count,
    })
}

fn read_workspace<R: std::io::Read + std::io::Seek>(
    archive: &mut ZipArchive<R>,
) -> Result<ParsedWorkspace, ModelError> {
    if archive.entry(WORKSPACE_XML_NAME).is_none() {
        return Err(ModelError::Musicue(
            "Not a valid MusiCue workspace (missing workspace.xml inside the archive).".into(),
        ));
    }
    let bytes = archive.read_entry_bytes(WORKSPACE_XML_NAME, MAX_XML_BYTES)?;
    let text = String::from_utf8(bytes)
        .map_err(|_| ModelError::Musicue("workspace.xml is not valid UTF-8.".into()))?;
    let root = parse_xml(&text)?;
    if root.name != "musicue-workspace" {
        return Err(ModelError::Musicue(format!(
            "Unexpected root element <{}> (expected <musicue-workspace>).",
            root.name
        )));
    }

    let version = parse_i32(&root, "version", 0);
    if version < MIN_SUPPORTED_VERSION {
        return Err(ModelError::Musicue(format!(
            "Unsupported MusiCue workspace version {version} (minimum supported version is {MIN_SUPPORTED_VERSION})."
        )));
    }

    let master_gain = parse_f64(&root, "masterGain", 0.8) as f32;
    let standby_cue_id = parse_i32(&root, "standbyCueId", 0);
    let notes = root.attr("notes").unwrap_or_default().to_owned();

    let mut cues = Vec::new();
    if let Some(cues_el) = root.child("cues") {
        for cue_el in &cues_el.children {
            if cue_el.name != "cue" {
                continue;
            }
            let kind = match cue_el.attr("kind").unwrap_or("audio") {
                "group" => MusicueCueKind::Group,
                "fade" => MusicueCueKind::Fade,
                _ => MusicueCueKind::Audio,
            };
            let mut fade_actions = Vec::new();
            if kind == MusicueCueKind::Fade
                && let Some(actions_el) = cue_el.child("fadeActions")
            {
                for action_el in &actions_el.children {
                    if action_el.name != "action" {
                        continue;
                    }
                    let target_cue_id = parse_i32(action_el, "targetCueId", 0);
                    let fade_gain = parse_bool(action_el, "fadeGain", true);
                    let fade_pan = parse_bool(action_el, "fadePan", false);
                    if target_cue_id <= 0 || (!fade_gain && !fade_pan) {
                        continue;
                    }
                    fade_actions.push(ParsedFadeAction {
                        target_cue_id,
                        delay_secs: parse_f64(action_el, "delay", 0.0).max(0.0),
                        duration_secs: parse_f64(action_el, "duration", 1.0).max(0.0),
                        fade_gain,
                        target_gain_db: parse_f64(action_el, "targetGainDb", -60.0)
                            .clamp(-60.0, 6.0),
                        fade_pan,
                        start_if_stopped: parse_bool(action_el, "startIfStopped", false),
                        start_gain_db: parse_f64(action_el, "startGainDb", -60.0)
                            .clamp(-60.0, 6.0),
                        stop_at_end: parse_bool(action_el, "stopAtEnd", false),
                        curve: parse_i32(action_el, "curve", 0).clamp(0, 7),
                    });
                }
            }

            cues.push(ParsedCue {
                id: parse_i32(cue_el, "id", 0),
                parent_id: parse_i32(cue_el, "parentId", 0),
                kind,
                group_mode: parse_i32(cue_el, "groupMode", 0).clamp(0, 4),
                number: cue_el.attr("number").unwrap_or_default().to_owned(),
                name: cue_el.attr("name").unwrap_or_default().to_owned(),
                duration_secs: parse_f64(cue_el, "duration", 0.0).max(0.0),
                pre_wait_secs: parse_f64(cue_el, "preWait", 0.0).max(0.0),
                post_wait_secs: parse_f64(cue_el, "postWait", 0.0).max(0.0),
                continue_mode: parse_i32(cue_el, "continueMode", 0).clamp(0, 2),
                armed: parse_bool(cue_el, "armed", true),
                flagged: parse_bool(cue_el, "flagged", false),
                auto_load: parse_bool(cue_el, "autoLoad", false),
                skip_if_disarmed: parse_bool(cue_el, "skipIfDisarmed", false),
                notes: cue_el.attr("notes").unwrap_or_default().to_owned(),
                gain_db: parse_f64(cue_el, "gainDb", 0.0).clamp(-96.0, 12.0),
                pan: parse_f64(cue_el, "pan", 0.0).clamp(-1.0, 1.0),
                trim_start: parse_f64(cue_el, "trimStart", 0.0).max(0.0),
                trim_end: parse_f64(cue_el, "trimEnd", 0.0).max(0.0),
                fade_in: parse_f64(cue_el, "fadeIn", 0.0).max(0.0),
                fade_out: parse_f64(cue_el, "fadeOut", 0.0).max(0.0),
                loop_enabled: parse_bool(cue_el, "loop", false),
                hotkey: cue_el.attr("hotkey").unwrap_or_default().to_owned(),
                target: cue_el.attr("target").unwrap_or("Main Output").to_owned(),
                fade_stop_policy: parse_i32(cue_el, "fadeStopPolicy", 0).clamp(0, 1),
                fade_actions,
                audio_entry: cue_el.attr("audioEntry").unwrap_or_default().to_owned(),
                original_path: cue_el.attr("originalPath").unwrap_or_default().to_owned(),
            });
        }
    }

    Ok(ParsedWorkspace {
        version,
        master_gain,
        standby_cue_id,
        notes,
        cues,
    })
}

fn group_children(cues: &[ParsedCue], warnings: &mut Vec<String>) -> HashMap<i32, Vec<usize>> {
    let group_ids: HashSet<i32> = cues
        .iter()
        .filter(|c| c.kind == MusicueCueKind::Group && c.id > 0)
        .map(|c| c.id)
        .collect();

    let mut children: HashMap<i32, Vec<usize>> = HashMap::new();
    for (idx, cue) in cues.iter().enumerate() {
        let parent = if cue.parent_id == 0 || group_ids.contains(&cue.parent_id) {
            cue.parent_id
        } else {
            warnings.push(format!(
                "“{}”: parent group #{} was missing; placed at the root level.",
                cue_display_name(cue),
                cue.parent_id
            ));
            0
        };
        children.entry(parent).or_default().push(idx);
    }
    children
}

fn build_tree_order<'a>(
    cues: &'a [ParsedCue],
    warnings: &mut Vec<String>,
) -> Vec<(&'a ParsedCue, usize)> {
    let children = group_children(cues, warnings);
    let mut out = Vec::with_capacity(cues.len());
    let mut visited = HashSet::new();
    if let Some(roots) = children.get(&0) {
        for &idx in roots {
            visit_preview(idx, 0, cues, &children, &mut visited, &mut out);
        }
    }
    for idx in 0..cues.len() {
        if !visited.contains(&idx) {
            visit_preview(idx, 0, cues, &children, &mut visited, &mut out);
        }
    }
    out
}

fn visit_preview<'a>(
    idx: usize,
    depth: usize,
    cues: &'a [ParsedCue],
    children: &HashMap<i32, Vec<usize>>,
    visited: &mut HashSet<usize>,
    out: &mut Vec<(&'a ParsedCue, usize)>,
) {
    if !visited.insert(idx) {
        return;
    }
    let cue = &cues[idx];
    out.push((cue, depth));
    if cue.kind == MusicueCueKind::Group
        && let Some(kids) = children.get(&cue.id)
    {
        for &kid in kids {
            visit_preview(kid, depth + 1, cues, children, visited, out);
        }
    }
}

#[allow(clippy::too_many_arguments)]
fn convert_cue_tree(
    idx: usize,
    cues: &[ParsedCue],
    children_by_parent: &HashMap<i32, Vec<usize>>,
    id_map: &HashMap<i32, CueId>,
    resolved_audio: &HashMap<i32, Option<PathBuf>>,
    default_audio_patch: Option<PatchId>,
    visited: &mut HashSet<usize>,
    warnings: &mut Vec<String>,
    out: &mut Vec<Cue>,
) {
    if !visited.insert(idx) {
        return;
    }
    let src = &cues[idx];
    let cue_id = id_map.get(&src.id).copied().unwrap_or_else(CueId::new);

    let mut converted = match src.kind {
        MusicueCueKind::Audio => {
            let path = resolved_audio.get(&src.id).cloned().flatten();
            let mut cue = Cue::audio(&src.number, &src.name, path, default_audio_patch);
            cue.id = cue_id;
            apply_common_fields(&mut cue, src);
            if let CuePayload::Audio(ref mut a) = cue.payload {
                a.levels.master_db = src.gain_db as f32;
                a.pan = src.pan as f32;
                a.start_time_secs = src.trim_start;
                a.end_time_secs = (src.trim_end > src.trim_start).then_some(src.trim_end);
                a.infinite_loop = src.loop_enabled;
                if !src.target.is_empty() && src.target != "Main Output" {
                    warnings.push(format!(
                        "“{}”: output target “{}” mapped to fineQ's default audio patch.",
                        cue_display_name(src),
                        src.target
                    ));
                }
                if src.fade_in > 0.0 || src.fade_out > 0.0 {
                    let eff = effective_audio_duration(src);
                    if eff > 0.0 {
                        a.integrated_fade = true;
                        a.integrated_fade_curve = FadeCurve::Linear;
                        a.integrated_fade_locked = true;
                        a.integrated_fade_points = build_integrated_fade_points(
                            src.fade_in,
                            src.fade_out,
                            eff,
                        );
                    } else {
                        warnings.push(format!(
                            "“{}”: fade-in/fade-out skipped because cue duration is unknown.",
                            cue_display_name(src)
                        ));
                    }
                }
            }
            cue
        }
        MusicueCueKind::Group => {
            let mode = map_group_mode(src.group_mode);
            let mut cue = Cue::group(&src.number, &src.name, mode);
            cue.id = cue_id;
            apply_common_fields(&mut cue, src);
            let mut child_cues = Vec::new();
            if let Some(kids) = children_by_parent.get(&src.id) {
                for &kid in kids {
                    convert_cue_tree(
                        kid,
                        cues,
                        children_by_parent,
                        id_map,
                        resolved_audio,
                        default_audio_patch,
                        visited,
                        warnings,
                        &mut child_cues,
                    );
                }
            }
            if let CuePayload::Group(ref mut g) = cue.payload {
                g.children = child_cues;
            }
            cue
        }
        MusicueCueKind::Fade => convert_fade_cue(src, cue_id, id_map, warnings),
    };

    if converted.id != cue_id {
        converted.id = cue_id;
    }
    out.push(converted);
}

fn convert_fade_cue(
    src: &ParsedCue,
    cue_id: CueId,
    id_map: &HashMap<i32, CueId>,
    warnings: &mut Vec<String>,
) -> Cue {
    collect_fade_warnings(src, warnings);
    let stop_all = src.fade_stop_policy == 1;

    // A single non-starting action maps directly to one fineQ Fade cue.
    if src.fade_actions.len() == 1 && !src.fade_actions[0].start_if_stopped {
        let action = &src.fade_actions[0];
        let target = id_map.get(&action.target_cue_id).copied();
        let mut cue = Cue::fade(&src.number, &src.name, target);
        cue.id = cue_id;
        apply_common_fields(&mut cue, src);
        cue.pre_wait_secs += action.delay_secs;
        apply_fade_action(&mut cue, action, stop_all);
        return cue;
    }

    // Empty fade cue keeps an unlinked Fade placeholder so structure is preserved.
    if src.fade_actions.is_empty() {
        let mut cue = Cue::fade(&src.number, &src.name, None);
        cue.id = cue_id;
        apply_common_fields(&mut cue, src);
        return cue;
    }

    // Multi-action fades (e.g. crossfades) or `startIfStopped` fades expand into a Timeline Group
    // so every action executes concurrently in fineQ just like in MusiCue.
    let mut group = Cue::group(&src.number, &src.name, GroupMode::Timeline);
    group.id = cue_id;
    apply_common_fields(&mut group, src);

    let mut children = Vec::new();
    for (idx, action) in src.fade_actions.iter().enumerate() {
        let target = id_map.get(&action.target_cue_id).copied();
        let child_num = if src.number.is_empty() {
            String::new()
        } else {
            format!("{}.{}", src.number, idx + 1)
        };
        if action.start_if_stopped {
            let mut start_cue = Cue::control(
                &child_num,
                format!("Start target {}", idx + 1),
                ControlAction::Start,
                target,
            );
            start_cue.pre_wait_secs = action.delay_secs;
            children.push(start_cue);
        }
        if action.fade_gain {
            let mut fade_cue = Cue::fade(
                if action.start_if_stopped { "" } else { &child_num },
                if action.start_if_stopped {
                    format!("Fade in {}", idx + 1)
                } else {
                    format!("Fade {}", idx + 1)
                },
                target,
            );
            fade_cue.pre_wait_secs = action.delay_secs;
            apply_fade_action(&mut fade_cue, action, stop_all);
            children.push(fade_cue);
        }
    }

    if let CuePayload::Group(ref mut g) = group.payload {
        g.children = children;
    }
    group
}

fn apply_common_fields(dst: &mut Cue, src: &ParsedCue) {
    dst.notes = src.notes.clone();
    dst.armed = src.armed;
    dst.flagged = src.flagged;
    dst.auto_load = src.auto_load;
    dst.skip_if_disarmed = src.skip_if_disarmed;
    dst.pre_wait_secs = src.pre_wait_secs;
    dst.post_wait_secs = src.post_wait_secs;
    dst.continue_mode = match src.continue_mode {
        1 => ContinueMode::AutoContinue,
        2 => ContinueMode::AutoFollow,
        _ => ContinueMode::DoNotContinue,
    };
    if !src.hotkey.trim().is_empty() {
        dst.triggers.hotkey = Some(src.hotkey.trim().to_owned());
    }
}

fn apply_fade_action(cue: &mut Cue, action: &ParsedFadeAction, stop_all: bool) {
    if let CuePayload::Fade(ref mut f) = cue.payload {
        f.duration_secs = action.duration_secs;
        f.target_master_db = action.fade_gain.then_some(action.target_gain_db as f32);
        f.stop_target_when_done = action.stop_at_end || stop_all;
        let (curve, shape, intensity, custom_up) = map_fade_curve(action.curve);
        f.curve = curve;
        f.curve_shape = shape;
        f.curve_intensity = intensity;
        f.audio_domain = FadeAudioDomain::Decibel;
        f.mirror_curves = true;
        f.custom_up_points = custom_up;
        f.custom_down_points = Vec::new();
    }
}

fn map_group_mode(mode: i32) -> GroupMode {
    match mode {
        1 => GroupMode::Playlist,
        2 => GroupMode::StartFirstAndEnter,
        3 => GroupMode::StartFirstAndGoToNext,
        4 => GroupMode::Random,
        _ => GroupMode::Timeline,
    }
}

fn map_fade_curve(curve: i32) -> (FadeCurve, FadeCurveShape, f64, Vec<FadeCurvePoint>) {
    match curve {
        // linear
        0 => (FadeCurve::Linear, FadeCurveShape::Linear, 1.0, Vec::new()),
        // easeIn: t^2 matches Parametric(intensity = -1.0)
        1 => (FadeCurve::Logarithmic, FadeCurveShape::Parametric, -1.0, Vec::new()),
        // easeOut: 1 - (1 - t)^2 matches Parametric(intensity = 1.0)
        2 => (FadeCurve::Logarithmic, FadeCurveShape::Parametric, 1.0, Vec::new()),
        // sCurve
        3 => (FadeCurve::SCurve, FadeCurveShape::SCurve, 1.0, Vec::new()),
        // inverseSCurve approximated as cubic Bézier (0,0)-(0,0.5)-(1,0.5)-(1,1)
        4 => (
            FadeCurve::SCurve,
            FadeCurveShape::Custom,
            1.0,
            vec![
                FadeCurvePoint { x: 0.0, y: 0.5 },
                FadeCurvePoint { x: 1.0, y: 0.5 },
            ],
        ),
        // exponential (k=4) approximated by Parametric(intensity = -3.0)
        5 => (FadeCurve::Logarithmic, FadeCurveShape::Parametric, -3.0, Vec::new()),
        // logarithmic (k=4) approximated by Parametric(intensity = 3.0)
        6 => (FadeCurve::Logarithmic, FadeCurveShape::Parametric, 3.0, Vec::new()),
        // equalPower: sin(t * pi/2) closely matches Parametric(intensity = 0.65)
        7 => (FadeCurve::EqualPower, FadeCurveShape::Parametric, 0.65, Vec::new()),
        _ => (FadeCurve::SCurve, FadeCurveShape::SCurve, 1.0, Vec::new()),
    }
}

fn build_integrated_fade_points(fade_in: f64, fade_out: f64, eff: f64) -> Vec<FadeCurvePoint> {
    let mut points = Vec::new();
    let total = fade_in + fade_out;
    let scale = if total > eff && total > 0.0 {
        eff / total
    } else {
        1.0
    };
    let in_frac = (fade_in * scale / eff).clamp(0.0, 1.0);
    let out_frac = (fade_out * scale / eff).clamp(0.0, 1.0);
    if in_frac > 0.0 {
        points.push(FadeCurvePoint { x: 0.0, y: 0.0 });
        points.push(FadeCurvePoint { x: in_frac, y: 1.0 });
    }
    if out_frac > 0.0 {
        let start = (1.0 - out_frac).max(in_frac);
        points.push(FadeCurvePoint { x: start, y: 1.0 });
        points.push(FadeCurvePoint { x: 1.0, y: 0.0 });
    }
    points
}

fn collect_fade_warnings(cue: &ParsedCue, warnings: &mut Vec<String>) {
    let label = cue_display_name(cue);
    if cue.fade_actions.len() > 1 || cue.fade_actions.iter().any(|a| a.start_if_stopped) {
        warnings.push(format!(
            "“{label}”: expands into a Timeline Group to preserve all fade/start actions."
        ));
    }
    if cue.fade_actions.iter().any(|a| a.fade_pan) {
        warnings.push(format!(
            "“{label}”: pan fading is not supported by fineQ Fade cues and will be skipped."
        ));
    }
    if let Some(action) = cue.fade_actions.iter().find(|a| a.start_if_stopped) {
        warnings.push(format!(
            "“{label}”: start-if-stopped uses a Control (Start) cue; initial {:.1} dB start level is not applied before fading.",
            action.start_gain_db
        ));
    }
    if cue.fade_actions.iter().any(|a| a.curve == 4) {
        warnings.push(format!(
            "“{label}”: Inverse S-curve is approximated with a custom Bézier curve."
        ));
    }
}

fn summarize_cue(cue: &ParsedCue, names: &HashMap<i32, &str>) -> String {
    match cue.kind {
        MusicueCueKind::Audio => {
            let mut parts = Vec::new();
            if !cue.audio_entry.is_empty() {
                parts.push(strip_musicue_prefix(&normalize_entry_key(&cue.audio_entry)));
            } else if !cue.original_path.is_empty() {
                let name = Path::new(&cue.original_path)
                    .file_name()
                    .and_then(|n| n.to_str())
                    .unwrap_or("Audio file");
                parts.push(name.to_owned());
            } else {
                parts.push("No audio file".into());
            }
            if cue.loop_enabled {
                parts.push("Loop".into());
            }
            if cue.gain_db.abs() > 0.05 {
                parts.push(format!("{:+.1} dB", cue.gain_db));
            }
            parts.join(" · ")
        }
        MusicueCueKind::Group => {
            let label = match cue.group_mode {
                1 => "Playlist",
                2 => "Start First & Enter",
                3 => "Start First & Go to Next",
                4 => "Random",
                _ => "Timeline",
            };
            label.to_owned()
        }
        MusicueCueKind::Fade => {
            if cue.fade_actions.is_empty() {
                return "No fade actions".into();
            }
            if cue.fade_actions.len() == 1 {
                let a = &cue.fade_actions[0];
                let target = names
                    .get(&a.target_cue_id)
                    .copied()
                    .filter(|s| !s.is_empty())
                    .unwrap_or("target");
                return format!("{target} · {:.1}s", a.duration_secs);
            }
            format!("{} actions · {:.1}s", cue.fade_actions.len(), effective_duration(cue))
        }
    }
}

fn effective_audio_duration(cue: &ParsedCue) -> f64 {
    if cue.trim_end > cue.trim_start {
        cue.trim_end - cue.trim_start
    } else {
        (cue.duration_secs - cue.trim_start).max(0.0)
    }
}

fn effective_duration(cue: &ParsedCue) -> f64 {
    match cue.kind {
        MusicueCueKind::Fade => cue
            .fade_actions
            .iter()
            .map(|a| a.delay_secs + a.duration_secs)
            .fold(0.0, f64::max),
        MusicueCueKind::Audio => effective_audio_duration(cue),
        MusicueCueKind::Group => 0.0,
    }
}

fn workspace_title(path: &Path) -> String {
    path.file_stem()
        .and_then(|s| s.to_str())
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .unwrap_or("Imported Show")
        .to_owned()
}

fn cue_display_name(cue: &ParsedCue) -> String {
    if cue.name.trim().is_empty() {
        format!("Untitled {}", cue.kind.label())
    } else {
        cue.name.trim().to_owned()
    }
}

fn normalize_entry_key(raw: &str) -> String {
    raw.trim().replace('\\', "/")
}

/// Strips MusiCue's `audio/<index>_` prefix so converted bundles use clean filenames.
fn strip_musicue_prefix(entry_name: &str) -> String {
    let base = entry_name
        .rsplit('/')
        .next()
        .unwrap_or(entry_name);
    let stripped = match base.split_once('_') {
        Some((digits, rest)) if !digits.is_empty() && digits.chars().all(|c| c.is_ascii_digit()) && !rest.is_empty() => rest,
        _ => base,
    };
    let cleaned: String = stripped
        .chars()
        .map(|ch| if ch.is_control() || "<>:\"/\\|?*".contains(ch) { '_' } else { ch })
        .collect();
    if cleaned.trim_end_matches([' ', '.']).is_empty() {
        "media".into()
    } else {
        cleaned.trim_end_matches([' ', '.']).to_owned()
    }
}

fn parse_i32(el: &XmlElement, key: &str, default: i32) -> i32 {
    el.attr(key)
        .and_then(|v| v.trim().parse::<i32>().ok())
        .unwrap_or(default)
}

fn parse_f64(el: &XmlElement, key: &str, default: f64) -> f64 {
    el.attr(key)
        .and_then(|v| v.trim().parse::<f64>().ok())
        .filter(|v| v.is_finite())
        .unwrap_or(default)
}

fn parse_bool(el: &XmlElement, key: &str, default: bool) -> bool {
    match el.attr(key).map(str::trim) {
        Some("1") | Some("true") | Some("TRUE") => true,
        Some("0") | Some("false") | Some("FALSE") => false,
        _ => default,
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::bundle::load_bundle;
    use std::io::Write;
    use std::process::Command;

    /// Builds a real Deflate-compressed `.musicue` ZIP using Python's `zipfile` (same format as
    /// JUCE's `ZipFile::Builder` at level 6). Falls back cleanly if Python is unavailable.
    fn write_test_zip(dest: &Path, entries: &[(&str, &[u8])]) {
        let script = r#"
import sys, zipfile, json, base64
dest = sys.argv[1]
items = json.loads(sys.stdin.read())
with zipfile.ZipFile(dest, 'w', compression=zipfile.ZIP_DEFLATED, compresslevel=6) as zf:
    for item in items:
        zf.writestr(item['name'], base64.b64decode(item['data']))
"#;
        let payload = serde_json::Value::Array(
            entries
                .iter()
                .map(|(name, data)| {
                    serde_json::json!({
                        "name": name,
                        "data": base64_encode(data),
                    })
                })
                .collect(),
        );
        let mut child = Command::new("python3")
            .args(["-c", script, dest.to_str().unwrap()])
            .stdin(std::process::Stdio::piped())
            .spawn()
            .expect("python3 available for zip test fixture");
        child
            .stdin
            .as_mut()
            .unwrap()
            .write_all(payload.to_string().as_bytes())
            .unwrap();
        let status = child.wait().unwrap();
        assert!(status.success(), "python3 zipfile fixture creation failed");
    }

    fn base64_encode(input: &[u8]) -> String {
        const TABLE: &[u8; 64] =
            b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
        let mut out = String::with_capacity(input.len().div_ceil(3) * 4);
        for chunk in input.chunks(3) {
            let b0 = chunk[0] as u32;
            let b1 = *chunk.get(1).unwrap_or(&0) as u32;
            let b2 = *chunk.get(2).unwrap_or(&0) as u32;
            let triple = (b0 << 16) | (b1 << 8) | b2;
            out.push(TABLE[((triple >> 18) & 0x3F) as usize] as char);
            out.push(TABLE[((triple >> 12) & 0x3F) as usize] as char);
            out.push(if chunk.len() > 1 {
                TABLE[((triple >> 6) & 0x3F) as usize] as char
            } else {
                '='
            });
            out.push(if chunk.len() > 2 {
                TABLE[(triple & 0x3F) as usize] as char
            } else {
                '='
            });
        }
        out
    }

    #[test]
    fn preview_and_convert_musicue_v3_archive() {
        let root = std::env::temp_dir().join(format!("fineq_mcue_{}", uuid::Uuid::new_v4()));
        fs::create_dir_all(&root).unwrap();
        let src = root.join("Opening Night.musicue");
        let dst = root.join("Opening Night.fineq");

        // Repeatable payload compresses strongly with Deflate level 6 (dynamic Huffman).
        let audio_bytes: Vec<u8> = b"RIFFdemoWAVEfmt data"
            .iter()
            .copied()
            .cycle()
            .take(40_000)
            .collect();

        let xml = r#"<?xml version="1.0" encoding="UTF-8"?>
<musicue-workspace version="3" masterGain="0.8" standbyCueId="10" notes="Check house speakers &amp; levels">
  <cues>
    <cue id="1" parentId="0" kind="group" groupMode="1" number="1" name="Act I &amp; Pre-Show" armed="1" flagged="0" notes="Main playlist" collapsed="0"/>
    <cue id="10" parentId="1" kind="audio" number="1.1" name="Intro Theme" duration="12.0" preWait="0.5" postWait="0.0" continueMode="1" armed="1" flagged="1" autoLoad="1" skipIfDisarmed="0" notes="Open curtain" gainDb="-3.5" pan="-0.25" trimStart="1.0" trimEnd="11.0" fadeIn="2.0" fadeOut="1.0" loop="1" hotkey="F1" target="Main Output" audioEntry="audio/0_intro.wav" originalPath="/nonexistent/intro.wav"/>
    <cue id="11" parentId="1" kind="audio" number="1.2" name="Scene One" duration="20.0" armed="1" gainDb="0.0" pan="0.0" audioEntry="audio/1_scene.wav"/>
    <cue id="20" parentId="0" kind="fade" number="2" name="Crossfade to Scene" preWait="0.2" continueMode="0" armed="1" fadeStopPolicy="0">
      <fadeActions>
        <action targetCueId="10" delay="0.0" duration="3.0" fadeGain="1" targetGainDb="-60.0" fadePan="1" targetPan="0.5" startIfStopped="0" stopAtEnd="1" curve="3"/>
        <action targetCueId="11" delay="0.5" duration="2.5" fadeGain="1" targetGainDb="0.0" fadePan="0" startIfStopped="1" startGainDb="-48.0" stopAtEnd="0" curve="1"/>
      </fadeActions>
    </cue>
    <cue id="21" parentId="0" kind="fade" number="3" name="Fade Out Scene" armed="1" fadeStopPolicy="1">
      <fadeActions>
        <action targetCueId="11" delay="0.25" duration="4.0" fadeGain="1" targetGainDb="-40.0" fadePan="0" startIfStopped="0" stopAtEnd="0" curve="7"/>
      </fadeActions>
    </cue>
  </cues>
</musicue-workspace>"#;

        write_test_zip(
            &src,
            &[
                ("workspace.xml", xml.as_bytes()),
                ("audio/0_intro.wav", &audio_bytes),
                ("audio/1_scene.wav", &audio_bytes),
            ],
        );

        let preview = preview_musicue(&src).expect("preview succeeds");
        assert_eq!(preview.title, "Opening Night");
        assert_eq!(preview.version, 3);
        assert_eq!(preview.standby_cue_id, Some(10));
        assert_eq!(preview.notes, "Check house speakers & levels");
        assert_eq!(preview.total_cues, 5);
        assert_eq!(preview.group_cues, 1);
        assert_eq!(preview.audio_cues, 2);
        assert_eq!(preview.fade_cues, 2);
        assert_eq!(preview.embedded_audio_count, 2);
        assert_eq!(preview.missing_audio_count, 0);
        assert_eq!(preview.total_embedded_bytes, (audio_bytes.len() * 2) as u64);
        assert_eq!(preview.cues[0].depth, 0);
        assert_eq!(preview.cues[1].depth, 1);
        assert_eq!(preview.cues[1].name, "Intro Theme");

        let imported = convert_musicue(&src, &dst).expect("convert succeeds");
        assert_eq!(imported.extracted_audio_count, 2);
        assert_eq!(imported.missing_audio_count, 0);
        assert!(imported.standby_cue_id.is_some());

        let loaded = load_bundle(&dst).expect("converted bundle loads cleanly");
        assert_eq!(loaded.show.title, "Opening Night");
        let root_cues = &loaded.show.cue_lists[0].cues;
        assert_eq!(root_cues.len(), 3);

        // Group cue (Playlist mode = MusiCue groupMode 1).
        let CuePayload::Group(g) = &root_cues[0].payload else {
            panic!("expected group cue");
        };
        assert_eq!(g.mode, GroupMode::Playlist);
        assert_eq!(root_cues[0].name, "Act I & Pre-Show");
        assert_eq!(g.children.len(), 2);

        // Audio cue with trim, loop, gain, pan, hotkey, integrated fade.
        let intro = &g.children[0];
        assert_eq!(Some(intro.id), imported.standby_cue_id);
        assert_eq!(intro.pre_wait_secs, 0.5);
        assert!(intro.flagged);
        assert!(intro.auto_load);
        assert_eq!(intro.triggers.hotkey.as_deref(), Some("F1"));
        let CuePayload::Audio(a) = &intro.payload else {
            panic!("expected audio cue");
        };
        assert_eq!(a.levels.master_db, -3.5);
        assert_eq!(a.pan, -0.25);
        assert_eq!(a.start_time_secs, 1.0);
        assert_eq!(a.end_time_secs, Some(11.0));
        assert!(a.infinite_loop);
        assert!(a.integrated_fade);
        assert_eq!(a.integrated_fade_points.len(), 4);
        assert_eq!(
            a.file_path.as_deref(),
            Some(Path::new("audio/intro.wav"))
        );
        assert_eq!(
            fs::read(loaded.show.resolve_media_path(a.file_path.as_deref().unwrap())).unwrap(),
            audio_bytes
        );

        // Multi-action crossfade expanded to Timeline Group with Control(Start) + 2 Fades.
        let CuePayload::Group(xfade) = &root_cues[1].payload else {
            panic!("expected crossfade to expand into timeline group");
        };
        assert_eq!(xfade.mode, GroupMode::Timeline);
        assert_eq!(xfade.children.len(), 3);
        assert!(matches!(xfade.children[0].payload, CuePayload::Fade(_)));
        assert!(matches!(xfade.children[1].payload, CuePayload::Control(_)));
        assert!(matches!(xfade.children[2].payload, CuePayload::Fade(_)));

        // Single-action fade mapped directly to Fade cue with delay folded into pre_wait.
        let CuePayload::Fade(single) = &root_cues[2].payload else {
            panic!("expected single fade cue");
        };
        assert_eq!(root_cues[2].pre_wait_secs, 0.25);
        assert_eq!(single.duration_secs, 4.0);
        assert_eq!(single.target_master_db, Some(-40.0));
        assert!(single.stop_target_when_done);
        assert_eq!(single.target_cue_id, Some(g.children[1].id));

        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn rejects_unsupported_version_and_path_traversal() {
        let root = std::env::temp_dir().join(format!("fineq_mcue_bad_{}", uuid::Uuid::new_v4()));
        fs::create_dir_all(&root).unwrap();
        let src = root.join("old.musicue");
        write_test_zip(
            &src,
            &[(
                "workspace.xml",
                br#"<musicue-workspace version="1"><cues/></musicue-workspace>"#,
            )],
        );
        let err = preview_musicue(&src).unwrap_err();
        assert!(err.to_string().contains("version 1"));

        let traversal = root.join("evil.musicue");
        write_test_zip(
            &traversal,
            &[
                (
                    "workspace.xml",
                    br#"<musicue-workspace version="3"><cues><cue id="1" kind="audio" name="bad" audioEntry="../escape.wav"/></cues></musicue-workspace>"#,
                ),
                ("../escape.wav", b"nope"),
            ],
        );
        let p = preview_musicue(&traversal).expect("preview ignores unsafe zip entry");
        assert_eq!(p.embedded_audio_count, 0);
        assert_eq!(p.missing_audio_count, 1);

        let dup = root.join("dup.musicue");
        write_test_zip(
            &dup,
            &[
                (
                    "workspace.xml",
                    br#"<musicue-workspace version="3"><cues/></musicue-workspace>"#,
                ),
                ("audio/0_a.wav", b"one"),
                ("audio\\0_a.wav", b"two"),
            ],
        );
        let dup_err = preview_musicue(&dup).unwrap_err();
        assert!(dup_err.to_string().contains("duplicate entry"));

        let _ = fs::remove_dir_all(&root);
    }
}
