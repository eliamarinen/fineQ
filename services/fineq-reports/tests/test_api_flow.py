import json
import secrets
import time
import uuid
from datetime import UTC, datetime

from fastapi.testclient import TestClient

from fineq_reports import canonical
from fineq_reports.api import create_app
from fineq_reports.config import Settings
from fineq_reports.db import Store

from .helpers import make_key, sha256_b64, sign, solve_pow

HOST = "reports.fineq.puriteum.com"


def make_settings(tmp_path) -> Settings:
    return Settings(
        db_path=str(tmp_path / "reports.sqlite"),
        pow_difficulty=8,
        challenge_ttl_s=600,
        cleanup_interval_s=0,
        enroll_per_ip_per_10m=10_000,
        enroll_per_ip_per_day=10_000,
        reports_per_ip_per_min=10_000,
        reports_per_ip_per_day=10_000,
        reports_per_install_per_min=10_000,
        reports_per_install_per_day=10_000,
    )


def challenge(client: TestClient) -> dict:
    response = client.post(
        "/v1/enroll/challenge",
        json={
            "app_id": "fineq-macos",
            "os_name": "macos",
            "os_version": "14.2",
            "arch": "arm64",
        },
    )
    assert response.status_code == 200, response.text
    return response.json()


def enroll(client: TestClient, private, public: str) -> dict:
    issued = challenge(client)
    candidate = solve_pow(issued["challenge_id"], issued["difficulty"])
    proof = canonical.enroll_string(
        issued["challenge_id"], candidate, public, host=HOST
    )
    response = client.post(
        "/v1/enroll",
        json={
            "challenge_id": issued["challenge_id"],
            "candidate": candidate,
            "app_id": "fineq-macos",
            "public_key": public,
            "alg": "p256",
        },
        headers={"X-FQ-Sig": sign(private, proof)},
    )
    assert response.status_code == 200, response.text
    return response.json()


def report_payload() -> dict:
    now = datetime.now(UTC)
    return {
        "schema_version": 1,
        "report_id": str(uuid.uuid4()),
        "occurred_at": now.isoformat(timespec="seconds").replace("+00:00", "Z"),
        "kind": "crash",
        "app_version": "0.1.0",
        "app_build": "1",
        "os_name": "macos",
        "os_version": "14.2",
        "arch": "arm64",
        "locale": "en-US",
        "cue_kind": "audio",
        "error_code": "ENGINE_FAULTED",
        "stack": [
            {
                "module": "FineQ",
                "symbol": "FineQEngine.start()",
                "file": "/Users/alice/Library/Logs/App.swift",
                "line": 42,
                "in_app": True,
            },
            {
                "module": "FineQ",
                "symbol": "leak sk-abcdefghijklmnop1234",
                "file": r"C:\Users\bob\secret\Engine.swift",
                "line": 7,
                "in_app": False,
            },
        ],
        "uptime_s": 12,
        "session_id": str(uuid.uuid4()),
        "consent_version": 1,
    }


def signed_report(
    client: TestClient,
    private,
    install_id: str,
    key_id: str,
    body: bytes,
    *,
    seq: int,
    nonce: str | None = None,
    idempotency_key: str | None = None,
):
    ts = int(time.time())
    nonce = nonce or secrets.token_urlsafe(16)
    idempotency_key = idempotency_key or str(uuid.uuid4())
    signature = sign(
        private,
        canonical.report_string(
            sha256_b64(body),
            install_id,
            key_id,
            ts,
            nonce,
            seq,
            idempotency_key,
            host=HOST,
        ),
    )
    headers = {
        "X-FQ-Install": install_id,
        "X-FQ-Key-Id": key_id,
        "X-FQ-Ts": str(ts),
        "X-FQ-Nonce": nonce,
        "X-FQ-Seq": str(seq),
        "Idempotency-Key": idempotency_key,
        "X-FQ-Sig": signature,
    }
    return client.post("/v1/reports", content=body, headers=headers)


def test_health_and_full_protocol_flow(tmp_path):
    settings = make_settings(tmp_path)
    private, public = make_key()
    app = create_app(settings)
    with TestClient(app) as client:
        health = client.get("/health")
        assert health.status_code == 200
        assert health.text == "ok\n"
        assert health.headers["cache-control"] == "no-store"

        enrolled = enroll(client, private, public)
        install_id = enrolled["install_id"]
        key_id = enrolled["key_id"]

        # Timestamp headers must use canonical decimal (no leading zeros).
        noncanonical_ts = "0" + str(int(time.time()))
        response = client.post(
            "/v1/reports",
            content=b"{}",
            headers={
                "X-FQ-Install": install_id,
                "X-FQ-Key-Id": key_id,
                "X-FQ-Ts": noncanonical_ts,
                "X-FQ-Nonce": secrets.token_urlsafe(16),
                "X-FQ-Seq": "1",
                "Idempotency-Key": str(uuid.uuid4()),
                "X-FQ-Sig": "A" * 86,
            },
        )
        assert response.status_code == 400

        payload = report_payload()
        body = json.dumps(payload, separators=(",", ":")).encode("utf-8")
        idem1 = str(uuid.uuid4())
        first = signed_report(
            client,
            private,
            install_id,
            key_id,
            body,
            seq=1,
            idempotency_key=idem1,
        )
        assert first.status_code == 202, first.text
        first_id = first.json()["id"]

        # Same idempotency key (even with a fresh nonce/ts) returns same id.
        retry = signed_report(
            client,
            private,
            install_id,
            key_id,
            body,
            seq=1,
            idempotency_key=idem1,
        )
        assert retry.status_code == 202
        assert retry.json()["id"] == first_id

        # Sequence must advance for a genuinely new report.
        body2 = json.dumps(report_payload(), separators=(",", ":")).encode()
        second = signed_report(
            client, private, install_id, key_id, body2, seq=2
        )
        assert second.status_code == 202, second.text
        assert second.json()["id"] != first_id

        # Replaying nonce is rejected even with a new idempotency key.
        body3 = json.dumps(report_payload(), separators=(",", ":")).encode()
        nonce = secrets.token_urlsafe(16)
        third = signed_report(
            client,
            private,
            install_id,
            key_id,
            body3,
            seq=3,
            nonce=nonce,
        )
        assert third.status_code == 202, third.text
        body4 = json.dumps(report_payload(), separators=(",", ":")).encode()
        replay = signed_report(
            client,
            private,
            install_id,
            key_id,
            body4,
            seq=4,
            nonce=nonce,
        )
        assert replay.status_code == 409
        assert replay.json()["error"] == "replay"

        # Old sequence numbers are rejected.
        body5 = json.dumps(report_payload(), separators=(",", ":")).encode()
        old_seq = signed_report(
            client, private, install_id, key_id, body5, seq=1
        )
        assert old_seq.status_code == 409
        assert old_seq.json()["error"] == "sequence"

        # A stale timestamp is rejected before signature verification.
        stale_ts = int(time.time()) - 10_000
        stale_sig = sign(
            private,
            canonical.report_string(
                sha256_b64(body),
                install_id,
                key_id,
                stale_ts,
                secrets.token_urlsafe(16),
                5,
                str(uuid.uuid4()),
                host=HOST,
            ),
        )
        stale = client.post(
            "/v1/reports",
            content=body,
            headers={
                "X-FQ-Install": install_id,
                "X-FQ-Key-Id": key_id,
                "X-FQ-Ts": str(stale_ts),
                "X-FQ-Nonce": secrets.token_urlsafe(16),
                "X-FQ-Seq": "5",
                "Idempotency-Key": str(uuid.uuid4()),
                "X-FQ-Sig": stale_sig,
            },
        )
        assert stale.status_code == 401
        assert stale.json()["error"] == "stale_timestamp"

        # A tampered signature is rejected.
        ts = int(time.time())
        nonce = secrets.token_urlsafe(16)
        idem = str(uuid.uuid4())
        good = sign(
            private,
            canonical.report_string(
                sha256_b64(body5), install_id, key_id, ts, nonce, 5, idem,
                host=HOST,
            ),
        )
        bad = ("A" if good[0] != "A" else "B") + good[1:]
        tampered = client.post(
            "/v1/reports",
            content=body5,
            headers={
                "X-FQ-Install": install_id,
                "X-FQ-Key-Id": key_id,
                "X-FQ-Ts": str(ts),
                "X-FQ-Nonce": nonce,
                "X-FQ-Seq": "5",
                "Idempotency-Key": idem,
                "X-FQ-Sig": bad,
            },
        )
        assert tampered.status_code == 401
        assert tampered.json()["error"] == "invalid_signature"

        # Stored reports contain redacted stack values only.
        stored = Store(settings.db_path).get_report(first_id)
        assert stored is not None
        assert stored["stack"][0]["file"] == "App.swift"
        assert stored["stack"][1]["file"] == "Engine.swift"
        assert stored["stack"][1]["symbol"] == "[redacted]"
        assert "install_id" in stored

        # Revocation blocks further reports.
        Store(settings.db_path).revoke(install_id)
        body6 = json.dumps(report_payload(), separators=(",", ":")).encode()
        blocked = signed_report(
            client, private, install_id, key_id, body6, seq=6
        )
        assert blocked.status_code == 403
        assert blocked.json()["error"] == "revoked"


def test_idempotent_retry_returns_same_id(tmp_path):
    settings = make_settings(tmp_path)
    private, public = make_key()
    with TestClient(create_app(settings)) as client:
        enrolled = enroll(client, private, public)
        payload = report_payload()
        body = json.dumps(payload, separators=(",", ":")).encode("utf-8")
        ts = int(time.time())
        nonce = secrets.token_urlsafe(16)
        idem = str(uuid.uuid4())
        signature = sign(
            private,
            canonical.report_string(
                sha256_b64(body),
                enrolled["install_id"],
                enrolled["key_id"],
                ts,
                nonce,
                1,
                idem,
                host=HOST,
            ),
        )
        headers = {
            "X-FQ-Install": enrolled["install_id"],
            "X-FQ-Key-Id": enrolled["key_id"],
            "X-FQ-Ts": str(ts),
            "X-FQ-Nonce": nonce,
            "X-FQ-Seq": "1",
            "Idempotency-Key": idem,
            "X-FQ-Sig": signature,
        }
        first = client.post("/v1/reports", content=body, headers=headers)
        second = client.post("/v1/reports", content=body, headers=headers)
        assert first.status_code == second.status_code == 202
        assert first.json()["id"] == second.json()["id"]


def test_bad_content_and_limits(tmp_path):
    settings = make_settings(tmp_path)
    with TestClient(create_app(settings)) as client:
        oversized = b'{"x":"' + b"a" * (20 * 1024) + b'"}'
        response = client.post(
            "/v1/enroll/challenge",
            content=oversized,
            headers={"Content-Type": "application/json"},
        )
        assert response.status_code == 413

        response = client.post(
            "/v1/enroll/challenge",
            content=b"{}",
            headers={"Content-Type": "text/plain"},
        )
        assert response.status_code == 415

        response = client.post(
            "/v1/enroll/challenge", content=b"{not json}"
        )
        assert response.status_code == 400

        oversized_report = b'{"x":"' + b"a" * (257 * 1024) + b'"}'
        response = client.post(
            "/v1/reports",
            content=oversized_report,
            headers={"Content-Type": "application/json"},
        )
        assert response.status_code == 413


def test_enroll_rejects_wrong_signature(tmp_path):
    settings = make_settings(tmp_path)
    with TestClient(create_app(settings)) as client:
        issued = challenge(client)
        candidate = solve_pow(issued["challenge_id"], issued["difficulty"])
        _private, public = make_key()
        proof = canonical.enroll_string(
            issued["challenge_id"], candidate, public, host=HOST
        )
        other_private, _ = make_key()
        response = client.post(
            "/v1/enroll",
            json={
                "challenge_id": issued["challenge_id"],
                "candidate": candidate,
                "app_id": "fineq-macos",
                "public_key": public,
                "alg": "p256",
            },
            headers={"X-FQ-Sig": sign(other_private, proof)},
        )
        assert response.status_code == 401
        assert response.json()["error"] == "invalid_signature"


def test_same_public_key_cannot_enroll_twice(tmp_path):
    settings = make_settings(tmp_path)
    private, public = make_key()
    with TestClient(create_app(settings)) as client:
        enroll(client, private, public)
        issued = challenge(client)
        candidate = solve_pow(issued["challenge_id"], issued["difficulty"])
        proof = canonical.enroll_string(
            issued["challenge_id"], candidate, public, host=HOST
        )
        response = client.post(
            "/v1/enroll",
            json={
                "challenge_id": issued["challenge_id"],
                "candidate": candidate,
                "app_id": "fineq-macos",
                "public_key": public,
                "alg": "p256",
            },
            headers={"X-FQ-Sig": sign(private, proof)},
        )
        assert response.status_code == 409
        assert response.json()["error"] == "key_already_enrolled"
