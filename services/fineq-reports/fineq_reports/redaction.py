"""Defensive server-side redaction of stack frame values.

The client is not trusted to have stripped paths, URLs, hostnames, usernames,
e-mail addresses or credentials.  Anything that could carry one is replaced
with ``[redacted]`` before it reaches SQLite.  The function is intentionally
conservative: losing a symbol is preferable to storing a path or a token.
"""

from __future__ import annotations

import re

REDACTED = "[redacted]"
UNKNOWN = "[unknown]"

_CONTROL_RE = re.compile(r"[\x00-\x1f\x7f]")
_URL_RE = re.compile(r"(?i)^[a-z][a-z0-9+.-]*://")
_PATH_RE = re.compile(r"(?i)(^[a-z]:[\\/])|(^[\\/])|(^~[\\/])|(^\.{1,2}[\\/])|([\\/])")
_EMAIL_RE = re.compile(r"(?i)[a-z0-9._%+-]+@[a-z0-9.-]+\.[a-z]{2,24}")
_TOKEN_RE = re.compile(
    r"(?i)("
    r"bearer\s+[a-z0-9._~+/=-]{8,}"
    r"|(?:sk|pk|rk)[_-](?:live[_-]|test[_-])?[a-z0-9]{8,}"
    r"|gh[pousr]_[a-z0-9]{16,}"
    r"|xox[abp]-[a-z0-9-]{10,}"
    r"|akia[0-9a-z]{16}"
    r"|eyj[a-z0-9_-]{8,}\.[a-z0-9_-]{8,}\.[a-z0-9_-]{8,}"
    r"|\b[0-9a-f]{32,}\b"
    r")"
)
# Lowercase dotted labels with a plausible TLD. Two-or-more labels are
# treated as a hostname; a single dotted identifier such as Engine.start is
# left alone because its final label is not a TLD-shaped lowercase word.
_HOST_RE = re.compile(
    r"^(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,24}$"
)
_MULTI_DOT_HOST_RE = re.compile(
    r"^(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.){2,}[a-z]{2,24}$"
)


def _truncate(value: str, limit: int) -> str:
    return value[:limit]


def _looks_sensitive(value: str) -> bool:
    return bool(
        _URL_RE.match(value)
        or _PATH_RE.search(value)
        or _EMAIL_RE.search(value)
        or _TOKEN_RE.search(value)
        or _HOST_RE.fullmatch(value)
        or _MULTI_DOT_HOST_RE.fullmatch(value)
    )


def _clean(value: str, limit: int) -> str:
    if _CONTROL_RE.search(value):
        value = _CONTROL_RE.sub("", value)
    return _truncate(value.strip(), limit)


def redact_text(value: str, *, limit: int) -> str:
    """Redact a free-ish text field (module or symbol)."""
    value = _clean(value, limit)
    if not value:
        return UNKNOWN
    if _looks_sensitive(value):
        return REDACTED
    return value


def redact_file(value: str, *, limit: int = 120) -> str:
    """Keep only a basename; drop directories, queries, fragments and tokens."""
    value = _clean(value, max(limit * 4, 512))
    if not value:
        return UNKNOWN
    if _URL_RE.match(value):
        return REDACTED
    value = value.split("?", 1)[0].split("#", 1)[0]
    # Both POSIX and Windows separators.
    value = value.replace("\\", "/")
    basename = value.rsplit("/", 1)[-1]
    basename = _clean(basename, limit)
    if not basename:
        return UNKNOWN
    if _EMAIL_RE.search(basename) or _TOKEN_RE.search(basename):
        return REDACTED
    if _MULTI_DOT_HOST_RE.fullmatch(basename):
        return REDACTED
    return basename


def redact_frame(frame: dict) -> dict:
    """Return a new frame dict containing only approved, redacted fields."""
    return {
        "module": redact_text(str(frame["module"]), limit=80),
        "symbol": redact_text(str(frame["symbol"]), limit=160),
        "file": redact_file(str(frame["file"]), limit=120),
        "line": int(frame["line"]),
        "in_app": bool(frame["in_app"]),
    }
