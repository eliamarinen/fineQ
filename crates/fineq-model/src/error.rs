use std::path::PathBuf;
use thiserror::Error;

/// Errors produced by `fineq-model` operations such as bundle loading/saving.
#[derive(Debug, Error)]
pub enum ModelError {
    #[error("I/O error at {path}: {source}")]
    Io {
        path: PathBuf,
        #[source]
        source: std::io::Error,
    },

    #[error("failed to serialize or parse show JSON: {0}")]
    Json(#[from] serde_json::Error),

    #[error("unsupported show schema version {0}")]
    UnsupportedSchemaVersion(u32),

    #[error("the show contains more than one cue list ({0}); fineQ currently supports a single cue list")]
    UnsupportedCueListCount(usize),

    #[error("the show contains duplicate cue identifier {0}")]
    DuplicateCueId(crate::ids::CueId),

    #[error("invalid bundle path: {0}")]
    InvalidPath(PathBuf),

    #[error("{0}")]
    Musicue(String),
}
