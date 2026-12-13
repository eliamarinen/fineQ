"""HTTP API implementing fineQ anonymous reporting protocol v1."""

from __future__ import annotations

import ipaddress
import logging
import re
import secrets
import threading
import time
import uuid
from contextlib import asynccontextmanager
from datetime import UTC, datetime

from fastapi import FastAPI, Request
from fastapi.responses import JSONResponse, PlainTextResponse

from . import canonical, crypto, db, redaction, validation
from .config import Settings
from .ratelimit import RateLimiter

_SECURITY_HEADERS = {
    "Cache-Control": "no-store",
    "X-Content-Type-Options": "nosniff",
    "Referrer-Policy": "no-referrer",
}
_UUID_RE = re.compile(
    r"^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$"
)

_log = logging.getLogger("fineq_reports")


class ApiError(Exception):
    def __init__(
        self,
        status: int,
        code: str,
        headers: dict[str, str] | None = None,
    ) -> None:
        super().__init__(code)
        self.status = status
        self.code = code
        self.headers = headers or {}


def _error(status: int, code: str, headers: dict[str, str] | None = None):
    return JSONResponse(
        {"error": code},
        status_code=status,
        headers={**_SECURITY_HEADERS, **(headers or {})},
    )


def _ok(payload: dict, status: int = 200):
    return JSONResponse(
        payload, status_code=status, headers=_SECURITY_HEADERS
    )


def _clock() -> datetime:
    return datetime.now(UTC)


def _client_ip(request: Request) -> str:
    """Best-effort client address for rate limiting only (never stored)."""
    forwarded = request.headers.get("x-forwarded-for", "")
    candidate = forwarded.split(",", 1)[0].strip() if forwarded else ""
    if not candidate and request.client is not None:
        candidate = request.client.host or ""
    if len(candidate) > 64:
        return "invalid"
    candidate = candidate.strip("[]")
    try:
        ipaddress.ip_address(candidate)
    except ValueError:
        return "invalid"
    return candidate


def _rate(
    limiter: RateLimiter,
    key: str,
    *,
    limit: int,
    window_s: float,
) -> None:
    if not limiter.hit(key, limit=limit, window_s=window_s):
        raise ApiError(
            429,
            "rate_limited",
            {"Retry-After": str(max(1, int(window_s)))},
        )


def _require_json(request: Request) -> None:
    content_type = request.headers.get("content-type", "")
    if content_type and not content_type.lower().startswith(
        "application/json"
    ):
        raise ApiError(415, "unsupported_media_type")


async def _read_body(request: Request, limit: int) -> bytes:
    content_length = request.headers.get("content-length")
    if content_length:
        try:
            declared = int(content_length)
        except ValueError as exc:
            raise ApiError(400, "bad_request") from exc
        if declared < 0 or declared > limit:
            raise ApiError(413, "body_too_large")
    chunks: list[bytes] = []
    total = 0
    async for chunk in request.stream():
        total += len(chunk)
        if total > limit:
            raise ApiError(413, "body_too_large")
        chunks.append(chunk)
    return b"".join(chunks)


def _cleanup_loop(
    store: db.Store,
    limiter: RateLimiter,
    settings: Settings,
    stop: threading.Event,
) -> None:
    while not stop.is_set():
        try:
            store.cleanup(retention_days=settings.retention_days)
            limiter.prune()
        except Exception:  # noqa: BLE001 - maintenance must not kill requests
            _log.warning("maintenance cycle failed", exc_info=True)
        stop.wait(max(60, settings.cleanup_interval_s))


def create_app(settings: Settings | None = None) -> FastAPI:
    settings = settings or Settings.from_env()
    store = db.Store(settings.db_path)
    store.init()
    limiter = RateLimiter()

    @asynccontextmanager
    async def lifespan(_app: FastAPI):
        stop = threading.Event()
        thread = None
        if settings.cleanup_interval_s > 0:
            thread = threading.Thread(
                target=_cleanup_loop,
                args=(store, limiter, settings, stop),
                name="fineq-reports-maintenance",
                daemon=True,
            )
            thread.start()
        try:
            yield
        finally:
            stop.set()
            if thread is not None:
                thread.join(timeout=2)

    app = FastAPI(
        title="fineQ reports",
        version="1.0.0",
        docs_url=None,
        redoc_url=None,
        openapi_url=None,
        lifespan=lifespan,
    )
    app.state.settings = settings
    app.state.store = store
    app.state.limiter = limiter

    @app.exception_handler(ApiError)
    async def _api_error_handler(_request: Request, exc: ApiError):
        return _error(exc.status, exc.code, exc.headers)

    @app.exception_handler(validation.ValidationError)
    async def _validation_handler(_request: Request, _exc: Exception):
        return _error(400, "invalid_request")

    @app.get("/health")
    @app.get("/v1/health")
    async def health():
        return PlainTextResponse("ok\n", headers=_SECURITY_HEADERS)

    @app.post("/v1/enroll/challenge")
    async def enroll_challenge(request: Request):
        ip_key = limiter.key_for(_client_ip(request))
        _rate(
            limiter,
            f"enroll-challenge:10m:{ip_key}",
            limit=settings.enroll_per_ip_per_10m,
            window_s=600,
        )
        _rate(
            limiter,
            f"enroll-challenge:1d:{ip_key}",
            limit=settings.enroll_per_ip_per_day,
            window_s=86_400,
        )
        _require_json(request)
        raw = await _read_body(request, min(settings.body_max_bytes, 16 * 1024))
        payload = validation.validate_challenge_request(
            validation.parse_json_strict(raw)
        )

        now = time.time()
        challenge_id = secrets.token_hex(16)
        expires_at = int(now) + settings.challenge_ttl_s
        store.create_challenge(
            challenge_id=challenge_id,
            app_id=payload["app_id"],
            os_name=payload["os_name"],
            os_version=payload["os_version"],
            arch=payload["arch"],
            difficulty=settings.pow_difficulty,
            created_at=int(now),
            expires_at=expires_at,
        )
        return _ok(
            {
                "challenge_id": challenge_id,
                "difficulty": settings.pow_difficulty,
                "expires_at": expires_at,
                "server_time": db.iso_utc(_clock()),
            }
        )

    @app.post("/v1/enroll")
    async def enroll(request: Request):
        ip_key = limiter.key_for(_client_ip(request))
        _rate(
            limiter,
            f"enroll:10m:{ip_key}",
            limit=settings.enroll_per_ip_per_10m,
            window_s=600,
        )
        _rate(
            limiter,
            f"enroll:1d:{ip_key}",
            limit=settings.enroll_per_ip_per_day,
            window_s=86_400,
        )
        _require_json(request)
        raw = await _read_body(request, min(settings.body_max_bytes, 16 * 1024))
        payload = validation.validate_enroll_request(
            validation.parse_json_strict(raw)
        )

        challenge = store.fetch_challenge(payload["challenge_id"])
        now = int(time.time())
        if (
            challenge is None
            or challenge["used_at"] is not None
            or int(challenge["expires_at"]) <= now
            or challenge["app_id"] != payload["app_id"]
        ):
            raise ApiError(409, "challenge_unavailable")

        if not crypto.pow_ok(
            payload["challenge_id"],
            payload["candidate"],
            int(challenge["difficulty"]),
        ):
            raise ApiError(400, "invalid_pow")

        try:
            crypto.load_public_key(payload["public_key"])
            key_id = crypto.key_id_for(payload["public_key"])
        except crypto.CryptoError as exc:
            raise ApiError(400, "invalid_public_key") from exc

        signature = request.headers.get("x-fq-sig", "")
        if not validation.is_signature(signature):
            raise ApiError(401, "invalid_signature")
        proof = canonical.enroll_string(
            payload["challenge_id"],
            payload["candidate"],
            payload["public_key"],
            host=settings.public_host,
        )
        if not crypto.verify_p256(payload["public_key"], proof, signature):
            raise ApiError(401, "invalid_signature")

        install_id = str(uuid.uuid4())
        created_at = db.iso_utc(_clock())
        try:
            store.complete_enrollment(
                challenge_id=payload["challenge_id"],
                now=now,
                install_id=install_id,
                app_id=payload["app_id"],
                key_id=key_id,
                public_key=payload["public_key"],
                created_at=created_at,
            )
        except db.ChallengeError as exc:
            raise ApiError(409, "challenge_unavailable") from exc
        except db.DuplicateKeyError as exc:
            raise ApiError(409, "key_already_enrolled") from exc

        return _ok(
            {
                "install_id": install_id,
                "key_id": key_id,
                "server_time": db.iso_utc(_clock()),
            }
        )

    @app.post("/v1/reports")
    async def submit_report(request: Request):
        ip_key = limiter.key_for(_client_ip(request))
        _rate(
            limiter,
            f"report-ip:1m:{ip_key}",
            limit=settings.reports_per_ip_per_min,
            window_s=60,
        )
        _rate(
            limiter,
            f"report-ip:1d:{ip_key}",
            limit=settings.reports_per_ip_per_day,
            window_s=86_400,
        )
        _require_json(request)
        raw = await _read_body(request, settings.body_max_bytes)

        install_id = request.headers.get("x-fq-install", "")
        key_id = request.headers.get("x-fq-key-id", "")
        ts_raw = request.headers.get("x-fq-ts", "")
        nonce = request.headers.get("x-fq-nonce", "")
        seq_raw = request.headers.get("x-fq-seq", "")
        idempotency_key = request.headers.get("idempotency-key", "")
        signature = request.headers.get("x-fq-sig", "")

        if not (
            _UUID_RE.fullmatch(install_id)
            and validation.is_key_id(key_id)
            and validation.is_timestamp(ts_raw)
            and validation.is_nonce(nonce)
            and validation.is_timestamp(seq_raw)
            and validation.is_idempotency_key(idempotency_key)
            and validation.is_signature(signature)
        ):
            raise ApiError(400, "bad_request")

        ts = int(ts_raw)
        seq = int(seq_raw)
        now = _clock()
        if ts_raw != str(ts) or seq_raw != str(seq) or seq < 1:
            raise ApiError(400, "bad_request")
        if abs(int(now.timestamp()) - ts) > settings.timestamp_skew_s:
            raise ApiError(401, "stale_timestamp")

        key_row = store.get_active_key(install_id, key_id)
        if key_row is None:
            raise ApiError(401, "unknown_install")
        if (
            key_row["install_revoked_at"] is not None
            or key_row["key_revoked_at"] is not None
        ):
            raise ApiError(403, "revoked")

        body_sha = crypto.sha256_b64url(raw)
        signed = canonical.report_string(
            body_sha,
            install_id,
            key_id,
            ts,
            nonce,
            seq,
            idempotency_key,
            host=settings.public_host,
        )
        if not crypto.verify_p256(key_row["public_key"], signed, signature):
            raise ApiError(401, "invalid_signature")

        _rate(
            limiter,
            f"report-install:1m:{install_id}",
            limit=settings.reports_per_install_per_min,
            window_s=60,
        )
        _rate(
            limiter,
            f"report-install:1d:{install_id}",
            limit=settings.reports_per_install_per_day,
            window_s=86_400,
        )

        report = validation.validate_report(
            validation.parse_json_strict(raw), now=now
        )
        report["stack"] = [
            redaction.redact_frame(frame) for frame in report["stack"]
        ]
        report["_id"] = str(uuid.uuid4())

        try:
            report_id, _duplicate = store.record_report(
                install_id=install_id,
                key_id=key_id,
                report=report,
                body_sha256=body_sha,
                idempotency_key=idempotency_key,
                nonce=nonce,
                seq=seq,
                now_epoch=int(now.timestamp()),
                now_iso=db.iso_utc(now),
                max_seq_gap=settings.max_seq_gap,
            )
        except db.ReplayError as exc:
            raise ApiError(409, "replay") from exc
        except db.SequenceError as exc:
            raise ApiError(409, "sequence") from exc
        except db.IdempotencyConflict as exc:
            raise ApiError(409, "idempotency_conflict") from exc
        except db.DuplicateReportError as exc:
            raise ApiError(409, "duplicate_report") from exc

        return _ok({"id": report_id}, status=202)

    return app


def serve(settings: Settings | None = None) -> None:
    import uvicorn

    settings = settings or Settings.from_env()
    app = create_app(settings)
    uvicorn.run(
        app,
        host=settings.bind_host,
        port=settings.bind_port,
        access_log=False,
        log_level="warning",
        proxy_headers=False,
        server_header=False,
        timeout_keep_alive=10,
        limit_concurrency=200,
    )
