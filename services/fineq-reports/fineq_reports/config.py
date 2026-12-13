"""Runtime configuration, all overridable by environment variables."""

from __future__ import annotations

import os
from dataclasses import dataclass


def _env_int(name: str, default: int) -> int:
    raw = os.environ.get(name)
    if raw is None or raw == "":
        return default
    try:
        return int(raw)
    except ValueError as exc:
        raise SystemExit(f"{name} must be an integer") from exc


@dataclass(frozen=True)
class Settings:
    db_path: str = "/srv/fineq-reports/reports.sqlite"
    public_host: str = "reports.fineq.puriteum.com"
    bind_host: str = "127.0.0.1"
    bind_port: int = 8787
    pow_difficulty: int = 20
    challenge_ttl_s: int = 600
    body_max_bytes: int = 256 * 1024
    timestamp_skew_s: int = 300
    max_seq_gap: int = 1000
    retention_days: int = 90
    cleanup_interval_s: int = 3600
    enroll_per_ip_per_10m: int = 10
    enroll_per_ip_per_day: int = 50
    reports_per_ip_per_min: int = 120
    reports_per_ip_per_day: int = 3000
    reports_per_install_per_min: int = 30
    reports_per_install_per_day: int = 1000

    @classmethod
    def from_env(cls) -> Settings:
        defaults = cls()
        return cls(
            db_path=os.environ.get("FQ_DB", defaults.db_path),
            public_host=os.environ.get(
                "FQ_PUBLIC_HOST", defaults.public_host
            ),
            bind_host=os.environ.get("FQ_BIND", defaults.bind_host),
            bind_port=_env_int("FQ_PORT", defaults.bind_port),
            pow_difficulty=_env_int(
                "FQ_POW_DIFFICULTY", defaults.pow_difficulty
            ),
            challenge_ttl_s=_env_int(
                "FQ_CHALLENGE_TTL", defaults.challenge_ttl_s
            ),
            body_max_bytes=_env_int(
                "FQ_BODY_MAX", defaults.body_max_bytes
            ),
            timestamp_skew_s=_env_int(
                "FQ_TS_SKEW", defaults.timestamp_skew_s
            ),
            max_seq_gap=_env_int("FQ_MAX_SEQ_GAP", defaults.max_seq_gap),
            retention_days=_env_int(
                "FQ_RETENTION_DAYS", defaults.retention_days
            ),
            cleanup_interval_s=_env_int(
                "FQ_CLEANUP_INTERVAL", defaults.cleanup_interval_s
            ),
            enroll_per_ip_per_10m=_env_int(
                "FQ_ENROLL_IP_10M", defaults.enroll_per_ip_per_10m
            ),
            enroll_per_ip_per_day=_env_int(
                "FQ_ENROLL_IP_DAY", defaults.enroll_per_ip_per_day
            ),
            reports_per_ip_per_min=_env_int(
                "FQ_REPORT_IP_MIN", defaults.reports_per_ip_per_min
            ),
            reports_per_ip_per_day=_env_int(
                "FQ_REPORT_IP_DAY", defaults.reports_per_ip_per_day
            ),
            reports_per_install_per_min=_env_int(
                "FQ_REPORT_INSTALL_MIN",
                defaults.reports_per_install_per_min,
            ),
            reports_per_install_per_day=_env_int(
                "FQ_REPORT_INSTALL_DAY",
                defaults.reports_per_install_per_day,
            ),
        )
