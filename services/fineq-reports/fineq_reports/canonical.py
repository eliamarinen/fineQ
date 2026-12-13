"""Canonical signing strings, exactly as defined by PROTOCOL.md.

Every line, including the last one, ends with a single LF.  Values are
inserted verbatim: callers are responsible for passing already-validated
lowercase hex / base64url / decimal values.
"""

from __future__ import annotations

DEFAULT_PUBLIC_HOST = "reports.fineq.puriteum.com"


def _lines(*values: object) -> bytes:
    return ("".join(f"{value}\n" for value in values)).encode("ascii")


def enroll_string(
    challenge_id: str,
    candidate: str,
    public_key_b64url: str,
    *,
    host: str = DEFAULT_PUBLIC_HOST,
) -> bytes:
    return _lines(
        "FQ1",
        "POST",
        host,
        "/v1/enroll",
        challenge_id,
        candidate,
        public_key_b64url,
    )


def report_string(
    body_sha256_b64url: str,
    install_id: str,
    key_id: str,
    ts: int | str,
    nonce: str,
    seq: int | str,
    idempotency_key: str,
    *,
    host: str = DEFAULT_PUBLIC_HOST,
) -> bytes:
    return _lines(
        "FQ1",
        "POST",
        host,
        "/v1/reports",
        body_sha256_b64url,
        install_id,
        key_id,
        ts,
        nonce,
        seq,
        idempotency_key,
    )
