use crate::cue::{Cue, CuePayload};
use crate::error::ModelError;
use crate::ids::{CueId, CueListId};
use crate::patch::PatchBank;
use serde::{Deserialize, Serialize};
use std::collections::{HashMap, HashSet};
use std::path::{Path, PathBuf};
use uuid::Uuid;

pub const CURRENT_SCHEMA_VERSION: u32 = 1;

/// Show-wide playback and remote-control settings.
///
/// Defaults mirror a brand-new QLab 5 workspace: no minimum GO interval, GO must be re-armed
/// by releasing the key, a 1 s panic fade, auto-numbering on, auto-load off, and the playhead
/// locked to the selection.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct ShowSettings {
    pub panic_duration_secs: f64,
    pub osc_listen_port: u16,
    pub osc_enabled: bool,
    /// Output device UID used for audition (preview) playback; `None` uses the cue's device.
    #[serde(default)]
    pub audition_device_uid: Option<String>,
    /// Double-GO protection: minimum wall-clock time between two GO commands (`0` = off).
    #[serde(default)]
    pub min_go_interval_secs: f64,
    /// Require the GO key to be released before the next GO key press is accepted.
    #[serde(default = "default_true")]
    pub require_key_up_before_rearm: bool,
    /// Assign the next free cue number to new cues instead of leaving the number blank.
    #[serde(default = "default_true")]
    pub auto_number_new_cues: bool,
    /// New cues default to Auto-load.
    #[serde(default)]
    pub auto_load_new_cues: bool,
    /// The playhead and the selection move together.
    #[serde(default = "default_true")]
    pub lock_playhead_to_selection: bool,
}

fn default_true() -> bool {
    true
}

impl Default for ShowSettings {
    fn default() -> Self {
        Self {
            panic_duration_secs: 1.0,
            osc_listen_port: 53001,
            osc_enabled: true,
            audition_device_uid: None,
            min_go_interval_secs: 0.0,
            require_key_up_before_rearm: true,
            auto_number_new_cues: true,
            auto_load_new_cues: false,
            lock_playhead_to_selection: true,
        }
    }
}

/// A flattened cue row produced by traversing a `CueList` tree.
#[derive(Debug, Clone)]
pub struct FlattenedCue<'a> {
    pub cue: &'a Cue,
    pub depth: usize,
    pub parent_group: Option<CueId>,
    pub index_in_parent: usize,
    pub sibling_count: usize,
}

/// Refusal reasons for [`CueList::move_cues`].
///
/// A batch move is all-or-nothing: when any cue or anchor fails validation the cue list is left
/// untouched.
#[derive(Debug, Clone, PartialEq, Eq, thiserror::Error)]
pub enum CueMoveError {
    #[error("cue {0} is not in this cue list")]
    UnknownCue(CueId),
    #[error("destination group {0} is not in this cue list")]
    UnknownParent(CueId),
    #[error("cue {0} is not a group and cannot contain cues")]
    ParentIsNotGroup(CueId),
    #[error("cue {0} cannot be moved into itself")]
    IntoItself(CueId),
    #[error("cue {0} cannot be moved into its own descendant {1}")]
    IntoDescendant(CueId, CueId),
    #[error("cue {0} is not a child of the destination parent")]
    InvalidBefore(CueId),
}

/// Validated batch move, ready to apply.
struct MovePlan {
    /// Destination container (`None` is the root list).
    parent: Option<CueId>,
    /// Insertion index in the destination once the moved cues have been lifted out.
    index: usize,
    /// Moved cues in caller order, deduplicated and without cues carried by a moved ancestor.
    moving: Vec<CueId>,
    /// How many cues actually change parent or index.
    changed: usize,
}

/// Ordered sequence of cues (and nested Group cues).
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct CueList {
    pub id: CueListId,
    pub name: String,
    pub cues: Vec<Cue>,
}

impl CueList {
    pub fn new(name: impl Into<String>) -> Self {
        Self {
            id: CueListId::new(),
            name: name.into(),
            cues: Vec::new(),
        }
    }

    /// Recursively finds a cue by ID anywhere in this cue list.
    pub fn find_cue(&self, id: CueId) -> Option<&Cue> {
        find_in_slice(&self.cues, id)
    }

    /// Recursively finds a mutable reference to a cue by ID.
    pub fn find_cue_mut(&mut self, id: CueId) -> Option<&mut Cue> {
        find_in_slice_mut(&mut self.cues, id)
    }

    /// Recursively finds the first cue matching `number` (exact trimmed match).
    pub fn find_by_number(&self, number: &str) -> Option<&Cue> {
        let target = number.trim();
        if target.is_empty() {
            return None;
        }
        find_by_number_in_slice(&self.cues, target)
    }

    /// Finds the cue matching `number` only when exactly one cue carries it.
    ///
    /// Used by number-addressed routing (OSC/MIDI "GO cue 3"): an ambiguous number must
    /// not silently fire the wrong cue, so it resolves to `None` instead of the first match.
    pub fn find_unique_by_number(&self, number: &str) -> Option<&Cue> {
        let target = number.trim();
        if target.is_empty() {
            return None;
        }
        let mut found: Option<&Cue> = None;
        for entry in self.flatten_all() {
            if entry.cue.number.trim() == target {
                if found.is_some() {
                    return None;
                }
                found = Some(entry.cue);
            }
        }
        found
    }

    /// True when a non-empty cue number is already used by another cue.
    ///
    /// `excluding` lets an in-place edit keep its own current number. A blank number is never
    /// "taken": cue numbers are optional in QLab, and a blank cue simply cannot be addressed
    /// by number.
    pub fn is_number_taken(&self, number: &str, excluding: Option<CueId>) -> bool {
        let target = number.trim();
        if target.is_empty() {
            return false;
        }
        self.flatten_all()
            .iter()
            .any(|entry| Some(entry.cue.id) != excluding && entry.cue.number.trim() == target)
    }

    /// Deep-clones the cue subtree identified by `id`, regenerates every cue (and slice)
    /// identifier, remaps targets that point inside the cloned subtree, mints a unique cue
    /// number, and inserts the clone immediately after the source. Returns the new root ID.
    pub fn duplicate_cue(&mut self, id: CueId) -> Option<CueId> {
        let mut cloned = self.find_cue(id)?.clone();
        let mut remap = HashMap::new();
        rekey_cue(&mut cloned, &mut remap);
        remap_cue_targets(&mut cloned, &remap);
        cloned.number = self.next_auto_number();
        let new_id = cloned.id;
        self.insert_after(Some(id), cloned);
        Some(new_id)
    }

    /// Flattens visible cues respecting `expanded_groups`.
    pub fn flatten_visible(&self, expanded_groups: &HashSet<CueId>) -> Vec<FlattenedCue<'_>> {
        let mut out = Vec::new();
        flatten_slice(&self.cues, 0, None, Some(expanded_groups), &mut out);
        out
    }

    /// Flattens all cues regardless of collapse state (used for playhead sequencing).
    pub fn flatten_all(&self) -> Vec<FlattenedCue<'_>> {
        let mut out = Vec::new();
        flatten_slice(&self.cues, 0, None, None, &mut out);
        out
    }

    /// Returns the ID of the next cue in sequence after `current` (skipping collapsed rules,
    /// walking top-to-bottom in tree order).
    pub fn next_cue_after(&self, current: CueId) -> Option<CueId> {
        let flat = self.flatten_all();
        let pos = flat.iter().position(|entry| entry.cue.id == current)?;
        flat.get(pos + 1).map(|entry| entry.cue.id)
    }

    /// Returns the ID of the cue before `current` in tree order.
    pub fn prev_cue_before(&self, current: CueId) -> Option<CueId> {
        let flat = self.flatten_all();
        let pos = flat.iter().position(|entry| entry.cue.id == current)?;
        pos.checked_sub(1).and_then(|idx| flat.get(idx)).map(|e| e.cue.id)
    }

    /// Inserts `cue` either into `parent_group` at `index` (if `Some`), or into the root list.
    pub fn insert_cue(
        &mut self,
        parent_group: Option<CueId>,
        index: usize,
        cue: Cue,
    ) -> Result<(), Cue> {
        let target_vec = match parent_group {
            Some(gid) => match self.find_cue_mut(gid).and_then(Cue::children_mut) {
                Some(vec) => vec,
                None => return Err(cue),
            },
            None => &mut self.cues,
        };
        let clamped = index.min(target_vec.len());
        target_vec.insert(clamped, cue);
        Ok(())
    }

    /// Inserts `cue` immediately after `anchor_id` in the same parent container,
    /// or appends to root if `anchor_id` is `None` or not found.
    pub fn insert_after(&mut self, anchor_id: Option<CueId>, cue: Cue) -> (Option<CueId>, usize) {
        if let Some(anchor) = anchor_id
            && let Some((parent_id, idx)) = self.locate(anchor)
        {
            let target_idx = idx + 1;
            let _ = self.insert_cue(parent_id, target_idx, cue);
            return (parent_id, target_idx);
        }
        let idx = self.cues.len();
        self.cues.push(cue);
        (None, idx)
    }

    /// Removes and returns `(cue, parent_group, index)` for `id`.
    pub fn remove_cue(&mut self, id: CueId) -> Option<(Cue, Option<CueId>, usize)> {
        remove_from_slice(&mut self.cues, None, id)
    }

    /// Returns `(parent_group, index_in_parent)` for `id`.
    pub fn locate(&self, id: CueId) -> Option<(Option<CueId>, usize)> {
        locate_in_slice(&self.cues, None, id)
    }

    /// Moves a cue up or down within its current parent list (`delta = -1` or `+1`).
    pub fn nudge_cue(&mut self, id: CueId, delta: isize) -> bool {
        let Some((parent_id, idx)) = self.locate(id) else {
            return false;
        };
        let list = match parent_id {
            Some(gid) => match self.find_cue_mut(gid).and_then(Cue::children_mut) {
                Some(vec) => vec,
                None => return false,
            },
            None => &mut self.cues,
        };
        let new_idx = idx as isize + delta;
        if new_idx < 0 || new_idx as usize >= list.len() {
            return false;
        }
        list.swap(idx, new_idx as usize);
        true
    }

    /// Validates a batch move without touching the list and reports how many cues it would move.
    ///
    /// Used by frontends to decide whether a drop gesture is worth an undo step.
    pub fn plan_move_cues(
        &self,
        cue_ids: &[CueId],
        parent: Option<CueId>,
        before: Option<CueId>,
    ) -> Result<usize, CueMoveError> {
        Ok(self.plan_move(cue_ids, parent, before)?.changed)
    }

    /// Moves a batch of cues under `parent` (or to the root when `None`) as one block.
    ///
    /// `before` is a sibling cue in the destination: the block is inserted immediately before
    /// it, or appended when `before` is `None` (a drop on a Group row). Each cue keeps its whole
    /// subtree and payload. Cues already in the requested position are skipped; the return value
    /// is the number of cues whose parent or index actually changed, and `Ok(0)` means the list
    /// was left untouched. A rejected move changes nothing.
    pub fn move_cues(
        &mut self,
        cue_ids: &[CueId],
        parent: Option<CueId>,
        before: Option<CueId>,
    ) -> Result<usize, CueMoveError> {
        let plan = self.plan_move(cue_ids, parent, before)?;
        if plan.changed == 0 {
            return Ok(0);
        }
        let mut blocks = Vec::with_capacity(plan.moving.len());
        for id in &plan.moving {
            if let Some((cue, _, _)) = self.remove_cue(*id) {
                blocks.push(cue);
            }
        }
        // The destination was validated above and cannot live inside a moved subtree, so it is
        // still present after lifting the cues out. Should it ever be gone, keep the cues in the
        // root list instead of dropping them.
        match self.children_vec_mut(plan.parent) {
            Some(children) => {
                let index = plan.index.min(children.len());
                children.splice(index..index, blocks);
            }
            None => {
                let index = plan.index.min(self.cues.len());
                self.cues.splice(index..index, blocks);
            }
        }
        Ok(plan.changed)
    }

    fn plan_move(
        &self,
        cue_ids: &[CueId],
        parent: Option<CueId>,
        before: Option<CueId>,
    ) -> Result<MovePlan, CueMoveError> {
        let mut requested: Vec<CueId> = Vec::with_capacity(cue_ids.len());
        for id in cue_ids {
            if !requested.contains(id) {
                requested.push(*id);
            }
        }
        if requested.is_empty() {
            return Ok(MovePlan {
                parent,
                index: 0,
                moving: Vec::new(),
                changed: 0,
            });
        }
        if let Some(group) = parent {
            match self.find_cue(group) {
                None => return Err(CueMoveError::UnknownParent(group)),
                Some(cue) if !cue.is_group() => {
                    return Err(CueMoveError::ParentIsNotGroup(group));
                }
                Some(_) => {}
            }
        }
        for &id in &requested {
            let cue = self.find_cue(id).ok_or(CueMoveError::UnknownCue(id))?;
            if let Some(group) = parent {
                if group == id {
                    return Err(CueMoveError::IntoItself(id));
                }
                if subtree_contains(cue, group) {
                    return Err(CueMoveError::IntoDescendant(id, group));
                }
            }
        }
        // A cue that sits inside another moved cue travels with that cue; treating it as a
        // separate block would tear it out of the group being moved.
        let moving: Vec<CueId> = requested
            .iter()
            .copied()
            .filter(|id| {
                !requested.iter().any(|other| {
                    other != id
                        && self
                            .find_cue(*other)
                            .is_some_and(|cue| subtree_contains(cue, *id))
                })
            })
            .collect();

        let siblings = self.sibling_ids(parent).unwrap_or_default();
        let reduced: Vec<CueId> = siblings
            .iter()
            .copied()
            .filter(|id| !moving.contains(id))
            .collect();
        let index = match before {
            None => reduced.len(),
            Some(anchor) => match reduced.iter().position(|id| *id == anchor) {
                Some(position) => position,
                // The anchor is part of the dragged block: place the block where the anchor's
                // next surviving sibling sits.
                None if moving.contains(&anchor) => siblings
                    .iter()
                    .position(|id| *id == anchor)
                    .map(|position| {
                        siblings[position + 1..]
                            .iter()
                            .find_map(|id| reduced.iter().position(|other| other == id))
                            .unwrap_or(reduced.len())
                    })
                    .unwrap_or(reduced.len()),
                None => return Err(CueMoveError::InvalidBefore(anchor)),
            },
        };

        let mut finalized: Vec<CueId> = Vec::with_capacity(siblings.len());
        finalized.extend_from_slice(&reduced[..index]);
        finalized.extend(moving.iter().copied());
        finalized.extend_from_slice(&reduced[index..]);

        let mut changed = 0;
        for (position, id) in finalized.iter().enumerate() {
            if !moving.contains(id) {
                continue;
            }
            match self.locate(*id) {
                Some((current_parent, current_index))
                    if current_parent == parent && current_index == position => {}
                _ => changed += 1,
            }
        }
        Ok(MovePlan {
            parent,
            index,
            moving,
            changed,
        })
    }

    /// Child cue IDs of `parent`, or of the root list when `None`.
    fn sibling_ids(&self, parent: Option<CueId>) -> Option<Vec<CueId>> {
        match parent {
            None => Some(self.cues.iter().map(|cue| cue.id).collect()),
            Some(id) => self
                .find_cue(id)
                .map(|cue| cue.children().iter().map(|child| child.id).collect()),
        }
    }

    /// Mutable child container of `parent`, or the root list when `None`.
    fn children_vec_mut(&mut self, parent: Option<CueId>) -> Option<&mut Vec<Cue>> {
        match parent {
            None => Some(&mut self.cues),
            Some(id) => self.find_cue_mut(id).and_then(Cue::children_mut),
        }
    }

    /// Generates the next unused sequential cue number.
    ///
    /// Numbers are hierarchical (`"1"`, `"1.1"`, `"2.3.4"`). The candidate is the highest
    /// leading integer in the list plus one, skipping any candidate that would collide with an
    /// existing top-level number or an existing dotted subtree (`"3"` is avoided while `"3.1"`
    /// exists). The result is therefore unique against every number in the list.
    pub fn next_auto_number(&self) -> String {
        let numbers: Vec<&str> = self
            .flatten_all()
            .iter()
            .map(|entry| entry.cue.number.trim())
            .filter(|number| !number.is_empty())
            .collect();
        let mut max_num: u64 = 0;
        for number in &numbers {
            let leading = number.split('.').next().unwrap_or("");
            if let Ok(n) = leading.parse::<u64>() {
                max_num = max_num.max(n);
            }
        }
        let mut candidate = max_num.saturating_add(1);
        let in_use = |value: u64| -> bool {
            let value = value.to_string();
            let dotted = format!("{value}.");
            numbers
                .iter()
                .any(|number| *number == value || number.starts_with(&dotted))
        };
        while in_use(candidate) {
            candidate = candidate.saturating_add(1);
        }
        candidate.to_string()
    }
}

/// Root show document serialized into `show.json` inside a `.fineq` bundle.
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct Show {
    #[serde(default)]
    pub schema_version: u32,
    pub title: String,
    pub cue_lists: Vec<CueList>,
    pub patches: PatchBank,
    pub settings: ShowSettings,
    /// Directory of the open `.fineq` bundle. Not serialized: it is where bundle-relative media
    /// paths (`audio/...`) are resolved from. Absolute paths are kept for legacy shows.
    #[serde(skip)]
    pub bundle_dir: Option<PathBuf>,
}

// `bundle_dir` is a runtime location, not show data; two shows that only differ in where they
// were loaded from are the same document (undo/redo and dirty checks rely on this).
impl PartialEq for Show {
    fn eq(&self, other: &Self) -> bool {
        self.schema_version == other.schema_version
            && self.title == other.title
            && self.cue_lists == other.cue_lists
            && self.patches == other.patches
            && self.settings == other.settings
    }
}

impl Show {
    /// Creates an empty show with a `"Main Cue List"` and default patches.
    pub fn new(title: impl Into<String>) -> Self {
        Self {
            schema_version: CURRENT_SCHEMA_VERSION,
            title: title.into(),
            cue_lists: vec![CueList::new("Main Cue List")],
            patches: PatchBank::default(),
            settings: ShowSettings::default(),
            bundle_dir: None,
        }
    }

    /// Resolves a stored audio path against the bundle directory.
    pub fn resolve_media_path(&self, path: &Path) -> PathBuf {
        resolve_media_path(self.bundle_dir.as_deref(), path)
    }

    /// Creates a starter demo show so a brand-new user immediately sees how cues work.
    pub fn starter_template() -> Self {
        let mut show = Self::new("Untitled Show");
        let audio_patch = show.patches.default_audio_patch_id();
        let net_patch = show.patches.default_network_patch_id();
        let midi_patch = show.patches.default_midi_patch_id();

        let mut preshow_group = Cue::group("1", "Pre-Show Sequence", crate::cue::GroupMode::Timeline);
        if let CuePayload::Group(ref mut g) = preshow_group.payload {
            let mut house_music = Cue::audio("1.1", "House Music", None, audio_patch);
            house_music.notes = "Edit this cue to choose audio, or drop files on the list to add new cues.".to_owned();
            let mut lx_cue = Cue::network("1.2", "LX Preset 1 (OSC)", net_patch);
            if let CuePayload::Network(ref mut n) = lx_cue.payload {
                n.osc_address = "/eos/cue/1/fire".to_owned();
            }
            g.children.push(house_music);
            g.children.push(lx_cue);
        }

        let mut fade_out = Cue::fade("2", "Fade House Music", Some(preshow_group.id));
        if let CuePayload::Fade(ref mut f) = fade_out.payload {
            f.duration_secs = 3.0;
        }
        let wait_cue = Cue::wait("3", "Blackout Beat", 2.0);
        let mut midi_cue = Cue::midi("4", "Curtain Call Trigger", midi_patch);
        midi_cue.notes = "Sends MIDI Note 60 on Channel 1".to_owned();
        let mut memo = Cue::memo("5", "ACT I - SCENE 1");
        memo.color = crate::cue::CueColor::Blue;

        show.cue_lists[0].cues = vec![preshow_group, fade_out, wait_cue, midi_cue, memo];
        show
    }

    pub fn primary_cue_list(&self) -> Option<&CueList> {
        self.cue_lists.first()
    }

    pub fn cue_list(&self, id: CueListId) -> Option<&CueList> {
        self.cue_lists.iter().find(|cl| cl.id == id)
    }

    pub fn cue_list_mut(&mut self, id: CueListId) -> Option<&mut CueList> {
        self.cue_lists.iter_mut().find(|cl| cl.id == id)
    }

    /// Migrates an older show document up to [`CURRENT_SCHEMA_VERSION`].
    ///
    /// Future schema versions are refused: an older build must never overwrite a document
    /// written by a newer one (that would silently drop unknown fields).
    pub fn migrate(&mut self) -> Result<(), ModelError> {
        if self.schema_version > CURRENT_SCHEMA_VERSION {
            return Err(ModelError::UnsupportedSchemaVersion(self.schema_version));
        }
        while self.schema_version < CURRENT_SCHEMA_VERSION {
            match self.schema_version {
                // Schema 0 predates the version field; bump it with no structural change.
                0 => self.schema_version = 1,
                _ => self.schema_version = CURRENT_SCHEMA_VERSION,
            }
        }
        Ok(())
    }

    /// Structural validation applied on load and before every save.
    ///
    /// Rejects duplicate cue IDs (they would make undo, targeting and playback ambiguous) and
    /// shows with more than one cue list, which the current single-list UI cannot address.
    pub fn validate(&self) -> Result<(), ModelError> {
        if self.cue_lists.len() > 1 {
            return Err(ModelError::UnsupportedCueListCount(self.cue_lists.len()));
        }
        let mut ids: HashSet<CueId> = HashSet::new();
        for list in &self.cue_lists {
            validate_cues(&list.cues, &mut ids)?;
        }
        Ok(())
    }
}

/// Resolves a stored media path: bundle-relative paths are joined to `bundle_dir`, while
/// absolute paths (legacy shows and freshly dropped files) are returned unchanged.
pub fn resolve_media_path(bundle_dir: Option<&Path>, path: &Path) -> PathBuf {
    if path.is_absolute() {
        return path.to_path_buf();
    }
    let text = path.to_string_lossy();
    if text.starts_with(['/', '\\']) || text.as_bytes().get(1) == Some(&b':') {
        return path.to_path_buf();
    }
    let portable = text.replace('\\', "/");
    match bundle_dir {
        Some(dir) => dir.join(portable),
        None => path.to_path_buf(),
    }
}

/// Returns `path` relative to `bundle_dir` when it already lives inside the bundle.
pub fn bundle_relative_path(bundle_dir: &Path, path: &Path) -> Option<PathBuf> {
    path.strip_prefix(bundle_dir).ok().map(Path::to_path_buf)
}

fn validate_cues(cues: &[Cue], ids: &mut HashSet<CueId>) -> Result<(), ModelError> {    for cue in cues {
        if !ids.insert(cue.id) {
            return Err(ModelError::DuplicateCueId(cue.id));
        }
        if let CuePayload::Group(g) = &cue.payload {
            validate_cues(&g.children, ids)?;
        }
    }
    Ok(())
}

/// Assigns fresh IDs down a cloned subtree and records old -> new mappings.
fn rekey_cue(cue: &mut Cue, remap: &mut HashMap<CueId, CueId>) {
    let new_id = CueId::new();
    remap.insert(cue.id, new_id);
    cue.id = new_id;
    if let CuePayload::Audio(audio) = &mut cue.payload {
        for slice in &mut audio.slices {
            slice.id = Uuid::new_v4();
        }
    }
    if let CuePayload::Group(group) = &mut cue.payload {
        for child in &mut group.children {
            rekey_cue(child, remap);
        }
    }
}

/// Rewrites target references that point inside the duplicated subtree. Targets outside it
/// (other cues in the show) are intentionally preserved.
fn remap_cue_targets(cue: &mut Cue, remap: &HashMap<CueId, CueId>) {
    match &mut cue.payload {
        CuePayload::Fade(fade) => {
            if let Some(target) = fade.target_cue_id
                && let Some(new_id) = remap.get(&target)
            {
                fade.target_cue_id = Some(*new_id);
            }
        }
        CuePayload::Control(control) => {
            if let Some(target) = control.target_cue_id
                && let Some(new_id) = remap.get(&target)
            {
                control.target_cue_id = Some(*new_id);
            }
        }
        CuePayload::Group(group) => {
            for child in &mut group.children {
                remap_cue_targets(child, remap);
            }
        }
        _ => {}
    }
}

/// True when `id` is anywhere below `cue` (not the cue itself).
fn subtree_contains(cue: &Cue, id: CueId) -> bool {
    cue.children()
        .iter()
        .any(|child| child.id == id || subtree_contains(child, id))
}

fn find_in_slice(cues: &[Cue], id: CueId) -> Option<&Cue> {
    for cue in cues {
        if cue.id == id {
            return Some(cue);
        }
        if let CuePayload::Group(g) = &cue.payload
            && let Some(found) = find_in_slice(&g.children, id)
        {
            return Some(found);
        }
    }
    None
}

fn find_in_slice_mut(cues: &mut [Cue], id: CueId) -> Option<&mut Cue> {
    for cue in cues {
        if cue.id == id {
            return Some(cue);
        }
        if let CuePayload::Group(g) = &mut cue.payload
            && let Some(found) = find_in_slice_mut(&mut g.children, id)
        {
            return Some(found);
        }
    }
    None
}

fn find_by_number_in_slice<'a>(cues: &'a [Cue], number: &str) -> Option<&'a Cue> {
    for cue in cues {
        if cue.number.trim() == number {
            return Some(cue);
        }
        if let CuePayload::Group(g) = &cue.payload
            && let Some(found) = find_by_number_in_slice(&g.children, number)
        {
            return Some(found);
        }
    }
    None
}

fn flatten_slice<'a>(
    cues: &'a [Cue],
    depth: usize,
    parent_group: Option<CueId>,
    expanded_groups: Option<&HashSet<CueId>>,
    out: &mut Vec<FlattenedCue<'a>>,
) {
    let sibling_count = cues.len();
    for (idx, cue) in cues.iter().enumerate() {
        out.push(FlattenedCue {
            cue,
            depth,
            parent_group,
            index_in_parent: idx,
            sibling_count,
        });
        if let CuePayload::Group(g) = &cue.payload {
            let is_expanded = expanded_groups.is_none_or(|set| set.contains(&cue.id));
            if is_expanded {
                flatten_slice(&g.children, depth + 1, Some(cue.id), expanded_groups, out);
            }
        }
    }
}

fn locate_in_slice(cues: &[Cue], parent: Option<CueId>, id: CueId) -> Option<(Option<CueId>, usize)> {
    for (idx, cue) in cues.iter().enumerate() {
        if cue.id == id {
            return Some((parent, idx));
        }
        if let CuePayload::Group(g) = &cue.payload
            && let Some(found) = locate_in_slice(&g.children, Some(cue.id), id)
        {
            return Some(found);
        }
    }
    None
}

fn remove_from_slice(
    cues: &mut Vec<Cue>,
    parent: Option<CueId>,
    id: CueId,
) -> Option<(Cue, Option<CueId>, usize)> {
    if let Some(pos) = cues.iter().position(|c| c.id == id) {
        let removed = cues.remove(pos);
        return Some((removed, parent, pos));
    }
    for cue in cues.iter_mut() {
        if let CuePayload::Group(g) = &mut cue.payload
            && let Some(found) = remove_from_slice(&mut g.children, Some(cue.id), id)
        {
            return Some(found);
        }
    }
    None
}


#[cfg(test)]
mod tests {
    use super::*;
    use crate::cue::{ControlAction, GroupMode, LoopCount, SliceMarker};

    #[test]
    fn show_settings_match_qlab_workspace_defaults() {
        let settings = ShowSettings::default();
        assert_eq!(settings.panic_duration_secs, 1.0);
        assert_eq!(settings.min_go_interval_secs, 0.0);
        assert!(settings.require_key_up_before_rearm);
        assert!(settings.auto_number_new_cues);
        assert!(!settings.auto_load_new_cues);
        assert!(settings.lock_playhead_to_selection);

        // An older document without the transport settings still loads with those defaults.
        let legacy = r#"{
            "panic_duration_secs": 2.5,
            "osc_listen_port": 53001,
            "osc_enabled": true
        }"#;
        let loaded: ShowSettings = serde_json::from_str(legacy).expect("legacy settings load");
        assert_eq!(loaded.panic_duration_secs, 2.5, "stored value wins");
        assert!(loaded.require_key_up_before_rearm);
        assert!(loaded.lock_playhead_to_selection);
        assert_eq!(loaded.min_go_interval_secs, 0.0);
    }

    #[test]
    fn blank_cue_numbers_are_optional_but_duplicates_stay_rejected() {
        let mut list = CueList::new("Main");
        list.cues = vec![Cue::wait("1", "a", 1.0)];
        assert!(!list.is_number_taken("", None), "a blank number is never taken");
        assert!(!list.is_number_taken("   ", None));
        assert!(list.is_number_taken("1", None));
    }

    #[test]
    fn number_helpers_detect_duplicates_and_ambiguity() {
        let mut list = CueList::new("Main");
        let a = Cue::wait("1", "a", 1.0);
        let b = Cue::wait("2", "b", 1.0);
        let (aid, bid) = (a.id, b.id);
        list.cues = vec![a, b];

        assert!(list.is_number_taken("1", None));
        assert!(!list.is_number_taken("1", Some(aid)));
        assert!(!list.is_number_taken("", Some(bid)), "blank numbers are optional");
        assert!(!list.is_number_taken("99", None));
        assert!(list.find_unique_by_number("2").is_some());

        list.cues[1].number = "1".into();
        assert!(list.find_unique_by_number("1").is_none());
    }

    #[test]
    fn duplicate_cue_deep_clones_remaps_internal_targets_and_mints_number() {
        let mut list = CueList::new("Main");
        let external = Cue::wait("9", "external", 1.0);
        let external_id = external.id;

        let mut group = Cue::group("1", "group", GroupMode::Timeline);
        let mut audio = Cue::audio("1.1", "audio", None, None);
        let audio_id = audio.id;
        if let CuePayload::Audio(a) = &mut audio.payload {
            a.slices.push(SliceMarker {
                id: Uuid::new_v4(),
                name: "slice".into(),
                position_secs: 1.0,
                loop_count: LoopCount::Once,
            });
        }
        let control = Cue::control("1.2", "control", ControlAction::Start, Some(audio_id));
        let mut internal_fade = Cue::fade("1.3", "fade", Some(audio_id));
        if let CuePayload::Fade(f) = &mut internal_fade.payload {
            f.target_cue_id = Some(audio_id);
        }
        let external_control =
            Cue::control("1.4", "external target", ControlAction::Start, Some(external_id));
        group
            .children_mut()
            .unwrap()
            .extend([audio, control, internal_fade, external_control]);
        let group_id = group.id;
        list.cues = vec![group, external];

        let duplicate_id = list.duplicate_cue(group_id).expect("duplicate");
        assert_ne!(duplicate_id, group_id);
        assert_eq!(list.cues.len(), 3, "clone is inserted immediately after the source");

        let original = list.find_cue(group_id).unwrap().clone();
        let duplicate = list.find_cue(duplicate_id).unwrap().clone();
        assert_eq!(duplicate.number, "10", "clone mints a unique number");
        assert_ne!(duplicate.id, original.id);

        let original_children = original.children();
        let cloned_children = duplicate.children();
        assert_eq!(original_children.len(), cloned_children.len());
        for (old, new) in original_children.iter().zip(cloned_children.iter()) {
            assert_ne!(old.id, new.id, "every child ID is regenerated");
        }

        // Internal fade/control targets point at the cloned audio cue.
        let cloned_audio_id = cloned_children[0].id;
        let CuePayload::Fade(fade) = &cloned_children[2].payload else {
            panic!("fade")
        };
        assert_eq!(fade.target_cue_id, Some(cloned_audio_id));
        let CuePayload::Control(control) = &cloned_children[1].payload else {
            panic!("control")
        };
        assert_eq!(control.target_cue_id, Some(cloned_audio_id));

        // External targets stay external.
        let CuePayload::Control(control) = &cloned_children[3].payload else {
            panic!("external control")
        };
        assert_eq!(control.target_cue_id, Some(external_id));

        // Slice identifiers are regenerated too.
        let CuePayload::Audio(cloned_audio) = &cloned_children[0].payload else {
            panic!("audio")
        };
        let CuePayload::Audio(original_audio) = &original_children[0].payload else {
            panic!("audio")
        };
        assert_ne!(cloned_audio.slices[0].id, original_audio.slices[0].id);
        assert_eq!(cloned_audio.slices[0].name, "slice");
    }

    #[test]
    fn next_auto_number_avoids_dotted_subtrees_and_collisions() {
        let mut list = CueList::new("Main");
        let mut group = Cue::group("1", "group", GroupMode::Timeline);
        group
            .children_mut()
            .unwrap()
            .extend([Cue::wait("1.1", "a", 1.0), Cue::wait("1.2", "b", 1.0)]);
        list.cues = vec![group, Cue::wait("4.7", "dotted", 1.0)];
        // Highest leading integer is 4, so the next number is 5 and is not taken.
        assert_eq!(list.next_auto_number(), "5");

        // A dotted subtree counts as occupying its leading integer.
        list.cues = vec![Cue::wait("2.1", "child", 1.0)];
        assert_eq!(list.next_auto_number(), "3");

        list.cues = vec![Cue::wait("2.1", "child", 1.0), Cue::wait("3", "three", 1.0)];
        assert_eq!(list.next_auto_number(), "4");

        list.cues = vec![Cue::wait("2", "two", 1.0), Cue::wait("3", "three", 1.0)];
        assert_eq!(list.next_auto_number(), "4");
    }

    #[test]
    fn validate_rejects_duplicate_ids_and_multiple_lists() {        let mut show = Show::new("t");
        let cue = Cue::wait("1", "a", 1.0);
        show.cue_lists[0].cues = vec![cue.clone(), cue];
        assert!(matches!(show.validate(), Err(ModelError::DuplicateCueId(_))));

        show.cue_lists[0].cues.truncate(1);
        show.cue_lists.push(CueList::new("Second"));
        assert!(matches!(
            show.validate(),
            Err(ModelError::UnsupportedCueListCount(2))
        ));
    }

    /// Root list: `group` (with `child`), `a`, `b`.
    fn move_fixture() -> (CueList, CueId, CueId, CueId, CueId) {
        let mut list = CueList::new("Main");
        let mut group = Cue::group("1", "group", GroupMode::Timeline);
        let child = Cue::wait("1.1", "child", 1.0);
        let child_id = child.id;
        group.children_mut().unwrap().push(child);
        let group_id = group.id;
        let a = Cue::wait("2", "a", 1.0);
        let b = Cue::wait("3", "b", 1.0);
        let (a_id, b_id) = (a.id, b.id);
        list.cues = vec![group, a, b];
        (list, group_id, child_id, a_id, b_id)
    }

    fn root_ids(list: &CueList) -> Vec<CueId> {
        list.cues.iter().map(|cue| cue.id).collect()
    }

    #[test]
    fn move_cues_reorders_within_a_parent() {
        let (mut list, _group, _child, a_id, b_id) = move_fixture();
        let before = root_ids(&list);

        // b before a is a same-parent reorder.
        assert_eq!(list.move_cues(&[b_id], None, Some(a_id)), Ok(1));
        assert_eq!(root_ids(&list), vec![before[0], b_id, a_id]);

        // Nothing moves when the batch is already in place, and the list is untouched.
        assert_eq!(list.move_cues(&[b_id], None, Some(a_id)), Ok(0));
        assert_eq!(root_ids(&list), vec![before[0], b_id, a_id]);

        // Appending without an anchor.
        assert_eq!(list.move_cues(&[before[0]], None, None), Ok(1));
        assert_eq!(root_ids(&list), vec![b_id, a_id, before[0]]);
    }

    #[test]
    fn move_cues_moves_into_a_group_and_keeps_the_subtree() {
        let (mut list, group_id, child_id, a_id, _b) = move_fixture();
        // Give the moved cue a subtree of its own: a child group with a nested wait.
        let mut outer = Cue::group("2", "moved group", GroupMode::Timeline);
        let mut nested_group = Cue::group("2.1", "nested", GroupMode::Timeline);
        let nested_wait = Cue::wait("2.1.1", "nested wait", 2.0);
        let nested_wait_id = nested_wait.id;
        nested_group.children_mut().unwrap().push(nested_wait);
        let nested_group_id = nested_group.id;
        outer.children_mut().unwrap().push(nested_group);
        list.find_cue_mut(a_id).unwrap().payload = outer.payload;

        assert_eq!(list.move_cues(&[a_id], Some(group_id), Some(child_id)), Ok(1));
        let group = list.find_cue(group_id).unwrap();
        assert_eq!(group.children().len(), 2);
        assert_eq!(group.children()[0].id, a_id, "inserted before the anchor");
        assert_eq!(group.children()[1].id, child_id);
        assert_eq!(group.children()[0].number, "2", "payload is preserved");

        let moved = list.find_cue(a_id).unwrap();
        let nested = moved.children();
        assert_eq!(nested.len(), 1);
        assert_eq!(nested[0].id, nested_group_id);
        assert_eq!(nested[0].children()[0].id, nested_wait_id);
        assert!(list.cues.iter().all(|cue| cue.id != a_id), "removed from root");

        // A drop on a group row (no anchor) appends to that group.
        let (mut list, group_id, child_id, a_id, _b) = move_fixture();
        assert_eq!(list.move_cues(&[a_id], Some(group_id), None), Ok(1));
        let group = list.find_cue(group_id).unwrap();
        assert_eq!(group.children().len(), 2);
        assert_eq!(group.children()[1].id, a_id);
        assert_eq!(group.children()[0].id, child_id);
    }

    #[test]
    fn move_cues_moves_out_of_a_group_to_the_root() {
        let (mut list, group_id, child_id, a_id, b_id) = move_fixture();
        assert_eq!(list.move_cues(&[child_id], None, Some(a_id)), Ok(1));
        assert_eq!(root_ids(&list), vec![group_id, child_id, a_id, b_id]);
        assert!(list.find_cue(group_id).unwrap().children().is_empty());

        // Appending to the root end.
        assert_eq!(list.move_cues(&[group_id], None, None), Ok(1));
        assert_eq!(root_ids(&list), vec![child_id, a_id, b_id, group_id]);
    }

    #[test]
    fn move_cues_rejects_moving_a_cue_into_itself_or_a_descendant() {
        let mut list = CueList::new("Main");
        let mut group = Cue::group("1", "group", GroupMode::Timeline);
        let inner = Cue::group("1.1", "inner", GroupMode::Timeline);
        let inner_id = inner.id;
        group.children_mut().unwrap().push(inner);
        let group_id = group.id;
        let a = Cue::wait("2", "a", 1.0);
        let a_id = a.id;
        list.cues = vec![group, a];
        let before = root_ids(&list);

        assert_eq!(
            list.move_cues(&[group_id], Some(group_id), None),
            Err(CueMoveError::IntoItself(group_id))
        );
        assert_eq!(
            list.move_cues(&[group_id], Some(inner_id), None),
            Err(CueMoveError::IntoDescendant(group_id, inner_id))
        );
        // A rejected move leaves the list exactly as it was.
        assert_eq!(root_ids(&list), before);
        assert_eq!(list.find_cue(inner_id).unwrap().name, "inner");

        assert_eq!(
            list.move_cues(&[a_id], Some(a_id), None),
            Err(CueMoveError::ParentIsNotGroup(a_id))
        );
        let unknown_parent = CueId::new();
        assert_eq!(
            list.move_cues(&[a_id], Some(unknown_parent), None),
            Err(CueMoveError::UnknownParent(unknown_parent))
        );
    }

    #[test]
    fn move_cues_rejects_an_anchor_that_is_not_a_child_of_the_destination() {
        let (mut list, group_id, child_id, a_id, _b) = move_fixture();
        let before = root_ids(&list);

        // `child` is inside the group, so it cannot anchor a root insertion.
        assert_eq!(
            list.move_cues(&[a_id], None, Some(child_id)),
            Err(CueMoveError::InvalidBefore(child_id))
        );
        // `a` is a root cue, so it cannot anchor an insertion inside the group.
        assert_eq!(
            list.move_cues(&[child_id], Some(group_id), Some(a_id)),
            Err(CueMoveError::InvalidBefore(a_id))
        );
        assert_eq!(root_ids(&list), before);

        let unknown = CueId::new();
        assert_eq!(
            list.move_cues(&[unknown], None, None),
            Err(CueMoveError::UnknownCue(unknown))
        );
    }

    #[test]
    fn move_cues_moves_a_batch_as_one_block_in_caller_order() {
        let (mut list, group_id, child_id, a_id, b_id) = move_fixture();

        // Duplicates are collapsed and nested cues travel with their moved ancestor.
        assert_eq!(
            list.move_cues(&[b_id, group_id, a_id, b_id, child_id], None, None),
            Ok(3)
        );
        assert_eq!(root_ids(&list), vec![b_id, group_id, a_id]);
        assert_eq!(list.find_cue(group_id).unwrap().children()[0].id, child_id);
    }
}
