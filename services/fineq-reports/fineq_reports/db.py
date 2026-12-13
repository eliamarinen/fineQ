"""SQLite persistence for approved report fields only.

The database is the single source of truth and lives at
``/srv/fineq-reports/reports.sqlite``.  No raw client IP address, user agent
or request header is ever written here.
"""

from __future__ import annotations

import json
import os
import sqlite3
from collections.abc import Iterator
from contextlib import contextmanager
from datetime import UTC, datetime, timedelta
from pathlib import Path
from typing import Any

SCHEMA = """
CREATE TABLE IF NOT EXISTS install (
    id TEXT PRIMARY KEY,
    app_id TEXT NOT NULL,
    os_name TEXT NOT NULL,
    os_version TEXT NOT NULL,
    arch TEXT NOT NULL,
    created_at TEXT NOT NULL,
    last_seen_at TEXT,
    revoked_at TEXT,
    report_count INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE IF NOT EXISTS install_key (
    key_id TEXT PRIMARY KEY,
    install_id TEXT NOT NULL REFERENCES install(id) ON DELETE CASCADE,
    public_key TEXT NOT NULL,
    alg TEXT NOT NULL DEFAULT 'p256',
    created_at TEXT NOT NULL,
    revoked_at TEXT
);
CREATE INDEX IF NOT EXISTS install_key_install_idx
    ON install_key(install_id);

CREATE TABLE IF NOT EXISTS report (
    id TEXT PRIMARY KEY,
    install_id TEXT NOT NULL REFERENCES install(id) ON DELETE CASCADE,
    report_id TEXT NOT NULL,
    client_idempotency_key TEXT NOT NULL,
    body_sha256 TEXT NOT NULL,
    received_at TEXT NOT NULL,
    occurred_at TEXT NOT NULL,
    kind TEXT NOT NULL,
    app_version TEXT NOT NULL,
    app_build TEXT NOT NULL,
    os_name TEXT NOT NULL,
    os_version TEXT NOT NULL,
    arch TEXT NOT NULL,
    locale TEXT NOT NULL,
    cue_kind TEXT NOT NULL,
    error_code TEXT NOT NULL,
    stack_json TEXT NOT NULL,
    uptime_s INTEGER NOT NULL,
    session_id TEXT NOT NULL,
    consent_version INTEGER NOT NULL,
    UNIQUE(install_id, client_idempotency_key),
    UNIQUE(install_id, report_id)
);
CREATE INDEX IF NOT EXISTS report_received_idx ON report(received_at);
CREATE INDEX IF NOT EXISTS report_install_idx ON report(install_id, received_at);

CREATE TABLE IF NOT EXISTS seen_nonce (
    install_id TEXT NOT NULL,
    nonce TEXT NOT NULL,
    seen_at INTEGER NOT NULL,
    PRIMARY KEY (install_id, nonce)
);
CREATE INDEX IF NOT EXISTS seen_nonce_seen_idx ON seen_nonce(seen_at);

CREATE TABLE IF NOT EXISTS enroll_challenge (
    challenge_id TEXT PRIMARY KEY,
    app_id TEXT NOT NULL,
    os_name TEXT NOT NULL,
    os_version TEXT NOT NULL,
    arch TEXT NOT NULL,
    difficulty INTEGER NOT NULL,
    created_at INTEGER NOT NULL,
    expires_at INTEGER NOT NULL,
    used_at INTEGER
);
CREATE INDEX IF NOT EXISTS enroll_challenge_expires_idx
    ON enroll_challenge(expires_at);

CREATE TABLE IF NOT EXISTS report_counter (
    install_id TEXT PRIMARY KEY,
    last_seq INTEGER NOT NULL,
    updated_at INTEGER NOT NULL
);
"""


class StoreError(RuntimeError):
    """Base class for persistence-level protocol failures."""


class ChallengeError(StoreError):
    pass


class DuplicateKeyError(StoreError):
    pass


class ReplayError(StoreError):
    pass


class SequenceError(StoreError):
    pass


class IdempotencyConflict(StoreError):
    pass


class DuplicateReportError(StoreError):
    pass


def utc_now() -> datetime:
    return datetime.now(UTC)


def iso_utc(dt: datetime | None = None) -> str:
    dt = dt or utc_now()
    return dt.astimezone(UTC).isoformat(timespec="seconds").replace(
        "+00:00", "Z"
    )


class Store:
    def __init__(self, path: str | os.PathLike[str]) -> None:
        self.path = str(path)

    @contextmanager
    def connect(self) -> Iterator[sqlite3.Connection]:
        con = sqlite3.connect(
            self.path,
            timeout=15.0,
            isolation_level=None,
        )
        con.row_factory = sqlite3.Row
        con.execute("PRAGMA foreign_keys = ON")
        con.execute("PRAGMA busy_timeout = 15000")
        try:
            yield con
        finally:
            con.close()

    def init(self) -> None:
        directory = Path(self.path).parent
        directory.mkdir(parents=True, exist_ok=True)
        with self.connect() as con:
            con.execute("PRAGMA journal_mode = WAL")
            con.execute("PRAGMA synchronous = NORMAL")
            con.executescript(SCHEMA)
        try:
            os.chmod(self.path, 0o600)
        except OSError:
            pass

    # -- enrollment -----------------------------------------------------

    def create_challenge(
        self,
        challenge_id: str,
        app_id: str,
        os_name: str,
        os_version: str,
        arch: str,
        difficulty: int,
        created_at: int,
        expires_at: int,
    ) -> None:
        with self.connect() as con:
            con.execute(
                "INSERT INTO enroll_challenge"
                " (challenge_id, app_id, os_name, os_version, arch,"
                " difficulty, created_at, expires_at)"
                " VALUES (?, ?, ?, ?, ?, ?, ?, ?)",
                (
                    challenge_id,
                    app_id,
                    os_name,
                    os_version,
                    arch,
                    difficulty,
                    created_at,
                    expires_at,
                ),
            )

    def fetch_challenge(self, challenge_id: str) -> sqlite3.Row | None:
        with self.connect() as con:
            return con.execute(
                "SELECT * FROM enroll_challenge WHERE challenge_id = ?",
                (challenge_id,),
            ).fetchone()

    def complete_enrollment(
        self,
        *,
        challenge_id: str,
        now: int,
        install_id: str,
        app_id: str,
        key_id: str,
        public_key: str,
        created_at: str,
    ) -> None:
        """Consume the challenge and create install + key atomically."""
        with self.connect() as con:
            con.execute("BEGIN IMMEDIATE")
            try:
                challenge = con.execute(
                    "SELECT app_id, os_name, os_version, arch, expires_at,"
                    " used_at FROM enroll_challenge WHERE challenge_id = ?",
                    (challenge_id,),
                ).fetchone()
                if (
                    challenge is None
                    or challenge["used_at"] is not None
                    or int(challenge["expires_at"]) <= now
                    or challenge["app_id"] != app_id
                ):
                    raise ChallengeError("challenge unavailable")
                consumed = con.execute(
                    "UPDATE enroll_challenge SET used_at = ?"
                    " WHERE challenge_id = ? AND used_at IS NULL",
                    (now, challenge_id),
                )
                if consumed.rowcount != 1:
                    raise ChallengeError("challenge unavailable")
                if con.execute(
                    "SELECT 1 FROM install_key WHERE key_id = ?", (key_id,)
                ).fetchone():
                    raise DuplicateKeyError("public key already enrolled")
                con.execute(
                    "INSERT INTO install"
                    " (id, app_id, os_name, os_version, arch, created_at)"
                    " VALUES (?, ?, ?, ?, ?, ?)",
                    (
                        install_id,
                        app_id,
                        challenge["os_name"],
                        challenge["os_version"],
                        challenge["arch"],
                        created_at,
                    ),
                )
                con.execute(
                    "INSERT INTO install_key"
                    " (key_id, install_id, public_key, alg, created_at)"
                    " VALUES (?, ?, ?, 'p256', ?)",
                    (key_id, install_id, public_key, created_at),
                )
                con.execute(
                    "INSERT INTO report_counter"
                    " (install_id, last_seq, updated_at) VALUES (?, 0, ?)",
                    (install_id, now),
                )
                con.execute("COMMIT")
            except Exception:
                con.execute("ROLLBACK")
                raise

    def get_active_key(
        self, install_id: str, key_id: str
    ) -> sqlite3.Row | None:
        with self.connect() as con:
            return con.execute(
                "SELECT i.id AS install_id, i.app_id, i.os_name,"
                " i.os_version, i.arch, i.revoked_at AS install_revoked_at,"
                " k.key_id, k.public_key, k.alg,"
                " k.revoked_at AS key_revoked_at"
                " FROM install i JOIN install_key k ON k.install_id = i.id"
                " WHERE i.id = ? AND k.key_id = ?",
                (install_id, key_id),
            ).fetchone()

    # -- reports --------------------------------------------------------

    def record_report(
        self,
        *,
        install_id: str,
        key_id: str,
        report: dict[str, Any],
        body_sha256: str,
        idempotency_key: str,
        nonce: str,
        seq: int,
        now_epoch: int,
        now_iso: str,
        max_seq_gap: int = 1000,
    ) -> tuple[str, bool]:
        """Insert a report atomically with replay/idempotency checks.

        Returns ``(report_id, duplicate)``.  On an idempotent retry the
        existing internal id is returned with ``duplicate=True``.
        """
        report_id = report["_id"]
        stack_json = json.dumps(
            report["stack"], ensure_ascii=True, separators=(",", ":")
        )
        with self.connect() as con:
            con.execute("BEGIN IMMEDIATE")
            try:
                existing = con.execute(
                    "SELECT id, body_sha256 FROM report"
                    " WHERE install_id = ? AND client_idempotency_key = ?",
                    (install_id, idempotency_key),
                ).fetchone()
                if existing is not None:
                    if existing["body_sha256"] != body_sha256:
                        raise IdempotencyConflict("idempotency key reused")
                    con.execute("COMMIT")
                    return str(existing["id"]), True

                if con.execute(
                    "SELECT 1 FROM seen_nonce"
                    " WHERE install_id = ? AND nonce = ?",
                    (install_id, nonce),
                ).fetchone():
                    raise ReplayError("nonce already seen")

                counter = con.execute(
                    "SELECT last_seq FROM report_counter WHERE install_id = ?",
                    (install_id,),
                ).fetchone()
                last_seq = int(counter["last_seq"]) if counter else 0
                if seq <= last_seq:
                    raise SequenceError("sequence not increasing")
                if seq > last_seq + max_seq_gap:
                    raise SequenceError("sequence gap too large")

                try:
                    con.execute(
                        "INSERT INTO report ("
                        " id, install_id, report_id, client_idempotency_key,"
                        " body_sha256, received_at, occurred_at, kind,"
                        " app_version, app_build, os_name, os_version, arch,"
                        " locale, cue_kind, error_code, stack_json, uptime_s,"
                        " session_id, consent_version"
                        ") VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?,"
                        " ?, ?, ?, ?, ?, ?)",
                        (
                            report_id,
                            install_id,
                            report["report_id"],
                            idempotency_key,
                            body_sha256,
                            now_iso,
                            report["occurred_at"],
                            report["kind"],
                            report["app_version"],
                            report["app_build"],
                            report["os_name"],
                            report["os_version"],
                            report["arch"],
                            report["locale"],
                            report["cue_kind"],
                            report["error_code"],
                            stack_json,
                            report["uptime_s"],
                            report["session_id"],
                            report["consent_version"],
                        ),
                    )
                except sqlite3.IntegrityError as exc:
                    raise DuplicateReportError("duplicate report id") from exc

                con.execute(
                    "INSERT INTO seen_nonce (install_id, nonce, seen_at)"
                    " VALUES (?, ?, ?)",
                    (install_id, nonce, now_epoch),
                )
                if counter:
                    con.execute(
                        "UPDATE report_counter SET last_seq = ?, updated_at = ?"
                        " WHERE install_id = ?",
                        (seq, now_epoch, install_id),
                    )
                else:
                    con.execute(
                        "INSERT INTO report_counter"
                        " (install_id, last_seq, updated_at) VALUES (?, ?, ?)",
                        (install_id, seq, now_epoch),
                    )
                con.execute(
                    "UPDATE install SET last_seen_at = ?,"
                    " report_count = report_count + 1 WHERE id = ?",
                    (now_iso, install_id),
                )
                con.execute("COMMIT")
                return report_id, False
            except Exception:
                con.execute("ROLLBACK")
                raise

    # -- retention ------------------------------------------------------

    def cleanup(self, *, retention_days: int, now_epoch: int | None = None) -> dict[str, int]:
        now_epoch = now_epoch or int(utc_now().timestamp())
        report_cutoff = iso_utc(
            utc_now() - timedelta(days=max(1, retention_days))
        )
        nonce_cutoff = now_epoch - 86_400
        challenge_cutoff = now_epoch - 86_400
        with self.connect() as con:
            con.execute("BEGIN IMMEDIATE")
            try:
                reports = con.execute(
                    "DELETE FROM report WHERE received_at < ?",
                    (report_cutoff,),
                ).rowcount
                nonces = con.execute(
                    "DELETE FROM seen_nonce WHERE seen_at < ?",
                    (nonce_cutoff,),
                ).rowcount
                challenges = con.execute(
                    "DELETE FROM enroll_challenge WHERE expires_at < ?",
                    (challenge_cutoff,),
                ).rowcount
                con.execute("COMMIT")
            except Exception:
                con.execute("ROLLBACK")
                raise
        return {
            "reports": reports,
            "nonces": nonces,
            "challenges": challenges,
        }

    # -- admin ----------------------------------------------------------

    def stats(self) -> dict[str, Any]:
        now = utc_now()
        day_ago = iso_utc(now - timedelta(days=1))
        week_ago = iso_utc(now - timedelta(days=7))
        with self.connect() as con:
            row = con.execute(
                "SELECT"
                " (SELECT COUNT(*) FROM install) AS installs,"
                " (SELECT COUNT(*) FROM install WHERE revoked_at IS NULL)"
                "   AS installs_active,"
                " (SELECT COUNT(*) FROM install WHERE revoked_at IS NOT NULL)"
                "   AS installs_revoked,"
                " (SELECT COUNT(*) FROM install_key) AS keys,"
                " (SELECT COUNT(*) FROM install_key WHERE revoked_at IS NULL)"
                "   AS keys_active,"
                " (SELECT COUNT(*) FROM report) AS reports,"
                " (SELECT COUNT(*) FROM report WHERE received_at >= ?)"
                "   AS reports_24h,"
                " (SELECT COUNT(*) FROM report WHERE received_at >= ?)"
                "   AS reports_7d,"
                " (SELECT MIN(received_at) FROM report) AS oldest_report,"
                " (SELECT MAX(received_at) FROM report) AS newest_report,"
                " (SELECT COUNT(*) FROM enroll_challenge"
                "   WHERE used_at IS NULL) AS pending_challenges",
                (day_ago, week_ago),
            ).fetchone()
            result = dict(row)
        try:
            result["db_bytes"] = os.path.getsize(self.path)
        except OSError:
            result["db_bytes"] = 0
        try:
            result["wal_bytes"] = os.path.getsize(self.path + "-wal")
        except OSError:
            result["wal_bytes"] = 0
        return result

    def list_reports(
        self,
        *,
        limit: int = 20,
        kind: str | None = None,
        since: str | None = None,
        install_id: str | None = None,
    ) -> list[sqlite3.Row]:
        clauses: list[str] = []
        params: list[Any] = []
        if kind:
            clauses.append("kind = ?")
            params.append(kind)
        if since:
            clauses.append("received_at >= ?")
            params.append(since)
        if install_id:
            clauses.append("install_id = ?")
            params.append(install_id)
        where = (" WHERE " + " AND ".join(clauses)) if clauses else ""
        params.append(max(1, min(limit, 1000)))
        with self.connect() as con:
            return con.execute(
                "SELECT id, received_at, kind, app_version, os_name,"
                " arch, cue_kind, error_code, install_id"
                f" FROM report{where}"
                " ORDER BY received_at DESC LIMIT ?",
                tuple(params),
            ).fetchall()

    def get_report(self, report_id: str) -> dict[str, Any] | None:
        with self.connect() as con:
            row = con.execute(
                "SELECT * FROM report WHERE id = ?", (report_id,)
            ).fetchone()
        if row is None:
            return None
        data = dict(row)
        data["stack"] = json.loads(data.pop("stack_json"))
        return data

    def export_reports(
        self,
        *,
        since: str | None = None,
        until: str | None = None,
        limit: int | None = None,
    ) -> list[dict[str, Any]]:
        clauses: list[str] = []
        params: list[Any] = []
        if since:
            clauses.append("received_at >= ?")
            params.append(since)
        if until:
            clauses.append("received_at <= ?")
            params.append(until)
        where = (" WHERE " + " AND ".join(clauses)) if clauses else ""
        sql = (
            "SELECT * FROM report"
            f"{where} ORDER BY received_at ASC"
        )
        if limit:
            sql += " LIMIT ?"
            params.append(max(1, int(limit)))
        with self.connect() as con:
            rows = con.execute(sql, tuple(params)).fetchall()
        results = []
        for row in rows:
            data = dict(row)
            data["stack"] = json.loads(data.pop("stack_json"))
            results.append(data)
        return results

    def revoke(
        self,
        install_id: str,
        *,
        key_id: str | None = None,
        now_iso: str | None = None,
    ) -> dict[str, int]:
        now_iso = now_iso or iso_utc()
        with self.connect() as con:
            con.execute("BEGIN IMMEDIATE")
            try:
                if key_id:
                    keys = con.execute(
                        "UPDATE install_key SET revoked_at = ?"
                        " WHERE install_id = ? AND key_id = ?"
                        " AND revoked_at IS NULL",
                        (now_iso, install_id, key_id),
                    ).rowcount
                    installs = 0
                else:
                    keys = con.execute(
                        "UPDATE install_key SET revoked_at = ?"
                        " WHERE install_id = ? AND revoked_at IS NULL",
                        (now_iso, install_id),
                    ).rowcount
                    installs = con.execute(
                        "UPDATE install SET revoked_at = ?"
                        " WHERE id = ? AND revoked_at IS NULL",
                        (now_iso, install_id),
                    ).rowcount
                con.execute("COMMIT")
            except Exception:
                con.execute("ROLLBACK")
                raise
        return {"installs": installs, "keys": keys}
