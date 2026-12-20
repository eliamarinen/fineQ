//! Cue-list conductor: playhead, cue state machine, timing, groups, panic, and undo/redo.
//!
//! The engine is UI-agnostic and driven by [`Engine::tick`] with a delta time in seconds.

use fineq_audio::{AudioBackend, AudioCommand, StubAudioBackend};
use fineq_io::{InboundTriggerEvent, IoTransport, OutboundControl, StubIoTransport};
use fineq_model::{
    ContinueMode, ControlAction, Cue, CueId, CuePayload, FadeCurve, FadeCurveSpec, GroupMode,
    SecondTriggerAction, Show, resolve_media_path,
};
use std::cell::Cell;
use std::collections::{HashMap, HashSet};
use std::path::{Path, PathBuf};

const MAX_HISTORY: usize = 200;

/// QLab-style "Stop" second-trigger fades audio out before stopping; "Hard Stop" is immediate.
const STOP_FADE_SECS: f64 = 0.25;

/// How a cue was started. Operator/preview starts refuse broken cues; sequence continues keep
/// their timing even when the cue is broken or disarmed (QLab preserves the show's timing).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum StartMode {
    /// GO, hotkey/MIDI/OSC trigger, Start cue, cart.
    Operator,
    /// Auto-continue / auto-follow / Playlist advance.
    Sequence,
    /// Preview (V): normal outputs, no playhead, no continuation.
    Preview,
    /// Audition (⌥V): audition outputs, otherwise like Preview.
    Audition,
}

impl StartMode {
    fn preview(self) -> bool {
        matches!(self, StartMode::Preview | StartMode::Audition)
    }
}

/// Phase of a running cue.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Phase {
    PreWait,
    Action,
}

/// Live state of a triggered cue.
#[derive(Debug, Clone)]
pub struct RunningCue {
    pub cue_id: CueId,
    pub phase: Phase,
    /// Seconds elapsed in the current phase.
    pub elapsed: f64,
    pub paused: bool,
    /// Duration of the action phase, `None` when indefinite (e.g. audio until stopped).
    pub action_duration: Option<f64>,
    pub pre_wait: f64,
    post_wait: f64,
    continue_mode: ContinueMode,
    continued: bool,
    /// For group cues: children started by this group.
    children: Vec<CueId>,
    is_group: bool,
    is_audio: bool,
    playlist: std::collections::VecDeque<CueId>,
    /// Active child order for a Playlist group (after optional auto-shuffle).
    pub playlist_order: Vec<CueId>,
    repeat_order: Vec<CueId>,
    /// Playlist children still fading out after their successor started (crossfade overlap).
    pub fading_out: Vec<CueId>,
    /// Crossfade setup copied from the group at start; zero disables overlap.
    crossfade_secs: f64,
    crossfade_out_curve: FadeCurve,
    crossfade_in_curve: FadeCurve,
    /// True when this cue was started by audition/preview (uses the audition device).
    pub audition: bool,
    /// Load offset captured when the cue started while loaded.
    load_time: Option<f64>,
    execute: bool,
}

impl RunningCue {
    /// True when the cue is actually executing its action (armed and not broken).
    pub fn executes(&self) -> bool {
        self.execute
    }

    /// Progress `[0, 1]` of the current phase, `None` if indeterminate.
    pub fn progress(&self) -> Option<f64> {
        let total = match self.phase {
            Phase::PreWait => Some(self.pre_wait),
            Phase::Action => self.action_duration,
        }?;
        if total <= 0.0 {
            return Some(1.0);
        }
        Some((self.elapsed / total).clamp(0.0, 1.0))
    }
}

#[derive(Clone, Copy)]
struct DirtyCache {
    revision: u64,
    baseline_epoch: u64,
    dirty: bool,
}

pub struct Engine {
    pub show: Show,
    /// Last persisted/opened/new show used for dirty checks. Runtime state (bundle path,
    /// playhead, overrides, running cues) is not part of this baseline.
    saved_show: Show,
    baseline_epoch: u64,
    /// Cached `show != saved_show`, invalidated by model revisions and baseline updates so
    /// 10 Hz live-state polling stays cheap.
    dirty_cache: Cell<DirtyCache>,
    pub playhead: Option<CueId>,
    running: Vec<RunningCue>,
    audio: Box<dyn AudioBackend>,
    io: Box<dyn IoTransport>,
    undo: Vec<Show>,
    redo: Vec<Show>,
    panic_remaining: Option<f64>,
    dispatch: Vec<CueId>,
    pub arm_overrides: HashMap<CueId, bool>,
    pub target_overrides: HashMap<CueId, CueId>,
    load_times: HashMap<CueId, f64>,
    /// Cues the frontend reports as broken (missing media/target/patch/device/licence).
    /// Broken cues keep their sequence timing but never execute an action, and GO skips them.
    blocked: HashSet<CueId>,
    /// Seconds of engine time since construction, used for double-GO protection.
    clock: f64,
    last_go: Option<f64>,
    /// False until the GO key is released when "require key up before re-arming GO" is on.
    go_armed: bool,
    /// Children already picked by each Start Random group (QLab's round-robin memory).
    random_history: HashMap<CueId, Vec<CueId>>,
    /// Shuffled Playlist order per group. Generated once so snapshots and restarts show the
    /// same order instead of re-randomizing on every tick or reload.
    shuffle_orders: HashMap<CueId, Vec<CueId>>,
    rng_state: u64,
    /// Monotonic counter bumped on every model mutation (used by autosave/snapshot caches).
    revision: u64,
}

impl Engine {
    pub fn new(show: Show) -> Self {
        Self::with_backends(
            show,
            Box::new(StubAudioBackend::new(2)),
            Box::new(StubIoTransport::default()),
        )
    }

    pub fn with_backends(show: Show, audio: Box<dyn AudioBackend>, io: Box<dyn IoTransport>) -> Self {
        let saved_show = show.clone();
        let mut engine = Self {
            show,
            saved_show,
            baseline_epoch: 0,
            dirty_cache: Cell::new(DirtyCache {
                revision: 0,
                baseline_epoch: 0,
                dirty: false,
            }),
            playhead: None,
            running: Vec::new(),
            audio,
            io,
            undo: Vec::new(),
            redo: Vec::new(),
            panic_remaining: None,
            dispatch: Vec::new(),
            arm_overrides: HashMap::new(),
            target_overrides: HashMap::new(),
            load_times: HashMap::new(),
            blocked: HashSet::new(),
            clock: 0.0,
            last_go: None,
            go_armed: true,
            random_history: HashMap::new(),
            shuffle_orders: HashMap::new(),
            rng_state: 0x2545_F491_4F6C_DD1D,
            revision: 0,
        };
        engine.reset_playhead();
        engine
    }

    // ---- Show editing & history -------------------------------------------------------

    /// Applies an edit to the show, recording an undo snapshot.
    pub fn edit<R>(&mut self, f: impl FnOnce(&mut Show) -> R) -> R {
        self.undo.push(self.show.clone());
        if self.undo.len() > MAX_HISTORY {
            self.undo.remove(0);
        }
        self.redo.clear();
        let previous = self.playhead;
        let anchor = previous.and_then(|id| self.flat_index(id));
        let r = f(&mut self.show);
        self.revision = self.revision.wrapping_add(1);
        self.fix_playhead_near(previous, anchor);
        r
    }

    /// Monotonic model revision. Changes only when show data changes (not on ticks).
    pub fn revision(&self) -> u64 {
        self.revision
    }

    /// True when show data differs from the last saved, opened or new baseline.
    pub fn is_dirty(&self) -> bool {
        let cached = self.dirty_cache.get();
        if cached.revision == self.revision && cached.baseline_epoch == self.baseline_epoch {
            return cached.dirty;
        }
        let dirty = self.show != self.saved_show;
        self.dirty_cache.set(DirtyCache {
            revision: self.revision,
            baseline_epoch: self.baseline_epoch,
            dirty,
        });
        dirty
    }

    /// Records the live show as persisted (open or new).
    pub fn mark_saved(&mut self) {
        self.saved_show = self.show.clone();
        self.baseline_epoch = self.baseline_epoch.wrapping_add(1);
        self.dirty_cache.set(DirtyCache {
            revision: self.revision,
            baseline_epoch: self.baseline_epoch,
            dirty: false,
        });
    }

    /// Records an explicit persisted document as the baseline when an edit raced a save.
    pub fn mark_saved_as(&mut self, before: &Show, show: Show) {
        let paths = Self::saved_media_paths(before, &show);
        Self::rebase_media(&mut self.show, show.bundle_dir.as_deref(), &paths);
        self.rebase_history(show.bundle_dir.as_deref(), &paths);
        self.saved_show = show;
        self.baseline_epoch = self.baseline_epoch.wrapping_add(1);
    }

    /// Adopts the normalized persisted document after a save at the current revision.
    pub fn adopt_saved(&mut self, show: Show) {
        let paths = Self::saved_media_paths(&self.show, &show);
        self.rebase_history(show.bundle_dir.as_deref(), &paths);
        self.saved_show = show.clone();
        self.show = show;
        self.baseline_epoch = self.baseline_epoch.wrapping_add(1);
        self.dirty_cache.set(DirtyCache {
            revision: self.revision,
            baseline_epoch: self.baseline_epoch,
            dirty: false,
        });
    }

    fn saved_media_paths(before: &Show, after: &Show) -> HashMap<PathBuf, PathBuf> {
        let mut paths = HashMap::new();
        for (old_list, saved_list) in before.cue_lists.iter().zip(&after.cue_lists) {
            for (old, saved) in old_list.flatten_all().into_iter().zip(saved_list.flatten_all()) {
                if let (CuePayload::Audio(old_audio), CuePayload::Audio(saved_audio)) =
                    (&old.cue.payload, &saved.cue.payload)
                    && let (Some(old_path), Some(saved_path)) =
                        (&old_audio.file_path, &saved_audio.file_path)
                    && (old_path != saved_path || before.bundle_dir != after.bundle_dir)
                {
                    paths.insert(before.resolve_media_path(old_path), saved_path.clone());
                }
            }
        }
        paths
    }

    fn rebase_history(&mut self, dir: Option<&Path>, paths: &HashMap<PathBuf, PathBuf>) {
        for show in self.undo.iter_mut().chain(&mut self.redo) {
            Self::rebase_media(show, dir, paths);
        }
    }

    fn rebase_media(show: &mut Show, dir: Option<&Path>, paths: &HashMap<PathBuf, PathBuf>) {
        let previous = show.bundle_dir.as_deref();
        if previous == dir && paths.is_empty() {
            return;
        }
        for list in &mut show.cue_lists {
            Self::rebase_cue_media(&mut list.cues, previous, dir, paths);
        }
        show.bundle_dir = dir.map(Path::to_path_buf);
    }

    fn rebase_cue_media(
        cues: &mut [Cue],
        previous: Option<&Path>,
        dir: Option<&Path>,
        paths: &HashMap<PathBuf, PathBuf>,
    ) {
        for cue in cues {
            match &mut cue.payload {
                CuePayload::Audio(audio) => {
                    if let Some(path) = &mut audio.file_path {
                        let source = resolve_media_path(previous, path);
                        if let Some(saved) = paths.get(&source) {
                            *path = saved.clone();
                        } else if previous != dir {
                            *path = source;
                        }
                    }
                }
                CuePayload::Group(group) => {
                    Self::rebase_cue_media(&mut group.children, previous, dir, paths);
                }
                _ => {}
            }
        }
    }

    pub fn can_undo(&self) -> bool {
        !self.undo.is_empty()
    }

    pub fn cue_was_renumbered(&self, id: CueId, number: &str) -> bool {
        self.undo.iter().any(|show| {
            show.primary_cue_list()
                .and_then(|list| list.find_cue(id))
                .is_some_and(|cue| cue.number != number)
        })
    }

    pub fn can_redo(&self) -> bool {
        !self.redo.is_empty()
    }

    pub fn undo(&mut self) -> bool {
        let Some(prev) = self.undo.pop() else {
            return false;
        };
        let previous = self.playhead;
        let anchor = previous.and_then(|id| self.flat_index(id));
        self.redo.push(std::mem::replace(&mut self.show, prev));
        self.revision = self.revision.wrapping_add(1);
        self.fix_playhead_near(previous, anchor);
        true
    }

    pub fn redo(&mut self) -> bool {
        let Some(next) = self.redo.pop() else {
            return false;
        };
        let previous = self.playhead;
        let anchor = previous.and_then(|id| self.flat_index(id));
        self.undo.push(std::mem::replace(&mut self.show, next));
        self.revision = self.revision.wrapping_add(1);
        self.fix_playhead_near(previous, anchor);
        true
    }

    /// Replaces the whole show (e.g. after opening a file), clearing history and playback.
    pub fn replace_show(&mut self, show: Show) {
        self.hard_stop();
        self.arm_overrides.clear();
        self.target_overrides.clear();
        self.random_history.clear();
        self.shuffle_orders.clear();
        self.blocked.clear();
        self.last_go = None;
        self.go_armed = true;
        self.show = show;
        self.mark_saved();
        self.undo.clear();
        self.redo.clear();
        self.revision = self.revision.wrapping_add(1);
        self.reset_playhead();
    }

    /// Replaces the set of cues the frontend considers broken. The frontend recomputes it
    /// whenever the show, media or devices change.
    pub fn set_blocked(&mut self, blocked: HashSet<CueId>) {
        self.blocked = blocked;
    }

    /// True when the cue is broken (per the frontend's derived readiness state).
    pub fn is_blocked(&self, id: CueId) -> bool {
        self.blocked.contains(&id)
    }

    // ---- Playhead ---------------------------------------------------------------------

    fn root_ids(&self) -> Vec<CueId> {
        self.show
            .primary_cue_list()
            .map(|cl| cl.cues.iter().map(|c| c.id).collect())
            .unwrap_or_default()
    }

    fn reset_playhead(&mut self) {
        self.playhead = self.root_ids().first().copied();
    }

    fn flat_index(&self, id: CueId) -> Option<usize> {
        self.show
            .primary_cue_list()?
            .flatten_all()
            .iter()
            .position(|entry| entry.cue.id == id)
    }

    /// Repairs playback/playhead state after a model change.
    ///
    /// When the previous standby cue disappeared, move to a nearby cue using the old flat
    /// index instead of always jumping to cue 1. `previous` is preferred when it still exists
    /// (undo/redo can restore the cue the playhead was on).
    fn fix_playhead_near(&mut self, previous: Option<CueId>, previous_index: Option<usize>) {
        let removed: Vec<_> = self
            .running
            .iter()
            .map(|r| r.cue_id)
            .filter(|&id| self.cue(id).is_none())
            .collect();
        for id in removed {
            self.stop_cue(id);
        }
        if self.playhead.is_none() {
            return;
        }
        if self.playhead.is_some_and(|id| self.cue(id).is_some()) {
            return;
        }
        if let Some(prev) = previous
            && self.cue(prev).is_some()
        {
            self.playhead = Some(prev);
            return;
        }
        if let Some(list) = self.show.primary_cue_list() {
            let flat = list.flatten_all();
            if !flat.is_empty() {
                let index = previous_index.unwrap_or(0).min(flat.len() - 1);
                self.playhead = Some(flat[index].cue.id);
                return;
            }
        }
        self.reset_playhead();
    }

    pub fn set_playhead(&mut self, id: Option<CueId>) {
        match id {
            // An explicit clear is honored.
            None => self.playhead = None,
            // A stale/unparsable ID must not clear the current standby.
            Some(i) if self.cue(i).is_some() => self.playhead = Some(i),
            Some(_) => {}
        }
        self.auto_load_standby();
    }

    /// Playhead after `id`, at the same nesting level; `None` at the end of the list.
    fn next_sibling(&self, id: CueId) -> Option<CueId> {
        let list = self.show.primary_cue_list()?;
        let (parent, idx) = list.locate(id)?;
        let siblings: &[Cue] = match parent {
            Some(p) => list.find_cue(p)?.children(),
            None => &list.cues,
        };
        siblings.get(idx + 1).map(|c| c.id)
    }

    /// Previous cue at the same nesting level (QLab's Move Playhead Up).
    fn prev_sibling(&self, id: CueId) -> Option<CueId> {
        let list = self.show.primary_cue_list()?;
        let (parent, idx) = list.locate(id)?;
        let siblings: &[Cue] = match parent {
            Some(p) => list.find_cue(p)?.children(),
            None => &list.cues,
        };
        idx.checked_sub(1).and_then(|i| siblings.get(i)).map(|c| c.id)
    }

    pub fn cue(&self, id: CueId) -> Option<&Cue> {
        self.show.primary_cue_list()?.find_cue(id)
    }

    fn following(&self, mut id: CueId) -> Option<CueId> {
        loop {
            if let Some(next) = self.next_sibling(id) {
                return Some(next);
            }
            id = self.show.primary_cue_list()?.locate(id)?.0?;
        }
    }

    pub fn playhead_next(&mut self) {
        if let Some(n) = self.playhead.and_then(|p| self.next_sibling(p)) {
            self.playhead = Some(n);
            self.auto_load_standby();
        }
    }

    pub fn playhead_prev(&mut self) {
        if let Some(cur) = self.playhead
            && let Some(prev) = self.prev_sibling(cur)
        {
            self.playhead = Some(prev);
            self.auto_load_standby();
        }
    }

    /// Moves the playhead to the cue after the current cue's whole sequence (`=` in QLab).
    pub fn playhead_next_sequence(&mut self) {
        let Some(current) = self.playhead else { return };
        let mut last = current;
        let mut hops = 0;
        while self
            .cue(last)
            .is_some_and(|cue| cue.continue_mode != ContinueMode::DoNotContinue)
            && let Some(next) = self.next_sibling(last)
            && hops < 1024
        {
            last = next;
            hops += 1;
        }
        if let Some(next) = self.following(last) {
            self.playhead = Some(next);
            self.auto_load_standby();
        }
    }

    /// Moves the playhead to the start of the previous sequence (`-` in QLab).
    pub fn playhead_prev_sequence(&mut self) {
        let Some(current) = self.playhead else { return };
        let Some(mut candidate) = self.prev_sibling(current) else {
            return;
        };
        let mut hops = 0;
        while let Some(prev) = self.prev_sibling(candidate)
            && self
                .cue(prev)
                .is_some_and(|cue| cue.continue_mode != ContinueMode::DoNotContinue)
            && hops < 1024
        {
            candidate = prev;
            hops += 1;
        }
        self.playhead = Some(candidate);
        self.auto_load_standby();
    }

    // ---- Transport --------------------------------------------------------------------

    /// GO: starts the standing-by cue (or its whole sequence) at trigger time and advances the
    /// playhead past the entire sequence. Broken cues are skipped without executing; GO with
    /// nothing standing by, or while double-GO protection is active, is a no-op.
    pub fn go(&mut self) {
        let _ = self.go_inner(false);
    }

    /// GO from the keyboard/GO button. Enforces the "require a key up before re-arming GO"
    /// setting in addition to the minimum-GO interval.
    pub fn key_go(&mut self) -> bool {
        self.go_inner(true)
    }

    /// The GO key (or GO button) was released; allow the next key press to fire.
    pub fn rearm_go(&mut self) {
        self.go_armed = true;
    }

    /// True while GO is suppressed by double-GO protection (UI draws a red GO border).
    pub fn go_blocked(&self) -> bool {
        if self.is_panicking() || self.playhead.is_none() {
            return true;
        }
        if self.show.settings.require_key_up_before_rearm && !self.go_armed {
            return true;
        }
        let min = self.show.settings.min_go_interval_secs.max(0.0);
        min > 0.0 && self.last_go.is_some_and(|at| self.clock - at < min)
    }

    fn go_inner(&mut self, from_key: bool) -> bool {
        if self.is_panicking() {
            return false;
        }
        if from_key
            && self.show.settings.require_key_up_before_rearm
            && !self.go_armed
        {
            return false;
        }
        let min = self.show.settings.min_go_interval_secs.max(0.0);
        if min > 0.0 && self.last_go.is_some_and(|at| self.clock - at < min) {
            return false;
        }
        let Some(mut id) = self.playhead else {
            return false;
        };

        // "Skip if disarmed" removes a cue from the sequence as though it did not exist.
        let mut hops = 0;
        while self.cue(id).is_some_and(|cue| self.is_skipped(cue)) && hops < 1024 {
            let Some(next) = self.following(id) else {
                self.playhead = None;
                return false;
            };
            id = next;
            self.playhead = Some(id);
            hops += 1;
        }
        if hops >= 1024 {
            return false;
        }

        // Move the playhead at trigger time, past the whole auto-continue/auto-follow chain.
        let mut last = id;
        if let Some(CuePayload::Group(g)) = self.cue(id).map(|cue| &cue.payload)
            && g.mode == GroupMode::StartFirstAndEnter
            && let Some(first) = g.children.first()
        {
            last = first.id;
        }
        let mut hops = 0;
        while self
            .cue(last)
            .is_some_and(|cue| cue.continue_mode != ContinueMode::DoNotContinue)
            && let Some(next) = self.next_sibling(last)
            && hops < 1024
        {
            last = next;
            hops += 1;
        }
        self.playhead = self.following(last);

        self.last_go = Some(self.clock);
        // Only a GO fired from the key/button disarms the key-up gate; mouse, OSC and MIDI GO
        // cannot be "released", so they leave the gate open.
        self.go_armed = if from_key {
            !self.show.settings.require_key_up_before_rearm
        } else {
            true
        };

        let blocked = self.blocked.contains(&id);
        let consumed = self.running_state(id).is_some() && self.handle_second_trigger(id);
        if !consumed {
            // A broken cue is treated like a disarmed one: it never executes its action, but it
            // is still "started" so its pre-wait/post-wait/continue timing is preserved.
            self.dispatch_cue(
                id,
                if blocked {
                    StartMode::Sequence
                } else {
                    StartMode::Operator
                },
            );
        }
        self.auto_load_standby();
        !blocked
    }

    /// Panic: non-audio cues stop immediately; audio voices (including those inside groups)
    /// fade out over `panic_duration_secs`. A second panic hard-stops immediately.
    pub fn panic(&mut self) {
        if self.panic_remaining.is_some() {
            self.hard_stop();
            return;
        }
        if self.running.is_empty() {
            return;
        }
        let duration = self.show.settings.panic_duration_secs.max(0.0);
        let running_ids: Vec<CueId> = self.running.iter().map(|r| r.cue_id).collect();
        let mut fading: Vec<CueId> = Vec::new();
        for id in running_ids {
            let audios: Vec<CueId> = self
                .audio_descendants(id)
                .into_iter()
                .filter(|audio| self.running_state(*audio).is_some_and(|rc| rc.execute))
                .collect();
            if audios.is_empty() {
                self.stop_cue(id);
            } else {
                fading.extend(audios);
            }
        }
        fading.sort();
        fading.dedup();
        for id in &fading {
            self.send_fade_to(*id, *id, false, -60.0, duration, FadeCurve::SCurve, true, None, None);
        }
        if self.running.is_empty() {
            return;
        }
        self.panic_remaining = Some(duration);
    }

    /// Panic a single cue (`S` in QLab): fade its audio out, stop the rest, including
    /// non-audio descendants of a selected group.
    pub fn panic_cue(&mut self, id: CueId) {
        let duration = self.show.settings.panic_duration_secs.max(0.0);
        let mut descendants = Vec::new();
        self.all_descendants(id, &mut descendants);
        let mut fading: Vec<CueId> = Vec::new();
        for descendant in descendants {
            if self.running_state(descendant).is_none() {
                continue;
            }
            let audios: Vec<CueId> = self
                .audio_descendants(descendant)
                .into_iter()
                .filter(|audio| self.running_state(*audio).is_some_and(|rc| rc.execute))
                .collect();
            if audios.is_empty() {
                self.stop_cue(descendant);
            } else {
                fading.extend(audios);
            }
        }
        let own_audio: Vec<CueId> = self
            .audio_descendants(id)
            .into_iter()
            .filter(|audio| self.running_state(*audio).is_some_and(|rc| rc.execute))
            .collect();
        fading.extend(own_audio);
        fading.sort();
        fading.dedup();
        if fading.is_empty() {
            self.stop_cue(id);
            return;
        }
        for audio in fading {
            self.send_fade_to(id, audio, false, -60.0, duration, FadeCurve::SCurve, true, None, None);
        }
    }

    /// Every cue inside `id` (excluding `id` itself), in model order.
    fn all_descendants(&self, id: CueId, out: &mut Vec<CueId>) {
        let Some(cue) = self.cue(id) else { return };
        for child in cue.children() {
            out.push(child.id);
            self.all_descendants(child.id, out);
        }
    }

    pub fn hard_stop(&mut self) {
        let _ = self.audio.send(AudioCommand::HardStopAll);
        self.running.clear();
        self.load_times.clear();
        self.panic_remaining = None;
    }

    /// Workspace-level "Stop All": an immediate hard stop (no panic fade).
    pub fn stop_all(&mut self) {
        self.hard_stop();
    }

    /// Pause/resume one running cue. Both are explicit, guarded commands: a stale or stopped
    /// cue id is a no-op instead of silently toggling the wrong state.
    pub fn pause_cue(&mut self, id: CueId) {
        if self.running_state(id).is_some_and(|rc| !rc.paused) {
            self.toggle_pause(id);
        }
    }

    pub fn resume_cue(&mut self, id: CueId) {
        if self.running_state(id).is_some_and(|rc| rc.paused) {
            self.toggle_pause(id);
        }
    }

    /// Pause All (`[`): pauses every running cue, including group descendants.
    pub fn pause_all(&mut self) {
        let ids: Vec<CueId> = self
            .running
            .iter()
            .filter(|rc| !rc.paused)
            .map(|rc| rc.cue_id)
            .collect();
        for id in ids {
            self.pause_cue(id);
        }
    }

    /// Resume All (`]`): resumes every paused cue and its descendants.
    pub fn resume_all(&mut self) {
        let ids: Vec<CueId> = self
            .running
            .iter()
            .filter(|rc| rc.paused)
            .map(|rc| rc.cue_id)
            .collect();
        for id in ids {
            self.resume_cue(id);
        }
    }

    pub fn is_panicking(&self) -> bool {
        self.panic_remaining.is_some()
    }

    pub fn handle_inbound(&mut self, ev: InboundTriggerEvent) {
        match ev {
            InboundTriggerEvent::Go => self.go(),
            InboundTriggerEvent::Panic => self.panic(),
            InboundTriggerEvent::StopAll => self.hard_stop(),
            InboundTriggerEvent::PauseAll => self.pause_all(),
            InboundTriggerEvent::ResumeAll => self.resume_all(),
            InboundTriggerEvent::ResetAll => self.reset_all(),
            InboundTriggerEvent::StartCueByNumber(n) => {
                if let Some(id) = self.find_number(&n) {
                    self.start_cue(id);
                }
            }
            InboundTriggerEvent::StopCueByNumber(n) => {
                if let Some(id) = self.find_number(&n) {
                    self.stop_cue(id);
                }
            }
            InboundTriggerEvent::PlayheadNext => self.playhead_next(),
            InboundTriggerEvent::PlayheadPrev => self.playhead_prev(),
        }
    }

    /// Handles one decoded OSC address: standard remote-control commands first, then a per-cue
    /// custom OSC trigger. Returns `true` when the message did something.
    pub fn handle_osc_address(&mut self, address: &str) -> bool {
        let message = fineq_io::proto::OscMessage {
            address: address.to_owned(),
            args: Vec::new(),
        };
        if let Some(event) = fineq_io::proto::osc_to_trigger(&message) {
            self.handle_inbound(event);
            return true;
        }
        if let Some(id) = self.cue_for_osc_trigger(address) {
            self.start_cue(id);
            return true;
        }
        false
    }

    /// First armed cue whose custom OSC trigger matches `address`.
    fn cue_for_osc_trigger(&self, address: &str) -> Option<CueId> {
        self.show
            .primary_cue_list()?
            .flatten_all()
            .iter()
            .find(|entry| {
                self.armed_now(entry.cue)
                    && entry
                        .cue
                        .triggers
                        .osc_trigger
                        .as_deref()
                        .map(str::trim)
                        == Some(address)
            })
            .map(|entry| entry.cue.id)
    }

    fn find_number(&self, n: &str) -> Option<CueId> {
        // Ambiguous numbers resolve to None so a number-addressed trigger cannot fire the
        // wrong cue.
        self.show
            .primary_cue_list()?
            .find_unique_by_number(n)
            .map(|c| c.id)
    }

    // ---- Cue execution ----------------------------------------------------------------

    pub fn running(&self) -> &[RunningCue] {
        &self.running
    }

    pub fn running_state(&self, id: CueId) -> Option<&RunningCue> {
        self.running.iter().find(|r| r.cue_id == id)
    }

    pub fn active_voice_count(&self) -> usize {
        self.audio.active_voice_count()
    }

    /// Starts a cue on behalf of the operator (hotkey, MIDI/OSC trigger, Start cue, cart).
    /// If it is already running, the cue's second-trigger behavior is applied. A broken cue
    /// cannot be played and is a no-op.
    pub fn start_cue(&mut self, id: CueId) {
        if self.running_state(id).is_some() && self.handle_second_trigger(id) {
            return;
        }
        self.dispatch_cue(id, StartMode::Operator);
    }

    /// A trigger release (hotkey, MIDI note off) can perform the second-trigger action.
    pub fn release_cue(&mut self, id: CueId) {
        if self.running_state(id).is_some() && !self.handle_second_trigger(id) {
            self.dispatch_cue(id, StartMode::Operator);
        }
    }

    /// Handles a start signal received by an already-running cue. Returns `true` when the
    /// second trigger consumed the signal; `false` means the caller should restart the cue.
    fn handle_second_trigger(&mut self, id: CueId) -> bool {
        let Some(action) = self.cue(id).map(|cue| cue.second_trigger_action) else {
            return true;
        };
        match action {
            SecondTriggerAction::DoNothing => true,
            SecondTriggerAction::Panic => {
                self.panic_cue(id);
                true
            }
            SecondTriggerAction::Stop => {
                self.fade_stop_cue(id);
                true
            }
            SecondTriggerAction::HardStop => {
                self.stop_cue(id);
                true
            }
            SecondTriggerAction::HardStopAndRestart => {
                self.stop_cue(id);
                false
            }
            SecondTriggerAction::Devamp => {
                let _ = self.audio.send(AudioCommand::Devamp { cue_id: id });
                true
            }
            SecondTriggerAction::PlayNext => {
                self.playlist_step(id, 1);
                true
            }
            SecondTriggerAction::PlayPrevious => {
                self.playlist_step(id, -1);
                true
            }
        }
    }

    /// QLab's "Stop" second trigger: fade audio out briefly, then stop. Non-audio cues stop
    /// immediately. Distinct from `stop_cue` (a hard stop) so a click does not cut audio.
    fn fade_stop_cue(&mut self, id: CueId) {
        let audios: Vec<CueId> = self
            .audio_descendants(id)
            .into_iter()
            .filter(|audio| self.running_state(*audio).is_some())
            .collect();
        if audios.is_empty() {
            self.stop_cue(id);
            return;
        }
        for audio in audios {
            self.send_fade_to(id, audio, false, -60.0, STOP_FADE_SECS, FadeCurve::SCurve, true, None, None);
        }
    }

    /// Move a running Playlist group forward (`1`) or backward (`-1`) to another child.
    fn playlist_step(&mut self, group_id: CueId, direction: isize) {
        let Some(group) = self.cue(group_id).cloned() else {
            return;
        };
        let CuePayload::Group(g) = group.payload else {
            return;
        };
        if g.mode != GroupMode::Playlist || g.children.is_empty() {
            return;
        }
        let current = self
            .running_state(group_id)
            .and_then(|rc| rc.children.first().copied());
        let order: Vec<CueId> = self
            .running_state(group_id)
            .map(|rc| rc.playlist_order.clone())
            .filter(|order| !order.is_empty())
            .unwrap_or_else(|| g.children.iter().map(|c| c.id).collect());
        let current_idx = current.and_then(|id| order.iter().position(|child| *child == id));
        let target_idx = match (direction, current_idx, g.loop_playlist) {
            (_, None, _) if direction < 0 => Some(order.len() - 1),
            (_, None, _) => Some(0),
            (_, Some(idx), true) => {
                Some((idx as isize + direction).rem_euclid(order.len() as isize) as usize)
            }
            (_, Some(idx), false) if direction < 0 => idx.checked_sub(1),
            (_, Some(idx), false) => {
                let next = idx + 1;
                (next < order.len()).then_some(next)
            }
        };
        let Some(target_idx) = target_idx else {
            return;
        };
        if let Some(current) = current {
            self.stop_cue(current);
        }
        let target = order[target_idx];
        let remaining: Vec<CueId> = order.iter().skip(target_idx + 1).copied().collect();
        if let Some(rc) = self.running.iter_mut().find(|rc| rc.cue_id == group_id) {
            rc.children = vec![target];
            rc.playlist = remaining.into();
            rc.repeat_order = if g.loop_playlist { order } else { Vec::new() };
        }
        self.dispatch_cue(target, StartMode::Sequence);
    }

    /// Preview (V): starts the cue itself on normal outputs, skips its pre-wait, ignores its
    /// continue mode, never moves the playhead and is not a second trigger. Cues with no
    /// output (Wait/Memo) and broken cues do nothing, matching QLab.
    pub fn preview(&mut self, id: CueId) {
        self.preview_inner(id, StartMode::Preview);
    }

    /// Audition (⌥V): preview on the show's audition outputs.
    pub fn audition(&mut self, id: CueId) {
        self.preview_inner(id, StartMode::Audition);
    }

    fn preview_inner(&mut self, id: CueId, mode: StartMode) {
        if self.is_panicking() || self.running_state(id).is_some() {
            return;
        }
        let Some(cue) = self.cue(id) else {
            return;
        };
        if matches!(cue.payload, CuePayload::Wait(_) | CuePayload::Memo) {
            return;
        }
        self.dispatch_cue(id, mode);
    }

    fn dispatch_cue(&mut self, id: CueId, mode: StartMode) {
        if self.is_panicking() || self.dispatch.len() >= 48 || self.dispatch.contains(&id) {
            return;
        }
        if mode != StartMode::Sequence && self.blocked.contains(&id) {
            return;
        }
        self.dispatch.push(id);
        self.start_inner(id, mode);
        self.dispatch.pop();
    }

    fn start_inner(&mut self, id: CueId, mode: StartMode) {
        let Some(cue) = self.cue(id).cloned() else {
            return;
        };
        let execute = self.armed_now(&cue) && !self.blocked.contains(&id);
        self.stop_cue(id);
        // Starting a loaded cue consumes its load state; audio applies the loaded offset in
        // `begin_action`.
        let load_time = self.load_times.remove(&id);
        let preview = mode.preview();
        let parent_mode = self
            .show
            .primary_cue_list()
            .and_then(|l| l.locate(id))
            .and_then(|(p, _)| self.cue(p?))
            .and_then(|c| match &c.payload {
                CuePayload::Group(g) => Some(g.mode),
                _ => None,
            });
        let mut rc = RunningCue {
            cue_id: id,
            phase: Phase::PreWait,
            elapsed: 0.0,
            paused: false,
            action_duration: cue.action_duration_secs(),
            pre_wait: if preview { 0.0 } else { cue.pre_wait_secs.max(0.0) },
            post_wait: match &cue.payload {
                CuePayload::Wait(w) => w.duration_secs.max(0.0),
                _ => cue.post_wait_secs.max(0.0),
            },
            continue_mode: if preview
                || matches!(parent_mode, Some(GroupMode::Timeline | GroupMode::Playlist))
            {
                ContinueMode::DoNotContinue
            } else {
                cue.continue_mode
            },
            continued: false,
            children: Vec::new(),
            is_group: cue.is_group(),
            is_audio: matches!(cue.payload, CuePayload::Audio(_)),
            playlist: Default::default(),
            playlist_order: Vec::new(),
            repeat_order: vec![],
            fading_out: Vec::new(),
            crossfade_secs: match &cue.payload {
                CuePayload::Group(g) if g.mode == GroupMode::Playlist && g.crossfade => {
                    g.crossfade_secs.max(0.0)
                }
                _ => 0.0,
            },
            crossfade_out_curve: match &cue.payload {
                CuePayload::Group(g) => g.crossfade_fade_out_curve,
                _ => FadeCurve::SCurve,
            },
            crossfade_in_curve: match &cue.payload {
                CuePayload::Group(g) => g.crossfade_fade_in_curve,
                _ => FadeCurve::SCurve,
            },
            audition: mode == StartMode::Audition,
            load_time,
            execute,
        };
        if !execute {
            // A disarmed/broken cue never plays, but its pre-wait, post-wait and continue mode
            // still elapse. A Wait cue keeps its duration because elapsing is its only action.
            rc.is_audio = false;
            rc.is_group = false;
            if !matches!(cue.payload, CuePayload::Wait(_)) {
                rc.action_duration = Some(0.0);
            }
        }
        // Instant cues have a zero-length action; audio/group are open-ended.
        if rc.action_duration.is_none()
            && matches!(
                cue.payload,
                CuePayload::Control(_) | CuePayload::Network(_) | CuePayload::Midi(_) | CuePayload::Memo
            )
        {
            rc.action_duration = Some(0.0);
        }
        if rc.pre_wait <= 0.0 {
            rc.phase = Phase::Action;
            self.running.push(rc);
            if execute {
                self.begin_action(id);
            }
        } else {
            self.running.push(rc);
        }
    }

    pub fn stop_cue(&mut self, id: CueId) {
        let Some(pos) = self.running.iter().position(|r| r.cue_id == id) else {
            return;
        };
        let rc = self.running.remove(pos);
        let _ = self.audio.send(AudioCommand::StopCue { cue_id: id });
        for child in rc.children {
            self.stop_cue(child);
        }
        // Crossfaded-out children are still audible; stopping the group must reach them.
        for child in rc.fading_out {
            self.stop_cue(child);
        }
    }

    pub fn toggle_pause(&mut self, id: CueId) {
        let Some(rc) = self.running.iter_mut().find(|r| r.cue_id == id) else {
            return;
        };
        rc.paused = !rc.paused;
        let paused = rc.paused;
        let children = rc.children.clone();
        let fading = rc.fading_out.clone();
        let cmd = if rc.paused {
            AudioCommand::PauseCue { cue_id: id }
        } else {
            AudioCommand::ResumeCue { cue_id: id }
        };
        let _ = self.audio.send(cmd);
        for child in children.into_iter().chain(fading) {
            if self.running_state(child).is_some_and(|r| r.paused != paused) {
                self.toggle_pause(child);
            }
        }
    }

    // ---- Load / reset / temporary state ------------------------------------------------

    /// True when a Load cue has prepared this cue and it has not started since.
    pub fn is_loaded(&self, id: CueId) -> bool {
        self.load_times.contains_key(&id)
    }

    /// Cue ids currently marked as loaded (used by snapshots/tests).
    pub fn loaded_ids(&self) -> Vec<CueId> {
        self.load_times.keys().copied().collect()
    }

    /// "Skip if disarmed": the cue vanishes from the sequence instead of only muting its action.
    fn is_skipped(&self, cue: &Cue) -> bool {
        cue.skip_if_disarmed && !self.armed_now(cue)
    }

    fn auto_load_standby(&mut self) {
        let Some(id) = self.playhead else { return };
        let Some(cue) = self.cue(id) else { return };
        if cue.auto_load && !self.load_times.contains_key(&id) {
            self.load_cue(id, 0.0);
        }
    }

    /// Start offset for a cue loaded to `time` (negative = that many seconds before the end).
    fn loaded_start(data: &fineq_model::AudioCueData, time: f64) -> f64 {
        let rate = data.rate.max(0.01);
        if time >= 0.0 {
            (data.start_time_secs + time * rate).max(0.0)
        } else {
            let end = data.end_time_secs.unwrap_or(data.start_time_secs);
            (end + time * rate).max(data.start_time_secs)
        }
    }

    /// Prepares a cue (and any audio inside it) to start with minimal latency. Never starts
    /// it and never moves the playhead.
    pub fn load_cue(&mut self, id: CueId, time: f64) {
        let time = if time.is_finite() { time } else { 0.0 };
        let Some(cue) = self.cue(id).cloned() else {
            return;
        };
        let targets: Vec<CueId> = if matches!(cue.payload, CuePayload::Audio(_)) {
            vec![id]
        } else {
            self.audio_descendants(id)
        };
        if targets.is_empty() {
            self.load_times.insert(id, time);
            return;
        }
        for target in targets {
            // A broken audio cue cannot be preloaded: don't ask the audio engine for a missing
            // file, and don't show the cue as loaded.
            if self.blocked.contains(&target) {
                continue;
            }
            self.load_times.insert(target, time);
            let Some(CuePayload::Audio(mut data)) = self.cue(target).map(|c| c.payload.clone())
            else {
                continue;
            };
            data.start_time_secs = Self::loaded_start(&data, time);
            data.file_path = data.file_path.map(|path| self.show.resolve_media_path(&path));
            let patch = self.audio_patch(data.patch_id);
            let _ = self.audio.send(AudioCommand::LoadCue {
                cue_id: target,
                data,
                patch,
            });
        }
    }

    /// Stops a cue and reverts temporary state: load position, Arm/Disarm and Target overrides
    /// and (via stop) any live playback. Does not move the playhead.
    pub fn reset_cue(&mut self, id: CueId) {
        self.stop_cue(id);
        self.load_times.remove(&id);
        self.arm_overrides.remove(&id);
        self.target_overrides.remove(&id);
        let _ = self.audio.send(AudioCommand::StopCue { cue_id: id });
        for audio in self.audio_descendants(id) {
            self.load_times.remove(&audio);
        }
    }

    /// Workspace Reset All: hard-stop everything, drop all temporary state, rewind the playhead
    /// of every list to its first cue and load that first cue, as though the show just opened.
    pub fn reset_all(&mut self) {
        self.hard_stop();
        self.arm_overrides.clear();
        self.target_overrides.clear();
        self.random_history.clear();
        self.last_go = None;
        self.go_armed = true;
        self.playhead = self.root_ids().first().copied();
        if let Some(first) = self.playhead {
            self.load_cue(first, 0.0);
        }
    }

    /// Move the playhead to a cue so it stands by. Never starts anything.
    pub fn goto_cue(&mut self, id: CueId) {
        if self.cue(id).is_some() {
            self.playhead = Some(id);
            self.auto_load_standby();
        }
    }


    fn audio_patch(&self, id: Option<fineq_model::PatchId>) -> Option<fineq_model::AudioPatch> {
        let id = id.or_else(|| self.show.patches.default_audio_patch_id())?;
        self.show.patches.audio.iter().find(|p| p.id == id).cloned()
    }

    fn next_rand(&mut self) -> u64 {
        // xorshift64*
        let mut x = self.rng_state;
        x ^= x >> 12;
        x ^= x << 25;
        x ^= x >> 27;
        self.rng_state = x;
        x.wrapping_mul(0x2545_F491_4F6C_DD1D)
    }

    fn armed_now(&self, cue: &Cue) -> bool {
        self.arm_overrides.get(&cue.id).copied().unwrap_or(cue.armed)
    }

    /// QLab's Start Random is round-robin: pick an armed child that is not already
    /// running, and don't repeat a child until every armed child has started once.
    fn random_child(&mut self, group_id: CueId, group: &fineq_model::GroupCueData) -> Option<CueId> {
        let active: Vec<CueId> = self.running.iter().map(|rc| rc.cue_id).collect();
        let eligible: Vec<CueId> = group
            .children
            .iter()
            .filter(|child| self.armed_now(child) && !active.contains(&child.id))
            .map(|child| child.id)
            .collect();
        if eligible.is_empty() {
            return None;
        }
        let mut history = self.random_history.get(&group_id).cloned().unwrap_or_default();
        history.retain(|id| eligible.contains(id));
        let mut candidates: Vec<CueId> = eligible
            .iter()
            .copied()
            .filter(|id| !history.contains(id))
            .collect();
        if candidates.is_empty() {
            history.clear();
            candidates = eligible;
        }
        let chosen = candidates[(self.next_rand() as usize) % candidates.len()];
        history.push(chosen);
        self.random_history.insert(group_id, history);
        Some(chosen)
    }

    /// Executes the action of a cue whose pre-wait has completed.
    fn begin_action(&mut self, id: CueId) {
        let Some(cue) = self.cue(id).cloned() else {
            return;
        };
        let load_time = self.running_state(id).and_then(|rc| rc.load_time);
        match cue.payload {
            CuePayload::Audio(mut data) => {
                let time = load_time.unwrap_or(0.0);
                data.start_time_secs = Self::loaded_start(&data, time);
                data.file_path = data
                    .file_path
                    .map(|path| self.show.resolve_media_path(&path));
                let patch = self.audio_patch(data.patch_id);
                let audition = self.running_state(id).is_some_and(|rc| rc.audition);
                let audition_device = if audition {
                    self.show.settings.audition_device_uid.clone()
                } else {
                    None
                };
                let _ = self.audio.send(AudioCommand::StartCue {
                    cue_id: id,
                    data,
                    patch,
                    audition_device,
                });
            }
            CuePayload::Fade(f) => {
                if let Some(target) = self.target_overrides.get(&id).copied().or(f.target_cue_id) {
                    self.send_fade(id, target, &f);
                }
            }
            CuePayload::Group(g) => {
                let order: Vec<CueId> = if g.mode == GroupMode::Playlist && g.shuffle {
                    match self.shuffle_orders.get(&id) {
                        Some(order) => order.clone(),
                        None => {
                            let mut ids: Vec<CueId> = g.children.iter().map(|c| c.id).collect();
                            for i in (1..ids.len()).rev() {
                                let j = self.next_rand() as usize % (i + 1);
                                ids.swap(i, j);
                            }
                            self.shuffle_orders.insert(id, ids.clone());
                            ids
                        }
                    }
                } else {
                    g.children.iter().map(|c| c.id).collect()
                };
                // "Skip if disarmed" removes a child from the group's timeline entirely.
                let order: Vec<CueId> = order
                    .into_iter()
                    .filter(|id| !self.cue(*id).is_some_and(|cue| self.is_skipped(cue)))
                    .collect();
                let to_start: Vec<CueId> = match g.mode {
                    GroupMode::Timeline => order.clone(),
                    GroupMode::StartFirstAndEnter | GroupMode::StartFirstAndGoToNext => {
                        order.first().copied().into_iter().collect()
                    }
                    GroupMode::Playlist => order.first().copied().into_iter().collect(),
                    GroupMode::Random => self
                        .random_child(id, &g)
                        .into_iter()
                        .collect::<Vec<CueId>>(),
                };
                if let Some(rc) = self.running.iter_mut().find(|r| r.cue_id == id) {
                    rc.children = to_start.clone();
                    if g.mode == GroupMode::Playlist {
                        rc.playlist_order = order.clone();
                        rc.playlist.extend(order.iter().skip(1).copied());
                        // QLab loops the playlist until stopped, regardless of child durations.
                        if g.loop_playlist {
                            rc.repeat_order = order;
                        }
                    }
                }
                for child in to_start {
                    self.dispatch_cue(child, StartMode::Sequence);
                }
            }
            CuePayload::Control(c) => {
                if let Some(target) = self.target_overrides.get(&id).copied().or(c.target_cue_id)
                    && self.cue(target).is_some()
                    && target != id
                {
                    match c.action {
                        ControlAction::Start if self.running_state(target).is_some_and(|r| r.paused) => {
                            self.toggle_pause(target);
                        }
                        ControlAction::Start => self.start_cue(target),
                        ControlAction::Stop => self.stop_cue(target),
                        ControlAction::Pause => {
                            if self.running_state(target).is_some_and(|r| !r.paused) {
                                self.toggle_pause(target);
                            }
                        }
                        ControlAction::Load => self.load_cue(target, c.load_time),
                        ControlAction::Reset => self.reset_cue(target),
                        ControlAction::GoTo => self.goto_cue(target),
                        ControlAction::Arm | ControlAction::Disarm => {
                            self.arm_overrides.insert(target, c.action == ControlAction::Arm);
                        }
                        ControlAction::Target => {
                            if let Some(new_id) = self.find_number(&c.assigned_number)
                                && target != new_id
                                && !matches!(
                                    self.cue(new_id).map(|t| &t.payload),
                                    Some(CuePayload::Fade(_)) | None
                                )
                                && matches!(
                                    self.cue(target).map(|t| &t.payload),
                                    Some(CuePayload::Control(_) | CuePayload::Fade(_))
                                )
                            {
                                self.target_overrides.insert(target, new_id);
                            }
                        }
                        ControlAction::Devamp => {
                            let _ = self.audio.send(AudioCommand::Devamp { cue_id: target });
                        }
                    }
                }
            }
            CuePayload::Network(data) => {
                let patch = data
                    .patch_id
                    .or_else(|| self.show.patches.default_network_patch_id())
                    .and_then(|pid| self.show.patches.network.iter().find(|p| p.id == pid).cloned());
                let _ = self.io.send(OutboundControl::SendOsc {
                    cue_id: id,
                    data,
                    patch,
                });
            }
            CuePayload::Midi(data) => {
                let patch = data
                    .patch_id
                    .or_else(|| self.show.patches.default_midi_patch_id())
                    .and_then(|pid| self.show.patches.midi.iter().find(|p| p.id == pid).cloned());
                let _ = self.io.send(OutboundControl::SendMidi {
                    cue_id: id,
                    data,
                    patch,
                });
            }
            CuePayload::Wait(_) | CuePayload::Memo => {}
        }
    }

    fn send_fade(&mut self, fade_id: CueId, target: CueId, f: &fineq_model::FadeCueData) {
        let Some(db) = f.target_master_db else {
            return;
        };
        let spec = f.curve_spec();
        for audio in self.audio_descendants(target) {
            self.send_fade_to(
                fade_id,
                audio,
                f.relative,
                db,
                f.duration_secs,
                f.curve,
                f.stop_target_when_done,
                None,
                Some(spec.clone()),
            );
        }
    }

    /// Sends one fade to one audio cue. `from_master_db` seeds a fade-in (crossfade) from a
    /// known gain instead of the voice's current level.
    #[allow(clippy::too_many_arguments)]
    fn send_fade_to(
        &mut self,
        fade_id: CueId,
        cue_id: CueId,
        relative: bool,
        target_master_db: f32,
        duration_secs: f64,
        curve: FadeCurve,
        stop_on_complete: bool,
        from_master_db: Option<f32>,
        spec: Option<FadeCurveSpec>,
    ) {
        let _ = self.audio.send(AudioCommand::FadeCue {
            fade_id,
            relative,
            cue_id,
            target_master_db,
            duration_secs: duration_secs.max(0.0),
            curve,
            stop_on_complete,
            from_master_db,
            spec,
        });
    }

    /// Audio cue IDs contained in `id` (inclusive), in model order.
    fn audio_descendants(&self, id: CueId) -> Vec<CueId> {
        let mut out = Vec::new();
        self.collect_audio(id, &mut out);
        out
    }

    fn collect_audio(&self, id: CueId, out: &mut Vec<CueId>) {
        let Some(cue) = self.cue(id) else {
            return;
        };
        if matches!(cue.payload, CuePayload::Audio(_)) {
            out.push(id);
        }
        for child in cue.children() {
            self.collect_audio(child.id, out);
        }
    }

    // ---- Playlist crossfade ------------------------------------------------------------

    /// Starts the next Playlist child early and crossfades when the current child is within the
    /// group's crossfade window. The outgoing child stays tracked in `fading_out` until its
    /// audio stops so Stop/Panic still reach it.
    fn try_crossfade(&mut self, group_id: CueId, current: CueId) {
        let (secs, out_curve, in_curve) = match self.running_state(group_id) {
            Some(rc) if rc.crossfade_secs > 0.0 => {
                (rc.crossfade_secs, rc.crossfade_out_curve, rc.crossfade_in_curve)
            }
            _ => return,
        };
        let remaining = match self.running_state(current) {
            Some(rc) if rc.phase == Phase::Action && !rc.paused => match rc.action_duration {
                Some(total) => (total - rc.elapsed).max(0.0),
                None => return,
            },
            _ => return,
        };
        if remaining > secs {
            return;
        }
        let next = {
            let Some(rc) = self.running.iter_mut().find(|r| r.cue_id == group_id) else {
                return;
            };
            if rc.children.first() != Some(&current) {
                return;
            }
            let Some(next) = rc.playlist.pop_front() else {
                return;
            };
            rc.children = vec![next];
            rc.fading_out.push(current);
            next
        };
        for audio in self.audio_descendants(current) {
            if self.running_state(audio).is_some() {
                self.send_fade_to(group_id, audio, false, -60.0, secs, out_curve, true, None, None);
            }
        }
        self.start_cue(next);
        let levels: Vec<(CueId, f32)> = self
            .audio_descendants(next)
            .into_iter()
            .filter_map(|audio| match &self.cue(audio)?.payload {
                CuePayload::Audio(data) => Some((audio, data.levels.master_db)),
                _ => None,
            })
            .collect();
        for (audio, db) in levels {
            if self.running_state(audio).is_some() {
                self.send_fade_to(group_id, audio, false, db, secs, in_curve, false, Some(-60.0), None);
            }
        }
    }

    /// Active shuffled Playlist orders, for snapshot display.
    pub fn shuffle_orders(&self) -> &HashMap<CueId, Vec<CueId>> {
        &self.shuffle_orders
    }

    // ---- Time -------------------------------------------------------------------------

    /// Advances the engine clock by `dt` seconds.
    pub fn tick(&mut self, dt: f64) {
        if dt.is_finite() && dt > 0.0 {
            self.clock += dt;
        }
        for ev in self.io.poll_inbound() {
            self.handle_inbound(ev);
        }

        if let Some(rem) = self.panic_remaining {
            let rem = rem - dt;
            if rem <= 0.0 {
                self.hard_stop();
            } else {
                self.panic_remaining = Some(rem);
            }
            return;
        }

        let mut to_begin: Vec<CueId> = Vec::new();
        let mut playlist_next = Vec::new();
        let mut to_continue: Vec<CueId> = Vec::new(); // cues whose *next* should fire
        let mut finished: Vec<CueId> = Vec::new();
        let mut crossfade_candidates: Vec<(CueId, CueId)> = Vec::new();
        let active_ids: Vec<CueId> = self.running.iter().map(|r| r.cue_id).collect();

        for rc in self.running.iter_mut() {
            if rc.paused {
                continue;
            }
            rc.elapsed += dt;
            match rc.phase {
                Phase::PreWait => {
                    if rc.elapsed >= rc.pre_wait {
                        rc.phase = Phase::Action;
                        rc.elapsed = 0.0;
                        if rc.execute {
                            to_begin.push(rc.cue_id);
                        }
                    }
                }
                Phase::Action => {
                    if rc.continue_mode == ContinueMode::AutoContinue
                        && !rc.continued
                        && rc.elapsed >= rc.post_wait
                    {
                        rc.continued = true;
                        to_continue.push(rc.cue_id);
                    }
                    let done = if rc.is_group {
                        // A faded-out child that is still audible keeps the group alive.
                        let idle = rc.children.iter().all(|c| !active_ids.contains(c))
                            && rc.fading_out.iter().all(|c| !active_ids.contains(c));
                        if idle && rc.playlist.is_empty() && !rc.repeat_order.is_empty() {
                            rc.playlist.extend(rc.repeat_order.iter().copied());
                        }
                        if idle && let Some(next) = rc.playlist.pop_front() {
                            rc.children = vec![next];
                            playlist_next.push(next);
                            continue;
                        }
                        if !idle && rc.crossfade_secs > 0.0 {
                            // Looping playlists crossfade into the first child again.
                            if rc.playlist.is_empty() && !rc.repeat_order.is_empty() {
                                rc.playlist.extend(rc.repeat_order.iter().copied());
                            }
                            if !rc.playlist.is_empty()
                                && let Some(current) = rc.children.first().copied()
                            {
                                crossfade_candidates.push((rc.cue_id, current));
                            }
                        }
                        idle
                    } else if rc.is_audio {
                        !self.audio.is_cue_playing(rc.cue_id)
                    } else if let Some(d) = rc.action_duration {
                        rc.elapsed >= d
                    } else {
                        false
                    };
                    if done && (rc.continue_mode != ContinueMode::AutoContinue || rc.continued) {
                        if rc.continue_mode == ContinueMode::AutoFollow && !rc.continued {
                            rc.continued = true;
                            to_continue.push(rc.cue_id);
                        }
                        finished.push(rc.cue_id);
                    }
                }
            }
        }

        for id in finished {
            self.running.retain(|r| r.cue_id != id);
            let is_audio = self
                .cue(id)
                .is_some_and(|c| matches!(c.payload, CuePayload::Audio(_)));
            if is_audio {
                let _ = self.audio.send(AudioCommand::StopCue { cue_id: id });
            }
        }
        for (group_id, current) in crossfade_candidates {
            self.try_crossfade(group_id, current);
        }
        // Forget children whose fade-out finished so Stop does not chase stale IDs.
        let active_now: HashSet<CueId> = self.running.iter().map(|r| r.cue_id).collect();
        for rc in self.running.iter_mut() {
            rc.fading_out.retain(|id| active_now.contains(id));
        }
        for id in to_begin {
            if self.running_state(id).is_some() {
                self.dispatch.push(id);
                self.begin_action(id);
                self.dispatch.pop();
            }
        }
        for id in playlist_next {
            self.dispatch_cue(id, StartMode::Sequence);
        }
        for id in to_continue {
            if let Some(next) = self.next_continue_target(id) {
                self.dispatch_cue(next, StartMode::Sequence);
            }
        }
    }

    /// Next cue in a continue chain, hopping over cues removed by "Skip if disarmed".
    fn next_continue_target(&self, id: CueId) -> Option<CueId> {
        let mut next = self.next_sibling(id)?;
        let mut hops = 0;
        while self.cue(next).is_some_and(|cue| self.is_skipped(cue)) && hops < 1024 {
            next = self.next_sibling(next)?;
            hops += 1;
        }
        Some(next)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use fineq_model::Cue;

    fn show_with(cues: Vec<Cue>) -> Show {
        let mut s = Show::new("t");
        s.cue_lists[0].cues = cues;
        s
    }

    #[test]
    fn go_advances_playhead_and_runs_wait() {
        let a = Cue::wait("1", "a", 1.0);
        let b = Cue::wait("2", "b", 1.0);
        let (aid, bid) = (a.id, b.id);
        let mut e = Engine::new(show_with(vec![a, b]));
        assert_eq!(e.playhead, Some(aid));
        e.go();
        assert_eq!(e.playhead, Some(bid));
        assert!(e.running_state(aid).is_some());
        e.tick(0.5);
        assert!(e.running_state(aid).is_some());
        e.tick(0.6);
        assert!(e.running_state(aid).is_none());
    }

    #[test]
    fn auto_follow_fires_next_after_finish() {
        let mut a = Cue::wait("1", "a", 1.0);
        a.continue_mode = ContinueMode::AutoFollow;
        let b = Cue::wait("2", "b", 5.0);
        let (aid, bid) = (a.id, b.id);
        let mut e = Engine::new(show_with(vec![a, b]));
        e.go();
        e.tick(0.9);
        assert!(e.running_state(bid).is_none());
        e.tick(0.2);
        assert!(e.running_state(aid).is_none());
        assert!(e.running_state(bid).is_some());
    }

    #[test]
    fn auto_continue_fires_next_immediately() {
        let mut a = Cue::fade("1", "a", None);
        a.continue_mode = ContinueMode::AutoContinue;
        let b = Cue::wait("2", "b", 5.0);
        let (aid, bid) = (a.id, b.id);
        let mut e = Engine::new(show_with(vec![a, b]));
        e.go();
        e.tick(0.01);
        assert!(e.running_state(aid).is_some());
        assert!(e.running_state(bid).is_some());
    }

    #[test]
    fn pre_wait_delays_action() {
        let mut a = Cue::wait("1", "a", 1.0);
        a.pre_wait_secs = 2.0;
        let aid = a.id;
        let mut e = Engine::new(show_with(vec![a]));
        e.go();
        assert_eq!(e.running_state(aid).unwrap().phase, Phase::PreWait);
        e.tick(2.1);
        assert_eq!(e.running_state(aid).unwrap().phase, Phase::Action);
    }

    #[test]
    fn timeline_group_runs_children_and_completes() {
        let mut g = Cue::group("1", "g", GroupMode::Timeline);
        let c1 = Cue::wait("1.1", "c1", 1.0);
        let c2 = Cue::wait("1.2", "c2", 2.0);
        let (gid, c1id, c2id) = (g.id, c1.id, c2.id);
        g.children_mut().unwrap().extend([c1, c2]);
        let mut e = Engine::new(show_with(vec![g]));
        e.go();
        assert!(e.running_state(c1id).is_some() && e.running_state(c2id).is_some());
        e.tick(1.1);
        assert!(e.running_state(c1id).is_none());
        assert!(e.running_state(gid).is_some());
        e.tick(1.1);
        e.tick(0.01);
        assert!(e.running_state(gid).is_none());
    }

    #[test]
    fn preview_ignores_pre_wait_and_continuation_without_moving_standby() {
        let mut a = Cue::audio("1", "clip", Some("/missing/clip.wav".into()), None);
        if let CuePayload::Audio(data) = &mut a.payload {
            data.end_time_secs = Some(0.5);
        }
        a.pre_wait_secs = 2.0;
        a.continue_mode = ContinueMode::AutoFollow;
        let first = a.id;
        let b = Cue::wait("2", "following", 5.0);
        let bid = b.id;
        let mut engine = Engine::new(show_with(vec![a, b]));
        engine.preview(first);
        assert_eq!(engine.running_state(first).unwrap().phase, Phase::Action);
        assert_eq!(engine.playhead, Some(first), "preview never moves the playhead");
        assert!(
            engine.running_state(bid).is_none(),
            "preview never fires the continuation"
        );
        engine.stop_cue(first);
        engine.go();
        assert_eq!(engine.playhead, None);
        assert_eq!(engine.running_state(first).unwrap().phase, Phase::PreWait);
    }

    #[test]
    fn preview_of_a_wait_or_memo_is_a_no_op() {
        let wait = Cue::wait("1", "hold", 1.0);
        let wait_id = wait.id;
        let memo = Cue::memo("2", "note");
        let memo_id = memo.id;
        let mut engine = Engine::new(show_with(vec![wait, memo]));
        engine.preview(wait_id);
        engine.preview(memo_id);
        assert!(engine.running().is_empty(), "cues with no output do not preview");
        assert_eq!(engine.playhead, Some(wait_id), "preview never moves the playhead");
    }

    #[test]
    fn wait_auto_continue_and_delayed_memo_chain() {
        let mut wait = Cue::wait("1", "wait", 2.0);
        wait.continue_mode = ContinueMode::AutoContinue;
        let mut memo = Cue::memo("2", "stand by");
        memo.continue_mode = ContinueMode::AutoContinue;
        memo.post_wait_secs = 1.0;
        let last = Cue::wait("3", "last", 3.0);
        let (middle, end) = (memo.id, last.id);
        let mut engine = Engine::new(show_with(vec![wait, memo, last]));
        engine.go();
        engine.tick(1.9);
        assert!(engine.running_state(middle).is_none());
        engine.tick(0.2);
        engine.tick(0.5);
        assert!(engine.running_state(middle).is_some());
        assert!(engine.running_state(end).is_none());
        engine.tick(0.6);
        assert!(engine.running_state(end).is_some());
        assert_eq!(engine.playhead, None);
    }

    #[test]
    fn playlist_pauses_advances_and_stops_its_children() {
        let mut group = Cue::group("1", "playlist", GroupMode::Playlist);
        let a = Cue::wait("1.1", "first", 1.0);
        let b = Cue::wait("1.2", "second", 1.0);
        let (g, first, second) = (group.id, a.id, b.id);
        group.children_mut().unwrap().extend([a, b]);
        let mut engine = Engine::new(show_with(vec![group]));
        engine.go();
        engine.toggle_pause(g);
        engine.tick(2.0);
        assert!(engine.running_state(first).unwrap().paused);
        engine.toggle_pause(g);
        engine.tick(1.1);
        engine.tick(0.01);
        assert!(engine.running_state(second).is_some());
        engine.stop_cue(g);
        assert!(engine.running().is_empty());
    }

    #[test]
    fn enter_group_then_exit_after_final_child() {
        let mut group = Cue::group("1", "enter", GroupMode::StartFirstAndEnter);
        let a = Cue::wait("1.1", "first", 1.0);
        let b = Cue::wait("1.2", "second", 1.0);
        let c = Cue::memo("2", "after group");
        let (second, after) = (b.id, c.id);
        group.children_mut().unwrap().extend([a, b]);
        let mut engine = Engine::new(show_with(vec![group, c]));
        engine.go();
        assert_eq!(engine.playhead, Some(second));
        engine.go();
        assert_eq!(engine.playhead, Some(after));
        engine.go();
        assert_eq!(engine.playhead, None);
    }

    #[test]
    fn control_cycle_terminates_and_arm_is_temporary() {
        let mut a = Cue::control("1", "a", ControlAction::Start, None);
        let b = Cue::control("2", "b", ControlAction::Start, Some(a.id));
        if let CuePayload::Control(c) = &mut a.payload {
            c.target_cue_id = Some(b.id);
        }
        let id = a.id;
        let disarm = Cue::control("3", "disable", ControlAction::Disarm, Some(id));
        let reset = Cue::control("4", "reset", ControlAction::Reset, Some(id));
        let (disable, restore) = (disarm.id, reset.id);
        let mut engine = Engine::new(show_with(vec![a, b, disarm, reset]));
        engine.go();
        assert_eq!(engine.running().len(), 2);
        engine.tick(0.1);
        engine.start_cue(disable);
        engine.start_cue(id);
        assert!(!engine.running_state(id).unwrap().execute);
        assert_eq!(engine.running().len(), 2);
        assert!(engine.cue(id).unwrap().armed);
        engine.start_cue(restore);
        engine.start_cue(id);
        assert!(engine.running_state(id).is_some());
    }

    #[test]
    fn playhead_prev_steps_between_siblings_not_into_group() {
        let mut group = Cue::group("1", "g", GroupMode::Timeline);
        let first = Cue::wait("1.1", "first", 1.0);
        let second = Cue::wait("1.2", "second", 1.0);
        let after = Cue::memo("2", "after");
        let (gid, after_id) = (group.id, after.id);
        group.children_mut().unwrap().extend([first, second]);
        let mut engine = Engine::new(show_with(vec![group, after]));
        engine.set_playhead(Some(after_id));
        engine.playhead_prev();
        assert_eq!(engine.playhead, Some(gid));
    }

    #[test]
    fn random_group_is_round_robin_until_every_child_started() {
        let mut group = Cue::group("1", "random", GroupMode::Random);
        let children = vec![
            Cue::wait("1.1", "a", 5.0),
            Cue::wait("1.2", "b", 5.0),
            Cue::wait("1.3", "c", 5.0),
        ];
        let gid = group.id;
        group.children_mut().unwrap().extend(children);
        let mut engine = Engine::new(show_with(vec![group]));
        let mut picks = Vec::new();
        for _ in 0..3 {
            engine.start_cue(gid);
            picks.push(engine.running_state(gid).unwrap().children[0]);
            engine.stop_cue(gid);
        }
        picks.sort();
        picks.dedup();
        assert_eq!(picks.len(), 3, "each armed child starts once before repeating");
    }

    #[test]
    fn second_trigger_do_nothing_and_stop() {
        let a = Cue::wait("1", "a", 5.0);
        let aid = a.id;
        let mut engine = Engine::new(show_with(vec![a]));
        engine.start_cue(aid);
        engine.tick(0.5);
        engine.start_cue(aid);
        assert!(engine.running_state(aid).is_some(), "default second trigger does nothing");

        engine.edit(|show| {
            show.cue_lists[0].cues[0].second_trigger_action = SecondTriggerAction::Stop;
        });
        engine.start_cue(aid);
        assert!(engine.running_state(aid).is_none());
    }

    #[test]
    fn trigger_release_applies_the_second_trigger_action() {
        let mut a = Cue::wait("1", "a", 5.0);
        a.second_trigger_action = SecondTriggerAction::Stop;
        a.second_trigger_on_release = true;
        let aid = a.id;
        let mut engine = Engine::new(show_with(vec![a]));
        engine.start_cue(aid);
        assert!(engine.running_state(aid).is_some());
        engine.release_cue(aid);
        assert!(engine.running_state(aid).is_none());
    }

    #[test]
    fn second_trigger_hard_stop_and_restart_resets_the_action() {
        let mut a = Cue::wait("1", "a", 5.0);
        a.second_trigger_action = SecondTriggerAction::HardStopAndRestart;
        let aid = a.id;
        let mut engine = Engine::new(show_with(vec![a]));
        engine.go();
        engine.tick(1.0);
        assert!(engine.running_state(aid).unwrap().elapsed >= 0.9);
        engine.start_cue(aid);
        assert!(engine.running_state(aid).unwrap().elapsed < 0.1);
    }

    #[test]
    fn playlist_second_trigger_plays_next_and_previous() {
        let mut group = Cue::group("1", "list", GroupMode::Playlist);
        group.second_trigger_action = SecondTriggerAction::PlayNext;
        let a = Cue::wait("1.1", "a", 1.0);
        let b = Cue::wait("1.2", "b", 1.0);
        let c = Cue::wait("1.3", "c", 1.0);
        let (gid, aid, bid, cid) = (group.id, a.id, b.id, c.id);
        group.children_mut().unwrap().extend([a, b, c]);
        let mut engine = Engine::new(show_with(vec![group]));
        engine.go();
        engine.tick(0.1);
        assert!(engine.running_state(aid).is_some());
        engine.start_cue(gid);
        assert!(engine.running_state(aid).is_none());
        assert!(engine.running_state(bid).is_some());
        engine.edit(|show| {
            show.cue_lists[0].cues[0].second_trigger_action = SecondTriggerAction::PlayPrevious;
        });
        engine.start_cue(gid);
        assert!(engine.running_state(aid).is_some());
        assert!(engine.running_state(bid).is_none());
        assert!(engine.running_state(cid).is_none());
    }

    #[test]
    fn playlist_loops_until_stopped() {
        let mut group = Cue::group("1", "loop", GroupMode::Playlist);
        group.children_mut().unwrap().push(Cue::wait("1.1", "a", 1.0));
        if let CuePayload::Group(g) = &mut group.payload {
            g.loop_playlist = true;
        }
        let (gid, child) = (group.id, group.children()[0].id);
        let mut engine = Engine::new(show_with(vec![group]));
        engine.go();
        engine.tick(1.1);
        engine.tick(0.05);
        assert!(engine.running_state(gid).is_some());
        assert!(engine.running_state(child).is_some(), "first child restarts");
        engine.stop_cue(gid);
        assert!(engine.running().is_empty());
    }

    #[test]
    fn pausing_a_nested_group_pauses_and_resumes_descendants() {
        let mut outer = Cue::group("1", "outer", GroupMode::Timeline);
        let mut inner = Cue::group("1.1", "inner", GroupMode::Timeline);
        let leaf = Cue::wait("1.1.1", "leaf", 5.0);
        let (outer_id, inner_id, leaf_id) = (outer.id, inner.id, leaf.id);
        inner.children_mut().unwrap().push(leaf);
        outer.children_mut().unwrap().push(inner);
        let mut engine = Engine::new(show_with(vec![outer]));
        engine.go();
        engine.tick(0.5);
        engine.toggle_pause(outer_id);
        assert!(engine.running_state(inner_id).unwrap().paused);
        assert!(engine.running_state(leaf_id).unwrap().paused);
        let before = engine.running_state(leaf_id).unwrap().elapsed;
        engine.tick(2.0);
        assert!((engine.running_state(leaf_id).unwrap().elapsed - before).abs() < 1e-9);
        engine.toggle_pause(outer_id);
        engine.tick(0.1);
        assert!(engine.running_state(leaf_id).unwrap().elapsed > before);
    }

    #[test]
    fn invalid_playhead_id_does_not_clear_standby() {
        let a = Cue::wait("1", "a", 1.0);
        let aid = a.id;
        let mut engine = Engine::new(show_with(vec![a]));
        engine.set_playhead(Some(aid));
        engine.set_playhead(Some(CueId::new()));
        assert_eq!(engine.playhead, Some(aid), "stale ID must be ignored");
        engine.set_playhead(None);
        assert_eq!(engine.playhead, None, "explicit clear still clears");
    }

    #[test]
    fn invalid_playhead_ignored_when_cue_was_removed() {
        let a = Cue::wait("1", "a", 1.0);
        let b = Cue::wait("2", "b", 1.0);
        let (aid, removed) = (a.id, b.id);
        let mut engine = Engine::new(show_with(vec![a, b]));
        engine.set_playhead(Some(aid));
        engine.edit(|show| {
            show.cue_lists[0].remove_cue(removed);
        });
        engine.set_playhead(Some(removed));
        assert_eq!(engine.playhead, Some(aid));
    }

    #[test]
    fn undo_that_removes_standby_moves_to_a_nearby_cue() {
        let a = Cue::wait("1", "a", 1.0);
        let b = Cue::wait("2", "b", 1.0);
        let c = Cue::wait("3", "c", 1.0);
        let cid = c.id;
        let mut engine = Engine::new(show_with(vec![a, b, c]));
        engine.set_playhead(Some(cid));
        let added = engine.edit(|show| {
            let cue = Cue::wait("4", "d", 1.0);
            let id = cue.id;
            show.cue_lists[0].insert_after(Some(cid), cue);
            id
        });
        engine.set_playhead(Some(added));
        assert!(engine.undo());
        assert_eq!(
            engine.playhead,
            Some(cid),
            "fallen-back standby should stay next to the removed cue, not jump to cue 1"
        );
    }

    #[test]
    fn duplicate_cue_numbers_do_not_route_to_the_first_match() {
        let a = Cue::wait("3", "a", 1.0);
        let b = Cue::wait("3", "b", 1.0);
        let (aid, bid) = (a.id, b.id);
        let mut engine = Engine::new(show_with(vec![a, b]));
        engine.handle_inbound(InboundTriggerEvent::StartCueByNumber("3".into()));
        assert!(
            engine.running_state(aid).is_none() && engine.running_state(bid).is_none(),
            "ambiguous number must not trigger a cue"
        );

        engine.edit(|show| show.cue_lists[0].cues[1].number = "4".into());
        engine.handle_inbound(InboundTriggerEvent::StartCueByNumber("3".into()));
        assert!(engine.running_state(aid).is_some());
        assert!(engine.running_state(bid).is_none());
    }

    #[test]
    fn panic_twice_hard_stops_and_undo_redo_work() {
        let a = Cue::audio("1", "a", Some("/missing/loop.wav".into()), None);
        let aid = a.id;
        let mut e = Engine::new(show_with(vec![a]));
        e.go();
        e.panic();
        assert!(e.is_panicking());
        assert!(e.running_state(aid).is_some(), "audio fades instead of cutting");
        e.panic();
        assert!(e.running_state(aid).is_none());

        e.edit(|s| s.title = "changed".into());
        assert_eq!(e.show.title, "changed");
        assert!(e.undo());
        assert_eq!(e.show.title, "t");
        assert!(e.redo());
        assert_eq!(e.show.title, "changed");
    }

    #[test]
    fn panic_stops_non_audio_immediately_but_keeps_audio_fading() {
        let wait = Cue::wait("1", "hold", 30.0);
        let audio = Cue::audio("2", "music", Some("/missing/music.wav".into()), None);
        let (wait_id, audio_id) = (wait.id, audio.id);
        let mut e = Engine::new(show_with(vec![wait, audio]));
        e.start_cue(wait_id);
        e.start_cue(audio_id);
        e.panic();
        assert!(e.running_state(wait_id).is_none(), "wait cue stops at once");
        assert!(e.running_state(audio_id).is_some(), "audio fades over the panic duration");
        assert!(e.is_panicking());
        e.tick(10.0);
        assert!(e.running().is_empty(), "panic completes and hard-stops audio");
        assert!(!e.is_panicking());
    }

    #[test]
    fn panic_fades_audio_inside_a_mixed_group_and_stops_the_rest() {
        let mut group = Cue::group("1", "mixed", GroupMode::Timeline);
        let wait = Cue::wait("1.1", "hold", 30.0);
        let audio = Cue::audio("1.2", "music", Some("/missing/music.wav".into()), None);
        let (group_id, wait_id, audio_id) = (group.id, wait.id, audio.id);
        group.children_mut().unwrap().extend([wait, audio]);
        let mut e = Engine::new(show_with(vec![group]));
        e.go();
        e.panic();
        assert!(e.running_state(wait_id).is_none(), "non-audio child stops");
        assert!(e.running_state(audio_id).is_some(), "audio child fades");
        assert!(e.running_state(group_id).is_some(), "group survives while audio fades");
    }

    #[test]
    fn start_cue_resumes_paused_targets_and_never_moves_the_playhead() {
        let target = Cue::wait("2", "target", 5.0);
        let tid = target.id;
        let mut start = Cue::control("1", "start", ControlAction::Start, Some(tid));
        start.second_trigger_action = SecondTriggerAction::DoNothing;
        let cid = start.id;
        let mut e = Engine::new(show_with(vec![start, target]));
        e.set_playhead(Some(cid));

        e.start_cue(tid);
        e.pause_cue(tid);
        assert!(e.running_state(tid).unwrap().paused);

        e.start_cue(cid);
        assert!(!e.running_state(tid).unwrap().paused, "Start resumes a paused target");
        assert_eq!(e.playhead, Some(cid), "Start never moves the playhead");
        e.tick(0.01); // the instantaneous Control cue finishes

        e.edit(|show| {
            show.cue_lists[0].cues[1].second_trigger_action = SecondTriggerAction::HardStop;
        });
        e.start_cue(cid);
        assert!(
            e.running_state(tid).is_none(),
            "a second Start applies the target's second-trigger action"
        );
    }

    #[test]
    fn panic_selected_fades_group_audio_and_stops_its_other_children() {
        let mut group = Cue::group("1", "mixed", GroupMode::Timeline);
        let wait = Cue::wait("1.1", "hold", 30.0);
        let audio = Cue::audio("1.2", "music", Some("/missing/music.wav".into()), None);
        let (group_id, wait_id, audio_id) = (group.id, wait.id, audio.id);
        group.children_mut().unwrap().extend([wait, audio]);
        let mut e = Engine::new(show_with(vec![group]));
        e.go();
        e.panic_cue(group_id);
        assert!(e.running_state(wait_id).is_none(), "non-audio child stops");
        assert!(e.running_state(audio_id).is_some(), "audio child fades");
        assert!(e.running_state(group_id).is_some());
    }

    #[test]
    fn standard_osc_commands_and_custom_triggers_both_fire() {
        let a = Cue::wait("1", "a", 30.0);
        let b = Cue::wait("2", "b", 30.0);
        let (aid, bid) = (a.id, b.id);
        let mut e = Engine::new(show_with(vec![a, b]));
        assert!(e.handle_osc_address("/go"));
        assert_eq!(e.playhead, Some(bid));
        assert!(e.running_state(aid).is_some());

        assert!(e.handle_osc_address("/playhead/next"));
        assert_eq!(e.playhead, Some(bid), "playhead stays put at the end of the list");
        e.handle_osc_address("/playhead/previous");
        assert_eq!(e.playhead, Some(aid));

        assert!(e.handle_osc_address("/cue/2/start"));
        assert!(e.running_state(bid).is_some());
        assert!(e.handle_osc_address("/cue/2/stop"));
        assert!(e.running_state(bid).is_none());

        assert!(e.handle_osc_address("/stop"));
        assert!(e.running().is_empty());
        assert!(!e.handle_osc_address("/nope"));

        // A custom per-cue OSC trigger still fires through the same entry point.
        e.edit(|show| show.cue_lists[0].cues[0].triggers.osc_trigger = Some("/custom".into()));
        assert!(e.handle_osc_address("/custom"));
        assert!(e.running_state(aid).is_some());
    }

    #[test]
    fn playlist_crossfade_overlaps_children_and_stop_reaches_the_outgoing_voice() {
        let mut group = Cue::group("1", "list", GroupMode::Playlist);
        let mut first = Cue::audio("1.1", "first", Some("/missing/a.wav".into()), None);
        let second = Cue::audio("1.2", "second", Some("/missing/b.wav".into()), None);
        if let CuePayload::Audio(a) = &mut first.payload {
            a.end_time_secs = Some(2.0);
        }
        let (group_id, first_id, second_id) = (group.id, first.id, second.id);
        group.children_mut().unwrap().extend([first, second]);
        if let CuePayload::Group(g) = &mut group.payload {
            g.crossfade = true;
            g.crossfade_secs = 1.0;
        }
        let mut e = Engine::new(show_with(vec![group]));
        e.go();
        e.tick(1.5);
        assert!(e.running_state(second_id).is_some(), "next child starts early");
        assert!(e.running_state(first_id).is_some(), "outgoing child is still tracked");
        let rc = e.running_state(group_id).unwrap();
        assert_eq!(rc.children, vec![second_id]);
        assert_eq!(rc.fading_out, vec![first_id]);
        assert_eq!(rc.playlist_order, vec![first_id, second_id]);

        e.stop_cue(group_id);
        assert!(e.running_state(first_id).is_none(), "stop reaches the outgoing voice");
        assert!(e.running_state(second_id).is_none());
    }

    #[test]
    fn playlist_shuffle_order_is_generated_once_and_reused() {
        let mut group = Cue::group("1", "shuffle", GroupMode::Playlist);
        group.children_mut().unwrap().extend([
            Cue::wait("1.1", "a", 1.0),
            Cue::wait("1.2", "b", 1.0),
            Cue::wait("1.3", "c", 1.0),
        ]);
        if let CuePayload::Group(g) = &mut group.payload {
            g.shuffle = true;
        }
        let (group_id, children) = (
            group.id,
            group.children().iter().map(|c| c.id).collect::<Vec<_>>(),
        );
        let mut e = Engine::new(show_with(vec![group]));
        e.start_cue(group_id);
        let first_order = e.running_state(group_id).unwrap().playlist_order.clone();
        assert_eq!(first_order.len(), children.len());
        e.stop_cue(group_id);
        e.start_cue(group_id);
        assert_eq!(
            e.running_state(group_id).unwrap().playlist_order,
            first_order,
            "restarting must not re-randomize the order shown to the operator"
        );
    }

    #[test]
    fn second_trigger_stop_fades_and_hard_stop_is_immediate() {
        let mut audio = Cue::audio("1", "a", Some("/missing/a.wav".into()), None);
        audio.second_trigger_action = SecondTriggerAction::Stop;
        let aid = audio.id;
        let mut e = Engine::new(show_with(vec![audio]));
        e.start_cue(aid);
        e.start_cue(aid);
        assert!(e.running_state(aid).is_some(), "Stop fades instead of cutting");
        e.stop_cue(aid);
        assert!(e.running_state(aid).is_none());

        e.edit(|show| show.cue_lists[0].cues[0].second_trigger_action = SecondTriggerAction::HardStop);
        e.start_cue(aid);
        e.start_cue(aid);
        assert!(e.running_state(aid).is_none(), "Hard Stop cuts immediately");
    }

    #[test]
    fn go_advances_past_the_whole_sequence_and_does_not_refire_at_the_end() {
        let mut a = Cue::wait("1", "a", 0.2);
        a.continue_mode = ContinueMode::AutoContinue;
        let mut b = Cue::wait("2", "b", 0.2);
        b.continue_mode = ContinueMode::AutoContinue;
        let c = Cue::wait("3", "c", 1.0);
        let d = Cue::wait("4", "d", 5.0);
        let (cid, did) = (c.id, d.id);
        let mut e = Engine::new(show_with(vec![a, b, c, d]));

        e.go();
        assert_eq!(e.playhead, Some(did), "playhead jumps past the whole chain at GO time");
        e.tick(0.25);
        e.tick(0.25);
        assert!(e.running_state(cid).is_some());
        e.tick(2.0);
        assert!(e.running().is_empty());
        assert_eq!(e.playhead, Some(did), "finishing the sequence never re-fires GO");

        e.go();
        assert_eq!(e.playhead, None, "GO past the last cue ends with nothing standing by");
        e.go();
        assert_eq!(e.playhead, None, "GO with nothing standing by is a no-op");
    }

    #[test]
    fn go_on_a_broken_cue_skips_its_action_but_keeps_the_sequence_timing() {
        let mut a = Cue::audio("1", "broken", Some("/missing/a.wav".into()), None);
        a.post_wait_secs = 0.2;
        a.continue_mode = ContinueMode::AutoContinue;
        let b = Cue::wait("2", "next", 5.0);
        let (aid, bid) = (a.id, b.id);
        let mut e = Engine::new(show_with(vec![a, b]));
        e.set_blocked([aid].into_iter().collect());

        e.go();
        assert_eq!(e.playhead, None, "the playhead advances past the whole sequence");
        let broken = e.running_state(aid).expect("the broken cue keeps its timing");
        assert!(!broken.executes(), "a broken cue never executes its action");
        e.tick(0.25);
        assert!(e.running_state(bid).is_some(), "the sequence continues after the broken cue");
    }

    #[test]
    fn broken_cue_inside_a_sequence_keeps_the_sequence_timing() {
        let mut a = Cue::wait("1", "a", 0.2);
        a.continue_mode = ContinueMode::AutoContinue;
        let mut b = Cue::wait("2", "broken", 0.2);
        b.post_wait_secs = 0.3;
        b.continue_mode = ContinueMode::AutoContinue;
        let c = Cue::wait("3", "c", 5.0);
        let (bid, cid) = (b.id, c.id);
        let mut e = Engine::new(show_with(vec![a, b, c]));
        e.set_blocked([bid].into_iter().collect());

        e.go();
        e.tick(0.25);
        e.tick(0.01);
        let running = e.running_state(bid).expect("broken cue still consumes its timing");
        assert!(!running.executes());
        e.tick(0.35);
        assert!(e.running_state(cid).is_some(), "the sequence continues after the broken cue");
    }

    #[test]
    fn disarmed_cue_keeps_timing_and_continue_unless_skip_if_disarmed() {
        let mut a = Cue::wait("1", "muted", 0.3);
        a.armed = false;
        a.continue_mode = ContinueMode::AutoContinue;
        let b = Cue::wait("2", "after", 5.0);
        let (aid, bid) = (a.id, b.id);
        let mut e = Engine::new(show_with(vec![a, b]));
        e.go();
        assert!(!e.running_state(aid).unwrap().executes(), "disarmed action is suppressed");
        e.tick(0.35);
        assert!(e.running_state(bid).is_some(), "timing and continue still elapse");

        // Skip if disarmed removes the cue from the sequence entirely.
        let mut a = Cue::wait("1", "skipped", 5.0);
        a.armed = false;
        a.skip_if_disarmed = true;
        let b = Cue::wait("2", "after skip", 5.0);
        let bid = b.id;
        let mut e = Engine::new(show_with(vec![a, b]));
        e.go();
        assert!(e.running_state(bid).is_some(), "GO starts the next real cue");
        assert_eq!(e.playhead, None);
    }

    #[test]
    fn skip_if_disarmed_removes_a_group_child_from_the_timeline() {
        let mut group = Cue::group("1", "g", GroupMode::Timeline);
        let mut skipped = Cue::wait("1.1", "skipped", 5.0);
        skipped.armed = false;
        skipped.skip_if_disarmed = true;
        let live = Cue::wait("1.2", "live", 5.0);
        let (gid, skipped_id, live_id) = (group.id, skipped.id, live.id);
        group.children_mut().unwrap().extend([skipped, live]);
        let mut e = Engine::new(show_with(vec![group]));
        e.go();
        assert!(e.running_state(gid).is_some());
        assert!(e.running_state(live_id).is_some());
        assert!(e.running_state(skipped_id).is_none());
    }

    #[test]
    fn minimum_go_interval_blocks_and_then_allows_the_next_go() {
        let a = Cue::wait("1", "a", 5.0);
        let b = Cue::wait("2", "b", 5.0);
        let c = Cue::wait("3", "c", 5.0);
        let (bid, cid) = (b.id, c.id);
        let mut e = Engine::new(show_with(vec![a, b, c]));
        e.show.settings.min_go_interval_secs = 0.5;

        e.go();
        assert_eq!(e.playhead, Some(bid));
        assert!(e.go_armed, "mouse/OSC GO never requires a key up");
        assert!(e.go_blocked(), "the interval is active right after GO");
        e.go();
        assert_eq!(e.playhead, Some(bid), "a too-early GO is ignored");
        assert!(e.running_state(bid).is_none());

        e.tick(0.6);
        assert!(!e.go_blocked());
        e.go();
        assert_eq!(e.playhead, Some(cid));
        assert!(e.running_state(bid).is_some());
    }

    #[test]
    fn key_up_rearm_gates_repeated_key_go() {
        let a = Cue::wait("1", "a", 5.0);
        let b = Cue::wait("2", "b", 5.0);
        let mut e = Engine::new(show_with(vec![a, b]));
        assert!(e.show.settings.require_key_up_before_rearm, "QLab default is on");
        assert!(e.key_go());
        assert!(e.go_blocked(), "the GO border is red until the key is released");
        assert!(!e.key_go(), "the key must be released before re-arming");
        e.rearm_go();
        assert!(!e.go_blocked());
        assert!(e.key_go());
        assert_eq!(e.playhead, None);
    }

    #[test]
    fn explicit_pause_resume_and_stop_all_are_guarded() {
        let a = Cue::wait("1", "a", 5.0);
        let b = Cue::wait("2", "b", 5.0);
        let (aid, bid) = (a.id, b.id);
        let mut e = Engine::new(show_with(vec![a, b]));
        e.start_cue(aid);
        e.start_cue(bid);
        e.pause_all();
        assert!(e.running_state(aid).unwrap().paused && e.running_state(bid).unwrap().paused);
        e.pause_cue(aid);
        assert!(e.running_state(aid).unwrap().paused, "pause on a paused cue is a no-op");
        e.resume_cue(aid);
        assert!(!e.running_state(aid).unwrap().paused);
        e.resume_all();
        assert!(!e.running_state(aid).unwrap().paused);
        let stale = CueId::new();
        e.pause_cue(stale);
        e.resume_cue(stale);
        assert_eq!(e.running().len(), 2, "stale ids do not touch other cues");
        e.stop_all();
        assert!(e.running().is_empty());
    }

    #[test]
    fn reset_all_rewinds_every_list_and_loads_the_first_cue() {
        let a = Cue::wait("1", "a", 5.0);
        let b = Cue::wait("2", "b", 5.0);
        let (aid, bid) = (a.id, b.id);
        let mut e = Engine::new(show_with(vec![a, b]));
        e.start_cue(bid);
        e.set_playhead(Some(bid));
        e.arm_overrides.insert(aid, false);
        e.target_overrides.insert(bid, aid);
        e.load_cue(bid, 1.0);

        e.reset_all();
        assert!(e.running().is_empty());
        assert_eq!(e.playhead, Some(aid));
        assert!(e.is_loaded(aid), "Reset All loads the first cue");
        assert!(e.arm_overrides.is_empty() && e.target_overrides.is_empty());
        assert!(e.go_armed, "Reset All re-arms GO");
    }

    #[test]
    fn load_prepares_without_moving_the_playhead_and_clears_on_start() {
        let a = Cue::wait("1", "a", 5.0);
        let b = Cue::wait("2", "b", 5.0);
        let (aid, bid) = (a.id, b.id);
        let mut e = Engine::new(show_with(vec![a, b]));
        e.set_playhead(Some(bid));
        e.load_cue(aid, 0.5);
        assert!(e.is_loaded(aid));
        assert_eq!(e.playhead, Some(bid), "Load never moves the playhead");
        assert!(e.running().is_empty(), "Load never starts the cue");
        e.goto_cue(aid);
        assert!(e.running().is_empty(), "GoTo never starts the cue");
        e.start_cue(aid);
        assert!(e.running_state(aid).is_some());
        assert!(!e.is_loaded(aid), "starting consumes the loaded state");
    }

    #[test]
    fn sequence_playhead_stepping_moves_by_whole_sequences() {
        let mut a = Cue::wait("1", "a", 1.0);
        a.continue_mode = ContinueMode::AutoFollow;
        let mut b = Cue::wait("2", "b", 1.0);
        b.continue_mode = ContinueMode::AutoFollow;
        let c = Cue::wait("3", "c", 1.0);
        let d = Cue::wait("4", "d", 1.0);
        let (aid, did) = (a.id, d.id);
        let mut e = Engine::new(show_with(vec![a, b, c, d]));
        assert_eq!(e.playhead, Some(aid));
        e.playhead_next_sequence();
        assert_eq!(e.playhead, Some(did));
        e.playhead_next_sequence();
        assert_eq!(e.playhead, Some(did), "clamped at the end");
        e.playhead_prev_sequence();
        assert_eq!(e.playhead, Some(aid), "previous sequence lands on its first cue");
        e.playhead_prev_sequence();
        assert_eq!(e.playhead, Some(aid), "clamped at the top");
    }

    #[test]
    fn reset_cue_drops_temporary_overrides_and_load_state() {
        let a = Cue::wait("1", "a", 5.0);
        let b = Cue::wait("2", "b", 5.0);
        let aid = a.id;
        let mut e = Engine::new(show_with(vec![a, b]));
        e.arm_overrides.insert(aid, false);
        e.target_overrides.insert(aid, aid);
        e.load_cue(aid, 0.0);
        e.reset_cue(aid);
        assert!(!e.is_loaded(aid));
        assert!(!e.arm_overrides.contains_key(&aid));
        assert!(!e.target_overrides.contains_key(&aid));
    }

    #[test]
    fn start_cue_refuses_a_broken_target() {
        let mut control = Cue::control("1", "start", ControlAction::Start, None);
        let target = Cue::wait("2", "broken target", 5.0);
        let tid = target.id;
        if let CuePayload::Control(c) = &mut control.payload {
            c.target_cue_id = Some(tid);
        }
        let cid = control.id;
        let mut e = Engine::new(show_with(vec![control, target]));
        e.set_blocked([tid].into_iter().collect());
        e.start_cue(cid);
        assert!(e.running_state(tid).is_none(), "Start does nothing on a broken target");
    }

    #[test]
    fn target_cue_refuses_a_fade_target() {
        let mut fade = Cue::fade("2", "fade", None);
        let fade_id = fade.id;
        if let CuePayload::Fade(f) = &mut fade.payload {
            f.target_cue_id = Some(fade_id);
        }
        let audio_control = Cue::control("3", "toggle", ControlAction::Start, None);
        let audio_id = audio_control.id;
        let mut target = Cue::control("1", "retarget", ControlAction::Target, Some(audio_id));
        if let CuePayload::Control(c) = &mut target.payload {
            c.assigned_number = "2".into();
        }
        let tid = target.id;
        let mut e = Engine::new(show_with(vec![target, fade, audio_control]));
        e.start_cue(tid);
        assert!(
            !e.target_overrides.contains_key(&audio_id),
            "a Fade cue cannot become a Target cue's new target"
        );
        assert!(e.cue(fade_id).is_some());
    }

    struct RecordingAudio {
        inner: StubAudioBackend,
        commands: std::sync::Arc<std::sync::Mutex<Vec<AudioCommand>>>,
    }

    impl AudioBackend for RecordingAudio {
        fn send(&mut self, command: AudioCommand) -> Result<(), fineq_audio::AudioError> {
            self.commands.lock().unwrap().push(command.clone());
            self.inner.send(command)
        }

        fn active_voice_count(&self) -> usize {
            self.inner.active_voice_count()
        }

        fn master_meters(&self) -> Vec<fineq_audio::ChannelMeter> {
            self.inner.master_meters()
        }

        fn is_cue_playing(&self, cue_id: CueId) -> bool {
            self.inner.is_cue_playing(cue_id)
        }
    }

    #[test]
    fn fade_playback_uses_runtime_target_override() {
        let audio_a = Cue::audio("1", "a", Some("/missing/a.wav".into()), None);
        let audio_b = Cue::audio("2", "b", Some("/missing/b.wav".into()), None);
        let (a_id, b_id) = (audio_a.id, audio_b.id);
        let fade = Cue::fade("3", "fade", Some(a_id));
        let fade_id = fade.id;
        let commands = std::sync::Arc::new(std::sync::Mutex::new(Vec::new()));
        let backend = RecordingAudio {
            inner: StubAudioBackend::new(2),
            commands: commands.clone(),
        };
        let mut e = Engine::with_backends(
            show_with(vec![audio_a, audio_b, fade]),
            Box::new(backend),
            Box::new(StubIoTransport::default()),
        );

        e.start_cue(fade_id);
        assert!(commands.lock().unwrap().iter().any(|cmd| matches!(
            cmd,
            AudioCommand::FadeCue { cue_id, .. } if *cue_id == a_id
        )));
        e.stop_cue(fade_id);
        commands.lock().unwrap().clear();

        e.target_overrides.insert(fade_id, b_id);
        e.start_cue(fade_id);
        let sent = commands.lock().unwrap();
        assert!(sent.iter().any(|cmd| matches!(
            cmd,
            AudioCommand::FadeCue { cue_id, .. } if *cue_id == b_id
        )));
        assert!(!sent.iter().any(|cmd| matches!(
            cmd,
            AudioCommand::FadeCue { cue_id, .. } if *cue_id == a_id
        )));
    }

    #[test]
    fn audition_marks_the_running_cue_and_preview_does_not() {
        let audio = Cue::audio("1", "a", Some("/missing/a.wav".into()), None);
        let aid = audio.id;
        let mut e = Engine::new(show_with(vec![audio]));
        e.preview(aid);
        assert!(
            !e.running_state(aid).unwrap().audition,
            "Preview (V) uses the normal outputs"
        );
        e.stop_cue(aid);
        e.audition(aid);
        assert!(e.running_state(aid).unwrap().audition, "Audition uses the audition output");
        e.stop_cue(aid);
        e.start_cue(aid);
        assert!(!e.running_state(aid).unwrap().audition);
    }
}
