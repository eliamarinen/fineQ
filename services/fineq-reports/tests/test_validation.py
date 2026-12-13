import json
import uuid
from datetime import UTC, datetime, timedelta

import pytest

from fineq_reports import validation

NOW = datetime(2026, 12, 13, 12, 0, 0, tzinfo=UTC)


def valid_payload() -> dict:
    return {
        "schema_version": 1,
        "report_id": str(uuid.uuid4()),
        "occurred_at": (NOW - timedelta(seconds=5))
        .isoformat(timespec="seconds")
        .replace("+00:00", "Z"),
        "kind": "crash",
        "app_version": "0.1.0",
        "app_build": "1",
        "os_name": "macos",
        "os_version": "13.0",
        "arch": "arm64",
        "locale": "en-US",
        "cue_kind": "audio",
        "error_code": "ENGINE_FAULTED",
        "stack": [
            {
                "module": "FineQ",
                "symbol": "FineQEngine.start()",
                "file": "Engine.swift",
                "line": 42,
                "in_app": True,
            }
        ],
        "uptime_s": 12,
        "session_id": str(uuid.uuid4()),
        "consent_version": 1,
    }


def test_valid_report_passes():
    parsed = validation.validate_report(valid_payload(), now=NOW)
    assert parsed["kind"] == "crash"
    assert parsed["stack"][0]["line"] == 42


def test_unknown_top_level_key_rejected():
    payload = valid_payload()
    payload["message"] = "hello"
    with pytest.raises(validation.ValidationError):
        validation.validate_report(payload, now=NOW)


def test_unknown_stack_key_rejected():
    payload = valid_payload()
    payload["stack"][0]["extra"] = "x"
    with pytest.raises(validation.ValidationError):
        validation.validate_report(payload, now=NOW)


def test_stack_cap_is_40():
    payload = valid_payload()
    frame = payload["stack"][0]
    payload["stack"] = [dict(frame) for _ in range(40)]
    validation.validate_report(payload, now=NOW)
    payload["stack"].append(dict(frame))
    with pytest.raises(validation.ValidationError):
        validation.validate_report(payload, now=NOW)


@pytest.mark.parametrize(
    "field,value",
    [
        ("kind", "panic"),
        ("cue_kind", "video"),
        ("os_name", "linux"),
        ("arch", "ppc"),
        ("error_code", "engine_faulted"),
        ("consent_version", 2),
        ("schema_version", 2),
    ],
)
def test_enum_and_version_rejections(field, value):
    payload = valid_payload()
    payload[field] = value
    with pytest.raises(validation.ValidationError):
        validation.validate_report(payload, now=NOW)


def test_uuid_must_be_lowercase_hyphenated():
    payload = valid_payload()
    payload["report_id"] = payload["report_id"].upper()
    with pytest.raises(validation.ValidationError):
        validation.validate_report(payload, now=NOW)


def test_control_characters_rejected():
    payload = valid_payload()
    payload["locale"] = "en\nUS"
    with pytest.raises(validation.ValidationError):
        validation.validate_report(payload, now=NOW)


def test_occurred_at_must_be_recent_utc():
    payload = valid_payload()
    payload["occurred_at"] = "2026-12-13T12:00:00+01:00"
    with pytest.raises(validation.ValidationError):
        validation.validate_report(payload, now=NOW)
    payload["occurred_at"] = "2027-01-01T00:00:00Z"
    with pytest.raises(validation.ValidationError):
        validation.validate_report(payload, now=NOW)


def test_duplicate_json_keys_rejected():
    raw = b'{"schema_version":1,"schema_version":1}'
    with pytest.raises(validation.ValidationError):
        validation.parse_json_strict(raw)


def test_non_object_and_invalid_json_rejected():
    for raw in (b"[]", b"null", b"{", b"\xff"):
        with pytest.raises(validation.ValidationError):
            validation.parse_json_strict(raw)


def test_nan_rejected():
    with pytest.raises(validation.ValidationError):
        validation.parse_json_strict(b'{"a":NaN}')


def test_bool_is_not_an_integer():
    payload = valid_payload()
    payload["stack"][0]["line"] = True
    with pytest.raises(validation.ValidationError):
        validation.validate_report(payload, now=NOW)


def test_oversized_strings_rejected():
    payload = valid_payload()
    payload["app_version"] = "1" * 65
    with pytest.raises(validation.ValidationError):
        validation.validate_report(payload, now=NOW)


def test_challenge_request_consistency():
    ok = {
        "app_id": "fineq-macos",
        "os_name": "macos",
        "os_version": "14.2",
        "arch": "arm64",
    }
    assert validation.validate_challenge_request(ok)["app_id"] == "fineq-macos"
    bad = dict(ok, os_name="windows")
    with pytest.raises(validation.ValidationError):
        validation.validate_challenge_request(bad)


def test_enroll_candidate_is_hex_and_alg_is_p256():
    base = {
        "challenge_id": "0123456789abcdef0123456789abcdef",
        "candidate": "a1b2",
        "app_id": "fineq-macos",
        "public_key": "A" * 87,
        "alg": "p256",
    }
    assert validation.validate_enroll_request(base)["candidate"] == "a1b2"
    with pytest.raises(validation.ValidationError):
        validation.validate_enroll_request(dict(base, candidate="A1B2"))
    with pytest.raises(validation.ValidationError):
        validation.validate_enroll_request(dict(base, alg="p384"))


def test_report_json_serializes():
    json.dumps(valid_payload())
