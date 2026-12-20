use crate::error::ModelError;
use crate::show::{CURRENT_SCHEMA_VERSION, Show, bundle_relative_path};
use std::fs::{self, File};
use std::io::Write;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicU64, Ordering};
use std::time::{SystemTime, UNIX_EPOCH};

const SHOW_JSON_NAME: &str = "show.json";
const SHOW_BAK_NAME: &str = "show.json.bak";
const SHOW_TMP_NAME: &str = "show.json.tmp";
const CACHE_DIR_NAME: &str = ".cache";
const CACHE_PREFIX: &str = "snapshot-";

/// Number of rotated cache snapshots kept inside `<bundle>/.cache/`.
pub const CACHE_SNAPSHOT_LIMIT: usize = 20;

static CACHE_SEQ: AtomicU64 = AtomicU64::new(0);

/// Result of loading a bundle, including which file supplied the show.
#[derive(Debug, Clone)]
pub struct LoadedBundle {
    pub show: Show,
    pub bundle_dir: PathBuf,
    /// Set when `show.json` was unreadable/corrupt and the show came from the backup or a
    /// rotated cache snapshot instead.
    pub recovered_from: Option<PathBuf>,
}

impl LoadedBundle {
    /// Human-readable notice suitable for surfacing in the UI.
    pub fn recovery_notice(&self) -> Option<String> {
        self.recovered_from
            .as_ref()
            .map(|path| format!("Recovered from backup ({})", path.display()))
    }
}

/// Saves a `Show` as a `.fineq` bundle directory with a durable, atomic file replacement,
/// a rotated `.bak`, and a rotated crash-recovery cache snapshot.
///
/// Referenced audio files are copied into `<bundle>/audio/` and stored as bundle-relative
/// paths, so a show keeps playing after the bundle is moved to another machine. Missing
/// media keeps its absolute path so the broken-media warning stays visible.
///
/// Layout:
/// ```text
/// <bundle_dir>/
///   show.json
///   show.json.bak (previous save, if any)
///   audio/
///   .cache/snapshot-<time>.json (up to CACHE_SNAPSHOT_LIMIT)
/// ```
///
/// Returns the resolved bundle directory so callers can remember where the show really lives
/// (for example when saving to an explicit `.../show.json` path).
pub fn save_bundle(bundle_dir: &Path, show: &Show) -> Result<PathBuf, ModelError> {
    save_bundle_with_show(bundle_dir, show).map(|(dir, _)| dir)
}

/// Saves a show and returns both the resolved bundle directory and the normalized document
/// that was actually written (migrated, validated, bundle-relative media paths and bundle
/// directory). Callers can adopt that document as the in-memory baseline without re-importing
/// media or doing filesystem work under the engine lock.
pub fn save_bundle_with_show(
    bundle_dir: &Path,
    show: &Show,
) -> Result<(PathBuf, Show), ModelError> {
    // Refuse to write documents from a newer schema, and never keep a stale version number.
    if show.schema_version > CURRENT_SCHEMA_VERSION {
        return Err(ModelError::UnsupportedSchemaVersion(show.schema_version));
    }
    let mut current = show.clone();
    current.migrate()?;
    current.validate()?;

    let dir = resolve_bundle_dir_for_save(bundle_dir);
    let audio_dir = dir.join("audio");
    for sub in [&dir, &audio_dir, &dir.join(CACHE_DIR_NAME)] {
        fs::create_dir_all(sub).map_err(|source| ModelError::Io {
            path: sub.clone(),
            source,
        })?;
    }
    import_bundle_media(&mut current, &dir)?;
    current.bundle_dir = Some(dir.clone());

    let show_path = dir.join(SHOW_JSON_NAME);
    let tmp_path = dir.join(SHOW_TMP_NAME);
    let bak_path = dir.join(SHOW_BAK_NAME);

    let json = serde_json::to_string_pretty(&current)?;

    // 1. Write the new document to a temp file and flush it to stable storage.
    {
        let mut tmp = File::create(&tmp_path).map_err(|source| ModelError::Io {
            path: tmp_path.clone(),
            source,
        })?;
        tmp.write_all(json.as_bytes())
            .and_then(|_| tmp.sync_all())
            .map_err(|source| ModelError::Io {
                path: tmp_path.clone(),
                source,
            })?;
    }

    // 2. Rotate the previous document into .bak. Unlike a best-effort copy, a failure here is
    //    surfaced because losing the only previous version is a data-integrity problem.
    if show_path.exists() {
        if let Err(source) = fs::copy(&show_path, &bak_path) {
            let _ = fs::remove_file(&tmp_path);
            return Err(ModelError::Io {
                path: bak_path,
                source,
            });
        }
        let bak = match File::open(&bak_path) {
            Ok(bak) => bak,
            Err(source) => {
                let _ = fs::remove_file(&tmp_path);
                return Err(ModelError::Io {
                    path: bak_path,
                    source,
                });
            }
        };
        if let Err(source) = bak.sync_all() {
            let _ = fs::remove_file(&tmp_path);
            return Err(ModelError::Io {
                path: bak_path,
                source,
            });
        }
    }

    // 3. Atomically replace show.json and fsync the containing directory so the rename is
    //    durable across a crash.
    fs::rename(&tmp_path, &show_path).map_err(|source| {
        let _ = fs::remove_file(&tmp_path);
        ModelError::Io {
            path: show_path.clone(),
            source,
        }
    })?;
    sync_dir(&dir)?;

    // 4. Record a rotated crash-recovery snapshot.
    write_cache_snapshot(&dir, &json)?;

    Ok((dir, current))
}

/// Loads a `Show` from a `.fineq` bundle directory or a direct path to `show.json`.
///
/// If `show.json` cannot be read or parsed, the newest valid `.bak`/cache snapshot is used and
/// [`LoadedBundle::recovered_from`] is set. A future schema version is never recovered around:
/// it is refused so an older build cannot overwrite a newer document.
pub fn load_bundle(path: &Path) -> Result<LoadedBundle, ModelError> {
    let (bundle_dir, show_path) = resolve_bundle_dir_for_load(path)?;

    let first_error: ModelError;
    match fs::read_to_string(&show_path) {
        Ok(raw) => match serde_json::from_str::<Show>(&raw) {
            Ok(mut show) => {
                show.migrate()?;
                show.validate()?;
                show.bundle_dir = Some(bundle_dir.clone());
                return Ok(LoadedBundle {
                    show,
                    bundle_dir,
                    recovered_from: None,
                });
            }
            Err(error) => first_error = ModelError::Json(error),
        },
        Err(source) => {
            first_error = ModelError::Io {
                path: show_path.clone(),
                source,
            }
        }
    }

    for candidate in recovery_candidates(&bundle_dir) {
        let Ok(raw) = fs::read_to_string(&candidate) else {
            continue;
        };
        let Ok(mut show) = serde_json::from_str::<Show>(&raw) else {
            continue;
        };
        // Skip candidates from a newer schema; they cannot be interpreted by this build.
        if show.migrate().is_err() || show.validate().is_err() {
            continue;
        }
        show.bundle_dir = Some(bundle_dir.clone());
        return Ok(LoadedBundle {
            show,
            bundle_dir,
            recovered_from: Some(candidate),
        });
    }

    Err(first_error)
}

fn resolve_bundle_dir_for_load(path: &Path) -> Result<(PathBuf, PathBuf), ModelError> {
    if path.is_dir() {
        Ok((path.to_path_buf(), path.join(SHOW_JSON_NAME)))
    } else if path.file_name().and_then(|n| n.to_str()) == Some(SHOW_JSON_NAME) {
        let parent = path
            .parent()
            .ok_or_else(|| ModelError::InvalidPath(path.to_path_buf()))?;
        Ok((parent.to_path_buf(), path.to_path_buf()))
    } else {
        Err(ModelError::InvalidPath(path.to_path_buf()))
    }
}

fn resolve_bundle_dir_for_save(path: &Path) -> PathBuf {
    if path.extension().and_then(|e| e.to_str()) == Some("fineq") {
        path.to_path_buf()
    } else if path.file_name().and_then(|n| n.to_str()) == Some(SHOW_JSON_NAME) {
        path.parent().unwrap_or(path).to_path_buf()
    } else {
        path.with_extension("fineq")
    }
}

/// Copies referenced audio into `<bundle_dir>/audio/` and rewrites the show's cue paths to be
/// bundle-relative. Used by `save_bundle` and by the app after a save so the in-memory model
/// matches the portable document and playback uses the bundle copy.
pub fn import_bundle_media(show: &mut Show, bundle_dir: &Path) -> Result<(), ModelError> {
    let audio_dir = bundle_dir.join("audio");
    fs::create_dir_all(&audio_dir).map_err(|source| ModelError::Io {
        path: audio_dir.clone(),
        source,
    })?;
    import_media(&mut show.cue_lists, bundle_dir, &audio_dir)
}

/// Copies every referenced audio file into the bundle and rewrites its path to be relative.
fn import_media(
    cue_lists: &mut [crate::show::CueList],
    bundle_dir: &Path,
    audio_dir: &Path,
) -> Result<(), ModelError> {
    let mut copied: std::collections::HashMap<PathBuf, PathBuf> = std::collections::HashMap::new();
    for list in cue_lists {
        import_media_in(&mut list.cues, bundle_dir, audio_dir, &mut copied)?;
    }
    Ok(())
}

fn import_media_in(
    cues: &mut [crate::cue::Cue],
    bundle_dir: &Path,
    audio_dir: &Path,
    copied: &mut std::collections::HashMap<PathBuf, PathBuf>,
) -> Result<(), ModelError> {
    for cue in cues.iter_mut() {
        if let crate::cue::CuePayload::Audio(audio) = &mut cue.payload {
            let Some(source) = audio.file_path.clone() else {
                continue;
            };
            // Already portable (relative to this bundle) or nothing to import.
            if source.is_relative() {
                continue;
            }
            if let Some(relative) = bundle_relative_path(bundle_dir, &source) {
                audio.file_path = Some(relative);
                continue;
            }
            if !source.is_file() {
                // Leave absolute so the missing-media warning stays accurate.
                continue;
            }
            let relative = if let Some(existing) = copied.get(&source) {
                existing.clone()
            } else {
                let relative = copy_into_audio_dir(audio_dir, &source)?;
                copied.insert(source, relative.clone());
                relative
            };
            audio.file_path = Some(relative);
        }
        if let crate::cue::CuePayload::Group(group) = &mut cue.payload {
            import_media_in(&mut group.children, bundle_dir, audio_dir, copied)?;
        }
    }
    Ok(())
}

/// Copies `source` into `audio_dir` under its file name (disambiguated on collision) and returns
/// the bundle-relative path. Re-uses an identical existing copy instead of duplicating bytes.
fn copy_into_audio_dir(audio_dir: &Path, source: &Path) -> Result<PathBuf, ModelError> {
    let name = source
        .file_name()
        .map(PathBuf::from)
        .unwrap_or_else(|| PathBuf::from("media"));
    let stem = source
        .file_stem()
        .and_then(|s| s.to_str())
        .unwrap_or("media");
    let extension = source.extension().and_then(|e| e.to_str());
    let mut candidate = name;
    let mut index = 0;
    loop {
        let destination = audio_dir.join(&candidate);
        if !destination.exists() {
            break;
        }
        if same_size(&destination, source) {
            return Ok(PathBuf::from("audio").join(candidate));
        }
        index += 1;
        candidate = match extension {
            Some(extension) => PathBuf::from(format!("{stem}-{index}.{extension}")),
            None => PathBuf::from(format!("{stem}-{index}")),
        };
    }
    let destination = audio_dir.join(&candidate);
    fs::copy(source, &destination).map_err(|source_err| ModelError::Io {
        path: destination.clone(),
        source: source_err,
    })?;
    Ok(PathBuf::from("audio").join(candidate))
}

/// Cheap "already imported" test: same file name and byte length. Reading every media file on
/// each autosave would be wasteful for large audio, so content equality is not re-checked.
fn same_size(a: &Path, b: &Path) -> bool {
    match (fs::metadata(a), fs::metadata(b)) {
        (Ok(a_meta), Ok(b_meta)) => a_meta.len() == b_meta.len(),
        _ => false,
    }
}

fn sync_dir(dir: &Path) -> Result<(), ModelError> {    let handle = File::open(dir).map_err(|source| ModelError::Io {
        path: dir.to_path_buf(),
        source,
    })?;
    handle.sync_all().map_err(|source| ModelError::Io {
        path: dir.to_path_buf(),
        source,
    })
}

fn cache_dir(bundle_dir: &Path) -> PathBuf {
    bundle_dir.join(CACHE_DIR_NAME)
}

/// Writes (and rotates) a crash-recovery snapshot inside `.cache/`.
pub fn write_cache_snapshot(bundle_dir: &Path, json: &str) -> Result<PathBuf, ModelError> {
    let dir = cache_dir(bundle_dir);
    fs::create_dir_all(&dir).map_err(|source| ModelError::Io {
        path: dir.clone(),
        source,
    })?;

    let millis = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_millis())
        .unwrap_or(0);
    let seq = CACHE_SEQ.fetch_add(1, Ordering::Relaxed) % 10_000;
    let name = format!("{CACHE_PREFIX}{millis:013}-{seq:04}.json");
    let path = dir.join(name);
    let tmp = path.with_extension("tmp");

    {
        let mut file = File::create(&tmp).map_err(|source| ModelError::Io {
            path: tmp.clone(),
            source,
        })?;
        file.write_all(json.as_bytes())
            .and_then(|_| file.sync_all())
            .map_err(|source| ModelError::Io {
                path: tmp.clone(),
                source,
            })?;
    }
    fs::rename(&tmp, &path).map_err(|source| ModelError::Io {
        path: path.clone(),
        source,
    })?;
    sync_dir(&dir)?;

    rotate_cache(&dir)?;
    Ok(path)
}

fn rotate_cache(dir: &Path) -> Result<(), ModelError> {
    let mut snapshots = cache_snapshots(dir);
    while snapshots.len() > CACHE_SNAPSHOT_LIMIT {
        let oldest = snapshots.remove(0);
        let _ = fs::remove_file(&oldest);
    }
    Ok(())
}

fn cache_snapshots(dir: &Path) -> Vec<PathBuf> {
    let Ok(entries) = fs::read_dir(dir) else {
        return Vec::new();
    };
    let mut paths: Vec<PathBuf> = entries
        .filter_map(|entry| entry.ok().map(|e| e.path()))
        .filter(|path| {
            path.file_name()
                .and_then(|name| name.to_str())
                    .is_some_and(|name| {
                        name.starts_with(CACHE_PREFIX)
                            && name.ends_with(".json")
                            && !name[CACHE_PREFIX.len()..].starts_with("tmp-")
                    })
        })
        .collect();
    paths.sort();
    paths
}

/// Candidate recovery files, newest first. Includes `.bak` and every cache snapshot.
fn recovery_candidates(bundle_dir: &Path) -> Vec<PathBuf> {
    let bak = bundle_dir.join(SHOW_BAK_NAME);
    let mut candidates: Vec<(u128, PathBuf)> = Vec::new();
    let modified = |path: &Path| -> u128 {
        fs::metadata(path)
            .and_then(|m| m.modified())
            .ok()
            .and_then(|time| time.duration_since(UNIX_EPOCH).ok())
            .map(|d| d.as_nanos())
            .unwrap_or(0)
    };
    if bak.is_file() {
        candidates.push((modified(&bak), bak));
    }
    for snapshot in cache_snapshots(&cache_dir(bundle_dir)) {
        candidates.push((modified(&snapshot), snapshot));
    }
    candidates.sort_by(|a, b| b.0.cmp(&a.0));
    candidates.into_iter().map(|(_, path)| path).collect()
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::cue::Cue;

    fn temp_bundle(label: &str) -> PathBuf {
        std::env::temp_dir()
            .join(format!("fineq_test_{label}_{}", uuid::Uuid::new_v4()))
            .join("TestShow.fineq")
    }

    #[test]
    fn round_trip_bundle_save_and_load() {
        let bundle_path = temp_bundle("roundtrip");
        let show = Show::starter_template();

        let resolved = save_bundle(&bundle_path, &show).expect("save bundle");
        assert_eq!(resolved, bundle_path);
        assert!(bundle_path.join("audio").is_dir());
        assert!(bundle_path.join(".cache").is_dir());
        assert!(bundle_path.join("show.json").is_file());
        assert_eq!(cache_snapshots(&bundle_path.join(".cache")).len(), 1);

        // Second save should rotate show.json.bak.
        let mut modified = show.clone();
        modified.title = "Updated Show".to_owned();
        save_bundle(&bundle_path, &modified).expect("second save");
        assert!(bundle_path.join("show.json.bak").is_file());

        let loaded = load_bundle(&bundle_path).expect("load bundle");
        assert_eq!(loaded.bundle_dir, bundle_path);
        assert_eq!(loaded.show, modified);
        assert!(loaded.recovered_from.is_none());

        let _ = fs::remove_dir_all(bundle_path.parent().unwrap());
    }

    #[test]
    fn save_resolves_show_json_path_to_bundle_dir() {
        let bundle_path = temp_bundle("resolve");
        let show = Show::new("Resolve");
        let resolved = save_bundle(&bundle_path.join("show.json"), &show).expect("save");
        assert_eq!(resolved, bundle_path);
        assert!(bundle_path.join("show.json").is_file());
        let _ = fs::remove_dir_all(bundle_path.parent().unwrap());
    }

    #[test]
    fn save_bundle_with_show_returns_the_normalized_persisted_document() {
        let bundle_path = temp_bundle("normalized");
        let source = bundle_path.parent().unwrap().join("source.wav");
        fs::create_dir_all(source.parent().unwrap()).unwrap();
        fs::write(&source, b"media bytes").unwrap();
        let mut show = Show::new("Normalized");
        show.cue_lists[0]
            .cues
            .push(Cue::audio("1", "source", Some(source), None));

        let (resolved, saved) = save_bundle_with_show(&bundle_path, &show).unwrap();
        assert_eq!(resolved, bundle_path);
        assert_eq!(saved.bundle_dir.as_ref(), Some(&bundle_path));
        let crate::cue::CuePayload::Audio(audio) = &saved.cue_lists[0].cues[0].payload else {
            panic!("audio cue");
        };
        assert_eq!(
            audio.file_path.as_deref(),
            Some(Path::new("audio/source.wav"))
        );
        assert_eq!(saved, load_bundle(&bundle_path).unwrap().show);

        // The public wrapper keeps returning only the resolved bundle directory.
        assert_eq!(save_bundle(&bundle_path, &show).unwrap(), bundle_path);
        let _ = fs::remove_dir_all(bundle_path.parent().unwrap());
    }

    #[test]
    fn unfinished_cache_snapshots_are_not_recovery_candidates() {
        let bundle_path = temp_bundle("unfinished");
        let cache = cache_dir(&bundle_path);
        fs::create_dir_all(&cache).unwrap();
        let previous_temp = cache.join(format!("{CACHE_PREFIX}tmp-0001.json"));
        let current_temp = cache.join(format!("{CACHE_PREFIX}0000000000000-0001.tmp"));
        fs::write(&previous_temp, "{}").unwrap();
        fs::write(&current_temp, "{}").unwrap();

        assert!(recovery_candidates(&bundle_path).is_empty());
        let _ = fs::remove_dir_all(bundle_path.parent().unwrap());
    }

    #[test]
    fn corrupt_show_json_recovers_from_newest_snapshot() {
        let bundle_path = temp_bundle("recover");
        let show = Show::new("Original");
        save_bundle(&bundle_path, &show).expect("save 1");

        let mut updated = show.clone();
        updated.title = "Latest".to_owned();
        save_bundle(&bundle_path, &updated).expect("save 2");

        // The newest cache snapshot holds the latest save.
        fs::write(bundle_path.join("show.json"), b"{ not json").expect("corrupt");
        let loaded = load_bundle(&bundle_path).expect("recover");
        assert_eq!(loaded.show.title, "Latest");
        assert!(loaded.recovered_from.is_some());
        assert_eq!(
            loaded.recovery_notice().as_deref().map(|n| n.starts_with("Recovered from backup")),
            Some(true)
        );

        let _ = fs::remove_dir_all(bundle_path.parent().unwrap());
    }

    #[test]
    fn corrupt_show_json_falls_back_to_bak_without_cache() {
        let bundle_path = temp_bundle("bak");
        let show = Show::new("Original");
        save_bundle(&bundle_path, &show).expect("save 1");
        let mut updated = show.clone();
        updated.title = "Second".to_owned();
        save_bundle(&bundle_path, &updated).expect("save 2");

        fs::remove_dir_all(bundle_path.join(".cache")).expect("remove cache");
        fs::write(bundle_path.join("show.json"), b"nope").expect("corrupt");
        let loaded = load_bundle(&bundle_path).expect("recover from bak");
        assert_eq!(loaded.show.title, "Original");
        assert_eq!(loaded.recovered_from.as_deref(), Some(bundle_path.join("show.json.bak").as_path()));

        let _ = fs::remove_dir_all(bundle_path.parent().unwrap());
    }

    #[test]
    fn cache_rotation_keeps_twenty_snapshots() {
        let bundle_path = temp_bundle("rotate");
        let show = Show::new("Rotate");
        for _ in 0..(CACHE_SNAPSHOT_LIMIT + 5) {
            write_cache_snapshot(&bundle_path, &serde_json::to_string(&show).unwrap()).unwrap();
        }
        assert_eq!(
            cache_snapshots(&bundle_path.join(".cache")).len(),
            CACHE_SNAPSHOT_LIMIT
        );
        let _ = fs::remove_dir_all(bundle_path.parent().unwrap());
    }

    #[test]
    fn future_schema_version_is_refused_on_load_and_save() {
        let bundle_path = temp_bundle("future");
        let mut show = Show::new("Future");
        show.schema_version = CURRENT_SCHEMA_VERSION + 1;
        assert!(save_bundle(&bundle_path, &show).is_err());

        // Build the file directly so load sees a future version.
        fs::create_dir_all(&bundle_path).unwrap();
        let json = serde_json::to_string(&show).unwrap();
        fs::write(bundle_path.join("show.json"), json).unwrap();
        match load_bundle(&bundle_path) {
            Err(ModelError::UnsupportedSchemaVersion(version)) => {
                assert_eq!(version, CURRENT_SCHEMA_VERSION + 1)
            }
            other => panic!("expected unsupported schema, got {other:?}"),
        }
        let _ = fs::remove_dir_all(bundle_path.parent().unwrap());
    }

    #[test]
    fn unknown_json_fields_are_ignored() {
        let bundle_path = temp_bundle("unknown");
        let show = Show::new("Known");
        save_bundle(&bundle_path, &show).unwrap();
        let path = bundle_path.join("show.json");
        let mut value: serde_json::Value =
            serde_json::from_str(&fs::read_to_string(&path).unwrap()).unwrap();
        value["future_field"] = serde_json::json!({"nested": [1, 2, 3]});
        value["settings"]["future_setting"] = serde_json::json!(true);
        fs::write(&path, serde_json::to_string(&value).unwrap()).unwrap();
        let loaded = load_bundle(&bundle_path).expect("unknown fields load");
        assert_eq!(loaded.show.title, "Known");
        let _ = fs::remove_dir_all(bundle_path.parent().unwrap());
    }

    #[test]
    fn duplicate_cue_ids_are_rejected_on_load() {
        let bundle_path = temp_bundle("dupes");
        fs::create_dir_all(&bundle_path).unwrap();
        let mut show = Show::new("Dupes");
        let duplicate = Cue::wait("1", "a", 1.0);
        show.cue_lists[0].cues = vec![duplicate.clone(), duplicate];
        fs::write(
            bundle_path.join("show.json"),
            serde_json::to_string(&show).unwrap(),
        )
        .unwrap();
        match load_bundle(&bundle_path) {
            Err(ModelError::DuplicateCueId(_)) => {}
            other => panic!("expected duplicate cue id error, got {other:?}"),
        }
        let _ = fs::remove_dir_all(bundle_path.parent().unwrap());
    }

    #[test]
    fn audio_media_is_copied_into_bundle_and_resolved_after_a_move() {
        use crate::cue::CuePayload;
        let bundle_path = temp_bundle("media");
        let source_dir = bundle_path.parent().unwrap().join("media_src");
        fs::create_dir_all(&source_dir).unwrap();
        let source = source_dir.join("tone.wav");
        fs::write(&source, b"pretend wav bytes").unwrap();
        let mut show = Show::new("Media");
        show.cue_lists[0]
            .cues
            .push(Cue::audio("1", "tone", Some(source.clone()), None));
        save_bundle(&bundle_path, &show).unwrap();

        assert!(bundle_path.join("audio").join("tone.wav").is_file());
        let json = fs::read_to_string(bundle_path.join("show.json")).unwrap();
        assert!(
            json.contains("\"audio/tone.wav\""),
            "bundled media is stored bundle-relative: {json}"
        );

        let loaded = load_bundle(&bundle_path).unwrap();
        let CuePayload::Audio(audio) = &loaded.show.cue_lists[0].cues[0].payload else {
            panic!("audio cue")
        };
        assert_eq!(audio.file_path.as_deref(), Some(Path::new("audio/tone.wav")));
        assert!(
            loaded
                .show
                .resolve_media_path(audio.file_path.as_ref().unwrap())
                .is_file()
        );

        // Moving the bundle keeps media resolvable without touching absolute paths.
        let moved = bundle_path.with_file_name("Moved.fineq");
        fs::rename(&bundle_path, &moved).unwrap();
        let loaded = load_bundle(&moved).unwrap();
        let CuePayload::Audio(audio) = &loaded.show.cue_lists[0].cues[0].payload else {
            panic!("audio cue")
        };
        assert!(
            loaded
                .show
                .resolve_media_path(audio.file_path.as_ref().unwrap())
                .is_file()
        );

        // Saving again must not duplicate the already-bundled media.
        save_bundle(&moved, &loaded.show).unwrap();
        assert_eq!(fs::read_dir(moved.join("audio")).unwrap().count(), 1);

        let _ = fs::remove_dir_all(bundle_path.parent().unwrap());
    }

    #[test]
    fn multiple_cue_lists_are_rejected_on_load_and_save() {        let bundle_path = temp_bundle("multilist");
        let mut show = Show::new("Multi");
        show.cue_lists.push(crate::show::CueList::new("Second"));
        assert!(matches!(
            save_bundle(&bundle_path, &show),
            Err(ModelError::UnsupportedCueListCount(2))
        ));

        fs::create_dir_all(&bundle_path).unwrap();
        fs::write(
            bundle_path.join("show.json"),
            serde_json::to_string(&show).unwrap(),
        )
        .unwrap();
        assert!(matches!(
            load_bundle(&bundle_path),
            Err(ModelError::UnsupportedCueListCount(2))
        ));
        let _ = fs::remove_dir_all(bundle_path.parent().unwrap());
    }
}
