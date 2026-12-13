# fineQ reporting server

Anonymous crash/error reporting for fineQ, implementing
[`services/fineq-reports/PROTOCOL.md`](https://github.com/eliamarinen/fineQ/blob/main/services/fineq-reports/PROTOCOL.md)
protocol v1.

- Public URL: <https://reports.fineq.puriteum.com>
- Host: `ubuntu@vps-8a7a800c.vps.ovh.net` (`57.131.161.27`,
  `2001:41d0:701:1100::e501`)
- Runtime: Docker container on the existing Traefik network
- Storage: `/srv/fineq-reports/reports.sqlite`
- Admin: local CLI over SSH only; there is no public admin endpoint

Cloudflare is used for DNS only. There are no Cloudflare Workers, D1 or KV
resources in this design.

## Architecture

```text
device ──HTTPS──> Traefik :443 ──private docker network──> fineq-reports:8787
                                                              │
                                                              └─ /srv/fineq-reports/reports.sqlite
```

- Traefik terminates TLS with the `myresolver` ACME resolver and routes
  `reports.fineq.puriteum.com` to the container on port 8787.
- The container publishes **no host ports**. Port 8787 exists only on
  `runtipi_tipi_main_network`; it is not reachable from the internet or from
  the host loopback.
- The Python process is launched with `--host 0.0.0.0` *inside the
  container* because that is what Traefik connects to. The only listener on
  the host is Traefik on 80/443.
- The database directory is bind-mounted from the host and owned by the
  dedicated `fineqreports` user (uid/gid 10001).

## DNS

The records are DNS-only (`proxied=false`) so that Traefik can complete
HTTP-01 and serve its own certificate:

| Name | Type | Content | Proxy |
| --- | --- | --- | --- |
| `reports.fineq.puriteum.com` | A | `57.131.161.27` | off |
| `reports.fineq.puriteum.com` | AAAA | `2001:41d0:701:1100::e501` | off |

They live in Cloudflare zone `56137e65a6d11ff22cc0b8f22accca2b`. Do not enable
the orange cloud: a proxied record would terminate TLS at Cloudflare and the
Traefik router would never see the request.

Verify:

```sh
dig +short reports.fineq.puriteum.com A
dig +short reports.fineq.puriteum.com AAAA
```

## Server layout

| Path | Purpose |
| --- | --- |
| `/opt/fineq-reports` | application source, `Dockerfile`, `docker-compose.yml` |
| `/srv/fineq-reports` | data directory (0750, owner `fineqreports`) |
| `/srv/fineq-reports/reports.sqlite` | SQLite database (0600) |
| `/srv/fineq-reports/backups` | optional local backup directory |
| `/usr/local/bin/fineq-reports` | host CLI wrapper |

## First-time deployment

Run from a checkout of this repository on a machine that can reach the VPS.

```sh
# 1. Copy the service source (exclude local virtualenvs and databases).
rsync -az --delete \
  --exclude '.venv' --exclude '__pycache__' --exclude '*.sqlite*' \
  --exclude '.pytest_cache' \
  services/fineq-reports/ \
  ubuntu@vps-8a7a800c.vps.ovh.net:/tmp/fineq-reports/

# 2. Install source, user and data directory, then build and start.
ssh ubuntu@vps-8a7a800c.vps.ovh.net 'sudo bash -s' <<'EOF'
set -euo pipefail
getent group fineqreports >/dev/null 2>&1 || \
  groupadd --system --gid 10001 fineqreports
id -u fineqreports >/dev/null 2>&1 || \
  useradd --system --uid 10001 --gid 10001 \
    --home-dir /srv/fineq-reports --no-create-home \
    --shell /usr/sbin/nologin fineqreports
install -d -o root -g root -m 0755 /opt/fineq-reports
install -d -o fineqreports -g fineqreports -m 0750 /srv/fineq-reports
install -d -o fineqreports -g fineqreports -m 0750 /srv/fineq-reports/backups
rsync -a --delete /tmp/fineq-reports/ /opt/fineq-reports/
rm -rf /tmp/fineq-reports
cd /opt/fineq-reports
docker compose build
docker compose up -d
EOF

# 3. Install the host CLI wrapper (stdlib only, no third-party packages).
ssh ubuntu@vps-8a7a800c.vps.ovh.net 'sudo bash -s' <<'EOF'
set -euo pipefail
cat >/usr/local/bin/fineq-reports <<'PY'
#!/usr/bin/env python3
import sys
sys.path.insert(0, "/opt/fineq-reports")
from fineq_reports.cli import main
raise SystemExit(main())
PY
chmod 0755 /usr/local/bin/fineq-reports
EOF
```

The service creates the schema on first start. There is no separate migration.

### Traefik labels

These are part of `docker-compose.yml`; the existing Traefik instance picks
them up through the Docker provider:

```yaml
traefik.enable: "true"
traefik.docker.network: runtipi_tipi_main_network
traefik.http.routers.fineq-reports.rule: Host(`reports.fineq.puriteum.com`)
traefik.http.routers.fineq-reports.entrypoints: websecure
traefik.http.routers.fineq-reports.tls: "true"
traefik.http.routers.fineq-reports.tls.certresolver: myresolver
traefik.http.services.fineq-reports.loadbalancer.server.port: "8787"
```

An HTTP router redirects port 80 to HTTPS. No `ports:` section exists in the
compose file.

## Verification

```sh
# DNS
dig +short reports.fineq.puriteum.com A
dig +short reports.fineq.puriteum.com AAAA

# Service and TLS (certificate should be valid, -k only for early checks)
curl -fsS https://reports.fineq.puriteum.com/health
# ok

# Container state and logs
sudo docker compose -f /opt/fineq-reports/docker-compose.yml ps
sudo docker logs --tail 100 fineq-reports

# Confirm nothing is published on the host
sudo ss -ltnp | grep 8787 || echo "8787 not published"
```

## Admin CLI

All commands run locally on the VPS as the `fineqreports` user. There is no
HTTP admin route.

```sh
sudo -u fineqreports fineq-reports stats
sudo -u fineqreports fineq-reports list --limit 20
sudo -u fineqreports fineq-reports list --kind crash --since 2026-12-01
sudo -u fineqreports fineq-reports show <report-id>
sudo -u fineqreports fineq-reports export --since 2026-12-13T00:00:00Z > reports.jsonl
sudo -u fineqreports fineq-reports export --until 2026-12-01T00:00:00Z --limit 500
sudo -u fineqreports fineq-reports revoke <install-id>
sudo -u fineqreports fineq-reports revoke <install-id> --key <key-id>
sudo -u fineqreports fineq-reports prune --days 90
sudo -u fineqreports fineq-reports backup --to /srv/fineq-reports/backups/reports-$(date -u +%Y%m%dT%H%M%SZ).sqlite
```

`show` and `export` emit JSON/JSONL containing only the approved report fields
plus server metadata (`id`, `install_id`, `received_at`, body hash, idempotency
key). Stack paths are already reduced to basenames and tokens/URLs/hostnames
were replaced with `[redacted]` at ingest time.

Use `fineq-reports --db /path/to/reports.sqlite <command>` to inspect a
restored backup without touching the live database.

## Retention

- Reports: 90 days by default (`FQ_RETENTION_DAYS`).
- Seen nonces: 24 hours.
- Used/expired enrollment challenges: 24 hours after expiry.
- Installs and public keys: kept until explicitly revoked; report rows are
  deleted by age, install rows are not automatically removed.
- Rate-limit counters: in memory only, reset on restart.

A maintenance thread runs at startup and then hourly. To apply retention
immediately:

```sh
sudo -u fineqreports fineq-reports prune --days 90
```

Backups are **not** pruned by the service. Apply a separate retention policy
to `/srv/fineq-reports/backups` (for example, keep 14 daily snapshots).

## Backup and restore

Create a consistent online snapshot (WAL-safe) without stopping the service:

```sh
sudo -u fineqreports fineq-reports backup \
  --to /srv/fineq-reports/backups/reports-$(date -u +%Y%m%dT%H%M%SZ).sqlite
```

Copy it off the VPS over SSH (the file is mode 0600 and owned by
`fineqreports`, so stream it through `sudo`):

```sh
ssh ubuntu@vps-8a7a800c.vps.ovh.net \
  'sudo cat /srv/fineq-reports/backups/reports-<timestamp>.sqlite' \
  > ./reports-<timestamp>.sqlite
```

Encrypt backups at rest if the destination is not trusted. The database
contains anonymous reports but still contains install identifiers, stack
traces, OS versions and timestamps.

Restore:

```sh
sudo docker compose -f /opt/fineq-reports/docker-compose.yml stop
sudo -u fineqreports cp /srv/fineq-reports/backups/<snapshot>.sqlite \
  /srv/fineq-reports/reports.sqlite
sudo rm -f /srv/fineq-reports/reports.sqlite-wal \
           /srv/fineq-reports/reports.sqlite-shm
sudo chown fineqreports:fineqreports /srv/fineq-reports/reports.sqlite
sudo chmod 0600 /srv/fineq-reports/reports.sqlite
sudo docker compose -f /opt/fineq-reports/docker-compose.yml up -d
curl -fsS https://reports.fineq.puriteum.com/health
```

## Key rotation and revocation

Each install holds one P-256 key. There is no in-place key rotation endpoint;
rotation is "revoke and re-enroll":

1. Revoke the install:
   `sudo -u fineqreports fineq-reports revoke <install-id>`
2. Existing reports remain readable until retention deletes them.
3. New reports signed by the old key receive `403 revoked`.
4. The client generates a fresh P-256 key, solves a new PoW challenge and
   enrolls again. This creates a new `install_id`; the old install stays
   revoked.

To revoke only one compromised key without marking the install revoked, use
`--key <key-id>`. Because the reference client has one key per install, this
is normally equivalent.

If the VPS or database is believed compromised, stop the service, preserve the
database for investigation, rotate the host credentials, and rebuild from
this repository. The service itself holds no long-lived secrets.

## Security properties and limits

Implemented:

- Strict closed JSON schemas; unknown keys are rejected.
- 256 KiB body cap; 40-frame stack cap; every string length-capped.
- P-256 ECDSA verification over canonical strings with raw P1363 signatures.
- Proof-of-work enrollment (20 leading zero bits) and single-use challenges.
- Timestamp skew, per-install nonce, monotonically increasing sequence and
  idempotency replay protection.
- Per-IP and per-install rate limits.
- Server-side redaction of paths, URLs, hostnames, e-mails and token-like
  values before storage.
- SQLite stores only approved report fields; no raw client IP, User-Agent or
  arbitrary headers are persisted.
- Uvicorn access logging is disabled so access logs do not retain client IPs.
- Container runs non-root, read-only root filesystem, all capabilities
  dropped, no host ports.

Remaining gaps and operational notes:

- Rate limits are in-process memory: they reset on restart and would not be
  shared across replicas. Run one replica.
- There is no WAF or Cloudflare proxy in front of the service by design.
- Report volume/quota is bounded only by rate limits and disk.
- There is no admin audit log; CLI actions are not recorded by the service.
- Backups are manual unless an external timer is added.
- The service trusts `X-Forwarded-For` from the private Traefik network for
  rate limiting only. Any container on that network could spoof it, which
  affects rate limiting but never stored data.
- TLS and HTTP routing depend on the existing Traefik instance.

## Updating

```sh
rsync -az --delete --exclude '.venv' --exclude '*.sqlite*' \
  services/fineq-reports/ \
  ubuntu@vps-8a7a800c.vps.ovh.net:/tmp/fineq-reports/
ssh ubuntu@vps-8a7a800c.vps.ovh.net 'sudo bash -s' <<'EOF'
set -euo pipefail
rsync -a --delete /tmp/fineq-reports/ /opt/fineq-reports/
rm -rf /tmp/fineq-reports
cd /opt/fineq-reports
docker compose build
docker compose up -d
EOF
curl -fsS https://reports.fineq.puriteum.com/health
```

Schema changes must remain additive, or ship an explicit migration, because
the database is not recreated on upgrade.

## Troubleshooting

| Symptom | Check |
| --- | --- |
| DNS does not resolve | Cloudflare records exist, `proxied=false`; wait for TTL |
| TLS certificate error | Traefik sees the labels: `sudo docker logs runtipi-reverse-proxy --tail 100`; port 80 reachable for ACME |
| Health returns 502 | `sudo docker compose -f /opt/fineq-reports/docker-compose.yml ps`; `sudo docker logs fineq-reports` |
| 413 from clients | Report body above 256 KiB or stack above 40 frames |
| 409 replay/sequence | Device clock or persisted sequence/nonce state is wrong; only exact retries may reuse an idempotency key |
| 429 | Per-IP or per-install limit; `Retry-After` is set |
| Permission denied on database | `/srv/fineq-reports` must be `fineqreports:fineqreports` 0750 and the DB 0600 |
