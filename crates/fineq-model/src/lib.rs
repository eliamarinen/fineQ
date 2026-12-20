//! Pure data model, serialization schema, and `.fineq` bundle I/O for fineQ.

pub mod bundle;
pub mod cue;
pub mod error;
pub mod ids;
pub mod musicue;
pub mod patch;
pub mod show;

pub use bundle::{
    CACHE_SNAPSHOT_LIMIT, LoadedBundle, import_bundle_media, load_bundle, save_bundle,
    save_bundle_with_show,
};
pub use musicue::{
    MusicueCueKind, MusicueImportResult, MusicuePreview, MusicuePreviewCue, convert_musicue,
    preview_musicue,
};
pub use cue::{
    AudioCueData, AudioLevels, ContinueMode, ControlAction, ControlCueData, Cue, CueColor,
    CueKind, CuePayload, FadeAudioDomain, FadeCueData, FadeCurve, FadeCurvePoint, FadeCurveShape,
    FadeCurveSpec, GroupCueData, GroupMode, LoopCount, MidiCueData, MidiMessageSpec,
    MidiTriggerSpec, NetworkCueData, OscArg, SecondTriggerAction, SliceMarker, TriggerConfig,
    WaitCueData,
};
pub use error::ModelError;
pub use ids::{CueId, CueListId, PatchId};
pub use patch::{AudioPatch, MidiPatch, NetworkPatch, PatchBank};
pub use show::{
    CueList, FlattenedCue, Show, ShowSettings, bundle_relative_path, resolve_media_path,
};
