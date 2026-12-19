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
   A record with a **CNAME** to `8lfsy6uc.up.railway.app`, DNS only (grey cloud). It is proxied (orange cloud) later, with a rule that keeps strangers off the admin routes: `ops/cloudflare/api-admin-waf.md`, in that order. Railway issues the certificate within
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
settings for a second copy. The weekly restore drill therefore tests the dumps only and reports point-in-time as "off (logical dumps
only)": it replays WAL only where the repository variable `BACKUP_PHYSICAL` is `on` (or when run by hand with `pitr`).

The daily files backup has no server to read the JWT key, Caddyfile and setting names from: the backup service gets
the key as `JWT_PRIVATE_KEY_PEM`, a reference to the API's own (`${{ember-otter-4b40.Jwt__PrivateKeyPem}}` on the
backup service, `onyx-quill-5481`), writes it to a 0600 file of its own and backs that up (`nf-backup-files`;
`restore-files.sh` finds it under `work/host/`). There is no Caddyfile or `.env` on Railway, so neither is expected;
without the reference the run reports "JWT key not readable" and the daily "Backups need attention" email says so.

## Settings

GitHub's secrets and variables (repository › Settings › Secrets and variables › Actions) are where the services'
settings are kept, whatever host runs them. `ops/env/api.map` and `ops/env/worker.map` name, for each setting a service
reads, the GitHub secret or variable it comes from (`MetaConversions__AccessToken ← META_CAPI_TOKEN`); every run of
`railway-deploy.yml` copies those onto Railway's variables with `ops/env/sync.py` before it deploys:

- a setting is written only when GitHub holds a value for it and Railway's differs; an empty or missing GitHub value
  leaves Railway's alone, and nothing is ever deleted;
- only names reach the run's log, never a value;
- a service whose settings changed and whose code did not is restarted after the deploys;
- what the server owns is never in a map: the database and the worker's address, the JWT key, `Maintenance__ReadOnly`,
  the release tag, the Google Play key and the YouTube cookies (`ops/env/test_sync.py` fails if one is added).

It writes only while the repository variable `SETTINGS_FROM_GITHUB` is `true`; until then a run lists, by name, the
settings that differ and changes nothing, so the first time you can read that list (in the run's "Copy settings from
GitHub" steps) and make sure GitHub holds the value you want for each before switching it on.

After changing a secret or variable in GitHub: Actions › Deploy to Railway › Run workflow › services `settings`. It
copies the settings and restarts what changed, with no new build. A new setting the code reads is a new line in the map
(and its secret or variable in GitHub). Another host later needs only its own writer for `sync.plan`'s result.

## A song's second reading (SheetSage2)

Off by default. The worker can read a song a second time with SheetSage2 and make the sheet of both readings
(`server/app/pipeline/sheetsage.py`, CLAUDE.md "A song's second reading"). Its weights are CC BY-NC 4.0: it may be
switched on only while the owner holds its authors' written permission for NoteFusion's use
(`server/THIRD_PARTY.md`).

To switch it on, set the repository variable `SHEETSAGE` to `1` (it reaches the worker as `NF_SHEETSAGE`) and
deploy the worker with a build (`railway-deploy.yml`, services `worker`): the same variable is the image's build
argument, and a restart alone leaves it off, as the image then holds neither its environment nor its weights. The
build adds about 4 GB to the image (1.1 GB of its own Python environment, 2.8 GB of weights, fetched at pinned
revisions and checked against `server/sheetsage/files.sha256`).

What it costs while a song is read, measured on 4 cores: about 4 GB of memory for the minute or two it listens
(60 to 130 s for a song of two to four minutes, on `NF_SHEETSAGE_THREADS` cores, 4 at most), beside the worker's
own reading and Whisper. The separation (1.6 GB) is finished before it starts, but another job's can run beside
it, so the worker wants about 8 GB and 8 vCPU with it on. Out of memory, the kernel takes its process first and
the sheet is our own reading's, as with it off. One song is heard at a time; a finished sheet waits for it
`NF_SHEETSAGE_WAIT_SECONDS` (120) at most and not at all for one still waiting its turn; songs over
`NF_SHEETSAGE_MAX_SECONDS` (420) are not heard. A job's last log line says how long its sheet waited
(`second_wait`), and the line before it whether their line was used and how far the two readings agreed
("same pitch class on 71% of 143s both wrote a note; theirs 216 notes, ours 307"). Where the two disagree the sheet is
still SheetSage2's line ("leads"); `NF_SHEETSAGE_LEAD=0` on the worker keeps our own sheet there instead. To switch it off, set `SHEETSAGE` to `0` and deploy the worker.

### On Cloudflare instead (its own host)

SheetSage2 can run apart from the worker, so the worker needs neither its 4 GB image layer nor its 4 GB of memory:
a Cloudflare Container (`server/sheetsage/Dockerfile`, the same environment, weights and checks as the worker
image's layer, running `server/sheetsage/service.py`) behind a Worker that checks a key (`ops/cloudflare/sheetsage`).
The worker decodes the song as before and sends that 24 kHz WAV over HTTPS with its token cap and deadline; the
host sends back the same `.lab` files the child would have written (`sheetsage._read_remote`). Unreachable,
refusing, late or stopped, the sheet is our own. One container (4 vCPU, 12 GiB) reads one song at a time, is
started by the first song, kept warm five minutes after the last and then stopped; it has no Internet.

To switch it on:

1. Make a key (`openssl rand -hex 32`) and keep it as the repository secret `SHEETSAGE_KEY`.
2. The Cloudflare account needs Workers Paid, and `CLOUDFLARE_API_TOKEN` the Containers edit permission besides
   Workers. Run Actions › Deploy SheetSage2 to Cloudflare (`deploy-sheetsage.yml`; or `npx wrangler deploy` in
   `ops/cloudflare/sheetsage` with Docker running, then `npx wrangler secret put SHEETSAGE_KEY`). It prints the
   Worker's address, `https://notefusion-sheetsage.<account>.workers.dev`. The first start after a deploy waits for
   the image (about 5 GB) to reach the machine, and every start loads the model before the first song is read
   (neither time measured yet: the image could not be built where this was written).
3. Set the repository variable `SHEETSAGE_URL` to that address and `SHEETSAGE` to `1`, then run Deploy to Railway
   with services `settings` (`NF_SHEETSAGE_URL`, `NF_SHEETSAGE_KEY` and `NF_SHEETSAGE` reach the worker). No worker
   build is needed, and later builds leave SheetSage2 out of the worker's image while `NF_SHEETSAGE_URL` is set.
4. Before it goes on, check two things only the owner can: that the authors' written permission covers running it
   on Cloudflare's machines, and the privacy policy's "Who else sees it", whose Cloudflare line must then say that a
   song's audio may be read there for its second reading and deleted when it is done.

Cost on Cloudflare (Workers Paid, $5 a month with 25 GiB-hours of memory and 375 vCPU-minutes included; then
$0.0000025 a GiB-second while running, $0.00002 a vCPU-second of work): about $0.01 to $0.02 a song, the five warm
minutes after the last song included. To switch it off, set `SHEETSAGE_URL` empty or `SHEETSAGE` to `0` and copy the
settings again; the Worker then sees no requests and costs nothing beyond the plan.

## After the move

- Delete the `tmp-echo` service (it only shows what the edge forwards) and the `scratch` database on Railway's
  Postgres (the API's boot test before the switch).
- Done 5 Dec 2026: `deploy.yml`'s EC2 deploy, `check-ec2.yml`, `resize-ec2.yml` and `railway-move.yml` are retired
  (in the git history). The move steps above describe what was done.
