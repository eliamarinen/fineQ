"""Strict request validation.

Every JSON object is closed: unknown keys are rejected.  Every string is
length-capped and character-checked before it is used in a hash, a signature
or a database statement.  Nothing free-text is accepted.
"""

from __future__ import annotations

import json
import re
import uuid
from datetime import UTC, datetime, timedelta

APP_IDS = {"fineq-macos": "macos", "fineq-windows": "windows"}
OS_NAMES = {"macos", "windows"}
ARCHES = {"arm64", "x86_64"}
KINDS = {"crash", "error", "hang"}
CUE_KINDS = {
    "audio",
    "fade",
    "group",
    "wait",
    "control",
    "network",
    "midi",
    "memo",
    "other",
}
STACK_MAX = 40

_UUID_RE = re.compile(
    r"^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$"
)
_TS_RE = re.compile(r"^[0-9]{1,12}$")
_NONCE_RE = re.compile(r"^[A-Za-z0-9_-]{16,64}$")
_IDEM_RE = re.compile(r"^[A-Za-z0-9_-]{8,128}$")
_KEY_ID_RE = re.compile(r"^[0-9a-f]{32}$")
_CANDIDATE_RE = re.compile(r"^[0-9a-f]{1,64}$")
_SIG_RE = re.compile(r"^[A-Za-z0-9_-]{80,96}$")
_APP_VERSION_RE = re.compile(r"^[A-Za-z0-9][A-Za-z0-9.+-]{0,63}$")
_APP_BUILD_RE = re.compile(r"^[A-Za-z0-9][A-Za-z0-9.-]{0,63}$")
_OS_VERSION_RE = re.compile(r"^[A-Za-z0-9][A-Za-z0-9 .()_+\-]{0,63}$")
_LOCALE_RE = re.compile(r"^[A-Za-z]{2,3}(?:-[A-Za-z0-9]{2,8}){0,3}$")
_ERROR_CODE_RE = re.compile(r"^[A-Z][A-Z0-9_]{0,63}$")
_RFC3339_RE = re.compile(
    r"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,6})?Z$"
)

REPORT_KEYS = {
    "schema_version",
    "report_id",
    "occurred_at",
    "kind",
    "app_version",
    "app_build",
    "os_name",
    "os_version",
    "arch",
    "locale",
    "cue_kind",
    "error_code",
    "stack",
    "uptime_s",
    "session_id",
    "consent_version",
}
STACK_KEYS = {"module", "symbol", "file", "line", "in_app"}
CHALLENGE_KEYS = {"app_id", "os_name", "os_version", "arch"}
ENROLL_KEYS = {"challenge_id", "candidate", "app_id", "public_key", "alg"}


class ValidationError(ValueError):
    """Request payload does not conform to protocol v1."""


def _object_pairs(pairs):
    obj: dict = {}
    for key, value in pairs:
        if key in obj:
            raise ValidationError("duplicate json key")
        obj[key] = value
    return obj


def _reject_constant(value):
    raise ValidationError("non-finite number")


def parse_json_strict(raw: bytes) -> dict:
    """Parse UTF-8 JSON, rejecting duplicate keys and NaN/Infinity."""
    try:
        text = raw.decode("utf-8")
    except UnicodeDecodeError as exc:
        raise ValidationError("body is not utf-8") from exc
    try:
        value = json.loads(
            text,
            object_pairs_hook=_object_pairs,
            parse_constant=_reject_constant,
        )
    except ValidationError:
        raise
    except RecursionError as exc:
        raise ValidationError("body is too deeply nested") from exc
    except Exception as exc:
        raise ValidationError("body is not json") from exc
    if not isinstance(value, dict):
        raise ValidationError("body must be an object")
    return value


def _exact_keys(obj: dict, expected: set[str]) -> None:
    if set(obj) != expected:
        raise ValidationError("unexpected or missing keys")


def _string(
    obj: dict,
    key: str,
    *,
    min_len: int = 1,
    max_len: int,
    pattern: re.Pattern[str] | None = None,
) -> str:
    value = obj[key]
    if not isinstance(value, str):
        raise ValidationError(f"{key} must be a string")
    if not (min_len <= len(value) <= max_len):
        raise ValidationError(f"{key} length")
    if re.search(r"[\x00-\x1f\x7f]", value):
        raise ValidationError(f"{key} control characters")
    if pattern is not None and not pattern.fullmatch(value):
        raise ValidationError(f"{key} format")
    return value


def _int(obj: dict, key: str, *, minimum: int, maximum: int) -> int:
    value = obj[key]
    if isinstance(value, bool) or not isinstance(value, int):
        raise ValidationError(f"{key} must be an integer")
    if not (minimum <= value <= maximum):
        raise ValidationError(f"{key} range")
    return value


def canonical_uuid(value: str) -> str:
    try:
        parsed = uuid.UUID(value)
    except (ValueError, AttributeError) as exc:
        raise ValidationError("invalid uuid") from exc
    if str(parsed) != value:
        raise ValidationError("uuid must be lowercase and hyphenated")
    return value


def parse_occurred_at(value: str, *, now: datetime) -> str:
    if not _RFC3339_RE.fullmatch(value):
        raise ValidationError("occurred_at format")
    try:
        parsed = datetime.fromisoformat(value)
    except ValueError as exc:
        raise ValidationError("occurred_at format") from exc
    if parsed.tzinfo is None:
        raise ValidationError("occurred_at must be utc")
    parsed = parsed.astimezone(UTC)
    if parsed > now + timedelta(minutes=5):
        raise ValidationError("occurred_at in the future")
    if parsed < now - timedelta(days=90):
        raise ValidationError("occurred_at too old")
    return value


def validate_challenge_request(obj: dict) -> dict:
    _exact_keys(obj, CHALLENGE_KEYS)
    app_id = _string(obj, "app_id", max_len=32)
    if app_id not in APP_IDS:
        raise ValidationError("app_id")
    os_name = _string(obj, "os_name", max_len=16)
    if os_name not in OS_NAMES or APP_IDS[app_id] != os_name:
        raise ValidationError("os_name")
    os_version = _string(obj, "os_version", max_len=64, pattern=_OS_VERSION_RE)
    arch = _string(obj, "arch", max_len=16)
    if arch not in ARCHES:
        raise ValidationError("arch")
    return {
        "app_id": app_id,
        "os_name": os_name,
        "os_version": os_version,
        "arch": arch,
    }


def validate_enroll_request(obj: dict) -> dict:
    _exact_keys(obj, ENROLL_KEYS)
    challenge_id = _string(obj, "challenge_id", min_len=16, max_len=64)
    if not re.fullmatch(r"[0-9a-f]{16,64}", challenge_id):
        raise ValidationError("challenge_id")
    candidate = _string(
        obj, "candidate", min_len=1, max_len=64, pattern=_CANDIDATE_RE
    )
    app_id = _string(obj, "app_id", max_len=32)
    if app_id not in APP_IDS:
        raise ValidationError("app_id")
    public_key = _string(obj, "public_key", min_len=80, max_len=120)
    if not re.fullmatch(r"[A-Za-z0-9_-]+", public_key) or "=" in public_key:
        raise ValidationError("public_key")
    alg = _string(obj, "alg", max_len=8)
    if alg != "p256":
        raise ValidationError("alg")
    return {
        "challenge_id": challenge_id,
        "candidate": candidate,
        "app_id": app_id,
        "public_key": public_key,
        "alg": alg,
    }


def _validate_frame(obj: object, index: int) -> dict:
    if not isinstance(obj, dict):
        raise ValidationError(f"stack[{index}] must be an object")
    if set(obj) != STACK_KEYS:
        raise ValidationError(f"stack[{index}] keys")
    module = _string(obj, "module", min_len=0, max_len=200)
    symbol = _string(obj, "symbol", min_len=0, max_len=300)
    file = _string(obj, "file", min_len=0, max_len=400)
    line = _int(obj, "line", minimum=0, maximum=10_000_000)
    in_app = obj["in_app"]
    if not isinstance(in_app, bool):
        raise ValidationError(f"stack[{index}].in_app")
    return {
        "module": module,
        "symbol": symbol,
        "file": file,
        "line": line,
        "in_app": in_app,
    }


def validate_report(obj: dict, *, now: datetime) -> dict:
    _exact_keys(obj, REPORT_KEYS)
    if _int(obj, "schema_version", minimum=1, maximum=1) != 1:
        raise ValidationError("schema_version")

    report_id = canonical_uuid(_string(obj, "report_id", max_len=36))
    occurred_at = parse_occurred_at(
        _string(obj, "occurred_at", max_len=40), now=now
    )

    kind = _string(obj, "kind", max_len=16)
    if kind not in KINDS:
        raise ValidationError("kind")

    app_version = _string(
        obj, "app_version", max_len=64, pattern=_APP_VERSION_RE
    )
    app_build = _string(obj, "app_build", max_len=64, pattern=_APP_BUILD_RE)

    os_name = _string(obj, "os_name", max_len=16)
    if os_name not in OS_NAMES:
        raise ValidationError("os_name")
    os_version = _string(
        obj, "os_version", max_len=64, pattern=_OS_VERSION_RE
    )
    arch = _string(obj, "arch", max_len=16)
    if arch not in ARCHES:
        raise ValidationError("arch")
    locale = _string(obj, "locale", max_len=35, pattern=_LOCALE_RE)

    cue_kind = _string(obj, "cue_kind", max_len=16)
    if cue_kind not in CUE_KINDS:
        raise ValidationError("cue_kind")

    error_code = _string(
        obj, "error_code", max_len=64, pattern=_ERROR_CODE_RE
    )

    stack_raw = obj["stack"]
    if not isinstance(stack_raw, list):
        raise ValidationError("stack must be an array")
    if len(stack_raw) > STACK_MAX:
        raise ValidationError("stack too deep")
    stack = [_validate_frame(frame, i) for i, frame in enumerate(stack_raw)]

    uptime_s = _int(obj, "uptime_s", minimum=0, maximum=315_360_000)
    session_id = canonical_uuid(_string(obj, "session_id", max_len=36))
    consent_version = _int(obj, "consent_version", minimum=1, maximum=100)
    if consent_version != 1:
        raise ValidationError("consent_version")

    return {
        "schema_version": 1,
        "report_id": report_id,
        "occurred_at": occurred_at,
        "kind": kind,
        "app_version": app_version,
        "app_build": app_build,
        "os_name": os_name,
        "os_version": os_version,
        "arch": arch,
        "locale": locale,
        "cue_kind": cue_kind,
        "error_code": error_code,
        "stack": stack,
        "uptime_s": uptime_s,
        "session_id": session_id,
        "consent_version": consent_version,
    }


def is_nonce(value: str) -> bool:
    return bool(_NONCE_RE.fullmatch(value))


def is_idempotency_key(value: str) -> bool:
    return bool(_IDEM_RE.fullmatch(value))


def is_key_id(value: str) -> bool:
    return bool(_KEY_ID_RE.fullmatch(value))


def is_timestamp(value: str) -> bool:
    return bool(_TS_RE.fullmatch(value))


def is_signature(value: str) -> bool:
    return bool(_SIG_RE.fullmatch(value))
