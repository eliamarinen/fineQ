"""Operator CLI.  Runs over SSH only; there is no public admin endpoint."""

from __future__ import annotations

import argparse
import dataclasses
import json
import os
import sqlite3
import sys
from datetime import UTC, datetime
from pathlib import Path

from .config import Settings
from .db import Store, iso_utc


def _store(args: argparse.Namespace) -> Store:
    return Store(args.db or os.environ.get("FQ_DB", Settings().db_path))


def _iso_bound(value: str) -> str:
    text = value.strip()
    if len(text) == 10:
        text += "T00:00:00Z"
    try:
        parsed = datetime.fromisoformat(text)
    except ValueError as exc:
        raise SystemExit(f"invalid timestamp: {value}") from exc
    if parsed.tzinfo is None:
        parsed = parsed.replace(tzinfo=UTC)
    return (
        parsed.astimezone(UTC)
        .isoformat(timespec="seconds")
        .replace("+00:00", "Z")
    )


def _print_json(value: object) -> None:
    json.dump(value, sys.stdout, indent=2, sort_keys=True, ensure_ascii=False)
    sys.stdout.write("\n")


def cmd_serve(args: argparse.Namespace) -> int:
    from .api import serve

    settings = Settings.from_env()
    if args.host:
        settings = dataclasses.replace(settings, bind_host=args.host)
    if args.port:
        settings = dataclasses.replace(settings, bind_port=args.port)
    if args.db:
        settings = dataclasses.replace(settings, db_path=args.db)
    serve(settings)
    return 0


def cmd_init_db(args: argparse.Namespace) -> int:
    store = _store(args)
    store.init()
    print(f"initialized {store.path}")
    return 0


def cmd_stats(args: argparse.Namespace) -> int:
    _print_json(_store(args).stats())
    return 0


def cmd_list(args: argparse.Namespace) -> int:
    rows = _store(args).list_reports(
        limit=args.limit,
        kind=args.kind,
        since=_iso_bound(args.since) if args.since else None,
        install_id=args.install,
    )
    if not rows:
        print("no reports")
        return 0
    print(
        "ID\tRECEIVED\tKIND\tVERSION\tOS\tARCH\tCUE\tERROR\tINSTALL"
    )
    for row in rows:
        print(
            "\t".join(
                [
                    row["id"],
                    row["received_at"],
                    row["kind"],
                    row["app_version"],
                    row["os_name"],
                    row["arch"],
                    row["cue_kind"],
                    row["error_code"],
                    row["install_id"],
                ]
            )
        )
    return 0


def cmd_show(args: argparse.Namespace) -> int:
    report = _store(args).get_report(args.id)
    if report is None:
        print(f"report not found: {args.id}", file=sys.stderr)
        return 1
    _print_json(report)
    return 0


def cmd_export(args: argparse.Namespace) -> int:
    rows = _store(args).export_reports(
        since=_iso_bound(args.since) if args.since else None,
        until=_iso_bound(args.until) if args.until else None,
        limit=args.limit,
    )
    for row in rows:
        sys.stdout.write(
            json.dumps(
                row, sort_keys=True, ensure_ascii=False, separators=(",", ":")
            )
            + "\n"
        )
    return 0


def cmd_revoke(args: argparse.Namespace) -> int:
    result = _store(args).revoke(args.install, key_id=args.key)
    if result["installs"] == 0 and result["keys"] == 0:
        print("nothing revoked (unknown or already revoked)", file=sys.stderr)
        return 1
    _print_json(
        {
            "install_id": args.install,
            "key_id": args.key,
            "revoked_at": iso_utc(),
            **result,
        }
    )
    return 0


def cmd_prune(args: argparse.Namespace) -> int:
    result = _store(args).cleanup(retention_days=args.days)
    _print_json(result)
    return 0


def cmd_backup(args: argparse.Namespace) -> int:
    source = Path(args.db or os.environ.get("FQ_DB", Settings().db_path))
    target = Path(args.to).expanduser()
    if target.resolve() == source.resolve():
        print("refusing to overwrite the live database", file=sys.stderr)
        return 1
    if target.exists() and not args.force:
        print(f"refusing to overwrite {target} (use --force)", file=sys.stderr)
        return 1
    target.parent.mkdir(parents=True, exist_ok=True)
    if target.exists():
        target.unlink()
    with sqlite3.connect(source) as src, sqlite3.connect(target) as dst:
        src.backup(dst)
    try:
        target.chmod(0o600)
    except OSError:
        pass
    print(f"backup written to {target}")
    return 0


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        prog="fineq-reports",
        description="fineQ anonymous report store (operator CLI)",
    )
    parser.add_argument(
        "--db",
        help="SQLite path (default: $FQ_DB or "
        "/srv/fineq-reports/reports.sqlite)",
    )
    sub = parser.add_subparsers(dest="command", required=True)

    serve = sub.add_parser("serve", help="run the HTTP service")
    serve.add_argument("--host")
    serve.add_argument("--port", type=int)
    serve.set_defaults(func=cmd_serve)

    init_db = sub.add_parser("init-db", help="create the database schema")
    init_db.set_defaults(func=cmd_init_db)

    stats = sub.add_parser("stats", help="show install/report counts")
    stats.set_defaults(func=cmd_stats)

    lst = sub.add_parser("list", help="list recent reports")
    lst.add_argument("--limit", type=int, default=20)
    lst.add_argument("--kind", choices=["crash", "error", "hang"])
    lst.add_argument("--since", help="ISO-8601 UTC lower bound")
    lst.add_argument("--install", help="filter by install id")
    lst.set_defaults(func=cmd_list)

    show = sub.add_parser("show", help="show one report as JSON")
    show.add_argument("id")
    show.set_defaults(func=cmd_show)

    export = sub.add_parser("export", help="export reports as JSON lines")
    export.add_argument("--since", help="ISO-8601 UTC lower bound")
    export.add_argument("--until", help="ISO-8601 UTC upper bound")
    export.add_argument("--limit", type=int)
    export.set_defaults(func=cmd_export)

    revoke = sub.add_parser(
        "revoke", help="revoke an install (or one of its keys)"
    )
    revoke.add_argument("install")
    revoke.add_argument("--key", help="revoke only this key id")
    revoke.set_defaults(func=cmd_revoke)

    prune = sub.add_parser("prune", help="apply retention now")
    prune.add_argument(
        "--days", type=int, default=Settings().retention_days
    )
    prune.set_defaults(func=cmd_prune)

    backup = sub.add_parser(
        "backup", help="copy a consistent database snapshot"
    )
    backup.add_argument("--to", required=True, help="destination file")
    backup.add_argument("--force", action="store_true")
    backup.set_defaults(func=cmd_backup)
    return parser


def main(argv: list[str] | None = None) -> int:
    parser = build_parser()
    args = parser.parse_args(argv)
    try:
        return int(args.func(args))
    except BrokenPipeError:
        return 0
    except KeyboardInterrupt:
        return 130


if __name__ == "__main__":
    raise SystemExit(main())
