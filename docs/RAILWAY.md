# Railway

NoteFusion's backend is moving from the EC2 server to Railway (Hobby plan), blue-green: Railway is built beside the
live server, the switch freezes writes for the few minutes the final copy takes, and the address moves with one DNS
record. EC2 stays frozen read-only afterwards, so going back is pointing the record back. Nothing is lost: every row
is checked against the final dump's manifest before Railway takes a write.

The web site and admin console stay on Cloudflare, photos and backings in R2, backups in their own bucket.

## What runs there

Project `lumen-meadow-1a43`, environment `production`. The services carry random names on purpose; the workflows
know them only by id (`railway-move.yml`, `railway-deploy.yml`).

| Role | Built from | Notes |
|---|---|---|
| Database | `postgres:16-alpine`, the same pinned image as EC2 | volume at `/var/lib/postgresql/data` (`PGDATA` a folder inside it); private network only, never a public port |
| API | `src/NoteFusion.Api/Dockerfile`, the repository root (`.railwayignore` keeps the upload to what it reads) | public on `api.notefusion.studio` after the switch; health check `/api/app/season` |
| Worker | `server/Dockerfile` | volume at `/var/lib/notefusion` (the job journal); health check `/healthz`; 300 s to finish a job when replaced; its thread pools sized by the 8-CPU quota, not the host's count (`app/cpus.py`) |
| YouTube token helper | `brainicism/bgutil-ytdlp-pot-provider:2.0.2-deno` | private |
| Backups | `ops/backup/Dockerfile` | logical dumps only (`BACKUP_PHYSICAL=off`), see Backups below |

They reach each other at `<name>.railway.internal`. Railway builds each from source on its own builders (Hobby cannot
pull the private images in GHCR): `railway-deploy.yml` uploads what changed on every push to main.

Two Railway specifics the settings carry (`ops/railway/settings.py`):

- **Visitors' addresses.** Railway's edge adds its own hop after the visitor's: `X-Forwarded-For: <visitor>, <edge>`
  (measured), where Caddy added one. So `RateLimit__TrustedProxyHops` and `Geo__TrustedProxyHops` are 2 there; at 1
  every visitor would share the edge's address (one rate limit for everyone, and a block would block everyone).
  `rehearse` checks this from a runner, with a forged header.
- **No files to mount.** The JWT key is `Jwt__PrivateKeyPem`'s text, and the YouTube cookies `NF_YTDLP_COOKIES`
  (the worker's entrypoint writes them to a private file).

## The move (`.github/workflows/railway-move.yml`, by hand)

Needs the `RAILWAY_TOKEN` secret (a Railway token for the workspace) beside the EC2 and backup secrets it already has.

1. **Rehearse** (`step: rehearse`). Changes nothing: checks what Railway's edge forwards, reads EC2's database size and
   settings (names only), restores the latest backup into a scratch database on Railway on the backup service
   (`nf-backup-railway-task`), checks it row for row against its manifest and `drill-checks.sql`, drops it, and says
   how long it took. That is roughly the read-only time of the real switch.
2. **Deploy this code to EC2 first.** The switch refuses an EC2 API older than the freeze that lets the worker's own
   callbacks through (`MaintenanceModeMiddleware.IsWorkerCallback`): without it, a song still being transcribed when
   writes stop would have nowhere to land.
3. **Switch** (`step: switch`, `confirm: move to railway`), at a quiet hour, with Cloudflare's DNS open:
   - EC2's API refuses writes (`Maintenance__ReadOnly`; reads keep working, the apps retry, payment providers retry
     their webhooks);
   - it waits for every running transcription and preview to land (up to 30 minutes; if they do not, it lifts the
     freeze and stops, so nothing is lost);
   - EC2's database goes read-only, and the final dump is taken (it must be newer than the freeze);
   - EC2's backups and worker are stopped, so its frozen copy is never dumped into the bucket as if it were newer
     than Railway's (call-off starts them again);
   - EC2's settings are read exactly as its containers run with them, values masked, and built into Railway's
     (`settings.py`: the API connects as `notefusion_app`, the backups as `notefusion_backup`, both passwords derived
     from Railway's database password as the deploy derives them);
   - the dump is restored on Railway into a fresh `notefusion` database, checked row for row, and the two logins
     set up;
   - the worker, API and backups start with production's settings, and the API must answer;
   - EC2 is marked `MOVED_TO_RAILWAY`, which `deploy.yml` reads and stops deploying there (a deploy would write a
     fresh `.env` without the freeze).
4. **Move the address** as soon as the switch is green: in Cloudflare DNS for `notefusion.studio`, replace the `api`
   A record with a **CNAME** to `8lfsy6uc.up.railway.app`, DNS only (grey cloud). Railway issues the certificate within
   minutes; until clients see the new record (TTL 300 s) they reach EC2, which refuses writes and the clients retry.
5. **Leave EC2 frozen** for a few days, then stop it. Never make it writable again after the record moved: two
   writable copies would split the data.

**Calling it off** (`step: call-off`, `confirm: call it off`): only while `api.notefusion.studio` still points at EC2
(it checks). It stops Railway's API and backups and makes EC2 writable again.

## Backups

The backup service keeps the same bucket, encryption and schedule (the restic repository simply continues), dumping
over the private network every 6 hours (and two minutes after the service starts), each dump read back and checked; files daily; the weekly restore drill as
before. Nothing starts ahead of the scheduler there (compose has `init: true`), so supercronic is PID 1 and is
started by its full path: by its bare name it could not re-execute itself and crash-looped, and no backup ran in the
first hours after the move. What does not come along: point-in-time recovery to the minute (WAL-G), which needs the database's own disk,
and Railway gives each volume to one service. Railway's own volume backups can be turned on in the database service's
settings for a second copy.

The daily files backup has no server to read the JWT key, Caddyfile and setting names from: the backup service gets
the key as `JWT_PRIVATE_KEY_PEM`, a reference to the API's own (`${{ember-otter-4b40.Jwt__PrivateKeyPem}}` on the
backup service, `onyx-quill-5481`), writes it to a 0600 file of its own and backs that up (`nf-backup-files`;
`restore-files.sh` finds it under `work/host/`). There is no Caddyfile or `.env` on Railway, so neither is expected;
without the reference the run reports "JWT key not readable" and the daily "Backups need attention" email says so.

## After the move

- Delete the `tmp-echo` service (it only shows what the edge forwards) and the `scratch` database on Railway's
  Postgres (the API's boot test before the switch).
- Retire `deploy.yml`'s EC2 deploy, `check-ec2.yml` and `resize-ec2.yml` once EC2 is stopped.
