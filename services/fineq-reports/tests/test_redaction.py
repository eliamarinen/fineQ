from fineq_reports.redaction import (
    REDACTED,
    UNKNOWN,
    redact_file,
    redact_frame,
    redact_text,
)


def frame(**overrides):
    base = {
        "module": "FineQ",
        "symbol": "FineQEngine.start()",
        "file": "Engine.swift",
        "line": 10,
        "in_app": True,
    }
    base.update(overrides)
    return base


def test_benign_frame_is_kept():
    result = redact_frame(frame())
    assert result == frame()


def test_paths_are_reduced_to_basename():
    assert redact_file("/Users/alice/Library/Logs/FineQ/engine.log") == "engine.log"
    assert redact_file(r"C:\Users\bob\AppData\Local\FineQ\crash.dmp") == "crash.dmp"
    assert redact_file("~/Documents/show.fineq") == "show.fineq"
    assert redact_file("../../secret.txt") == "secret.txt"


def test_url_in_file_is_redacted():
    assert redact_file("https://example.com/a/b") == REDACTED


def test_query_and_fragment_are_dropped():
    assert redact_file("src/Engine.swift?token=abc#L10") == "Engine.swift"


def test_token_in_file_is_redacted():
    assert redact_file("sk-abcdefghijklmnop1234") == REDACTED
    assert redact_file("ghp_abcdefghijklmnopqrstuvwxyz0123456789") == REDACTED


def test_path_in_symbol_is_redacted():
    assert redact_text("/Users/alice/private.swift", limit=160) == REDACTED
    assert redact_text(r"C:\Users\alice\private.swift", limit=160) == REDACTED


def test_url_and_hostname_in_symbol_are_redacted():
    assert redact_text("https://example.com/x", limit=160) == REDACTED
    assert redact_text("api.example.com", limit=160) == REDACTED
    assert redact_text("a.b.example.co.uk", limit=160) == REDACTED


def test_email_and_bearer_redacted():
    assert redact_text("alice@example.com", limit=160) == REDACTED
    assert redact_text("Bearer abcdefghijklmnop", limit=160) == REDACTED


def test_long_hex_redacted():
    assert redact_text("0123456789abcdef0123456789abcdef", limit=160) == REDACTED


def test_control_chars_stripped():
    assert redact_text("FineQ\x00Engine", limit=80) == "FineQEngine"


def test_empty_values_become_unknown():
    assert redact_text("", limit=80) == UNKNOWN
    assert redact_file("", limit=120) == UNKNOWN


def test_truncation_limits():
    assert len(redact_text("Z" * 500, limit=80)) == 80
    assert len(redact_file("Z" * 500, limit=120)) == 120


def test_frame_only_returns_approved_fields():
    dirty = frame(extra="drop me")
    result = redact_frame(dirty)
    assert set(result) == {"module", "symbol", "file", "line", "in_app"}
    assert "extra" not in result
