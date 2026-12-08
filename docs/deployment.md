# Deployment: Local Aspire and Fly.io

Status: Draft v0.1. Replaces the hosting options table in the earlier architecture draft. Decision: **Fly.io for production, .NET Aspire for local development and testing.**

Modeled on the existing `fly-deploy.ps1` scripts in the Tripperist (`D:\repos\trip`) and PodSlacker (`D:\repos\podslacker-app`) repos. Details below that depend on Fly's current product offerings (regions, Postgres options, pricing, backups) must be re-verified when we build.

## 1. What those scripts do that we should copy

| Pattern | Source | Why keep it |
|---|---|---|
| One script, three guided sections: **1 create apps and database (first time)**, **2 set secrets**, **3 deploy** | both | Redeploys skip straight to section 3; each step asks y/N so nothing runs by surprise. |
| `Invoke-Fly` helper that prints each command before running it, and `Assert-Success` that stops on a non-zero exit | both | Readable logs, no half-finished deploys. |
| One `fly.<app>.toml` per app, passed with `--config`, resolved to absolute paths before changing directory | both | Avoids relative-path surprises with the build context. |
| `fly deploy --ha=false` | both | Single machine per app; right for two users and for a scheduler that must not run twice. |
| Remote builders (no local Docker needed) and an optional `--no-cache` prompt | both | Deploys work from any PC. |
| `Show-DeployTarget` listing the machine, region, and state before deploying | Tripperist | Confirms you are touching the app you meant to. |
| Version banner using `nbgv get-version` | Tripperist | The deployed build carries its version. |
| 1 GB `dp_keys` volume per web-facing app for ASP.NET Data Protection keys | both | Keeps sign-in cookies and antiforgery keys valid across restarts. |
| `fly postgres create` then `fly postgres attach`, which sets `DATABASE_URL` as a secret | Tripperist | No connection strings in files. |
| `fly secrets set` for API keys and OAuth secrets; values never in toml, Dockerfiles, or logs | both | |
| A private app with no public ports reachable only on Fly's private network (`<app>.internal`) | Tripperist (OTel collector) | Pattern for the sync worker and any internal service. |
| Final summary: URLs, test endpoints, and useful `fly status/logs/ssh` commands | both | |

Improvements for Homey's script:

- **Never print a secret.** Tripperist echoes a generated API key to the console; Homey should write generated secrets only to Fly (and optionally a git-ignored file) and print "set".
- Read secret values from a git-ignored `.env` or `Read-Host -AsSecureString`, as PodSlacker's separate `fly-secrets.ps1` does.
- Add a **pre-deploy check** that the working tree is clean and the target app name matches the environment (see 4).
- Add a **post-deploy smoke test** against `/health`.

## 2. Fly layout: separate services, one machine today, many tomorrow

**Decision (D-16):** `Homey.Api`, `Homey.Web`, and `Homey.Sync` stay separate projects with their own entry points and HTTP boundaries. At first they all run on **one Fly machine**; as the load or the risk grows they can be split across more machines **by changing configuration, not code**.

How that works:

1. **One image, a role switch.** A single Docker image contains the three published services plus a small process supervisor. `HOMEY_ROLES` chooses what runs: `api,web,sync` on the one machine now; `web` or `api` or `sync` alone after a split. (Alternative: three images from three Dockerfiles. Costs more build time for no benefit while they share a machine.)
2. **A supervisor inside the machine.** Fly's own `[processes]` feature starts each process group on *its own* machine, so it cannot by itself put three processes on one machine. For the single-machine form we run a lightweight supervisor (for example s6-overlay, supervisord, or a minimal entrypoint) that starts the three .NET processes, restarts any that crash, forwards logs to stdout with a prefix, and fails the machine's health check if a child is down.
3. **Services find each other by configuration only.** Web calls the API at `Services__Api__BaseUrl`. On one machine that is `http://localhost:<port>`. After a split it is the API's private Fly address (Fly gives each process group an internal DNS name such as `api.process.<app>.internal`; confirm the exact form when we do it). Sync uses the database directly through `Homey.Data`, so it needs no URL at all. Locally, Aspire's service discovery supplies the same setting.
4. **Splitting is a `fly.toml` edit.** Change `[processes]` from one group (`all`) to three (`api`, `web`, `sync`), point `[http_service]` at the public ones, and deploy the same image. Each group becomes its own machine that can be sized separately.

| Stage | Fly app | Machines | Notes |
|---|---|---|---|
| Now | `homey` | 1 always-on: runs api + web + sync | `min_machines_running = 1`, auto-stop off, so the 07:00 sync always has a process. |
| Later (as needed) | `homey` (process groups) | `web` may auto-stop when idle; `api` always on; `sync` always on, single instance | Same image and secrets; web and api scale independently. |
| Much later | separate apps per service if isolation or a different deploy cadence is needed | | Same image per role. |

Things to watch on the single machine:

- **Memory.** Three .NET processes need more headroom than one; size the machine for all three (likely 512 MB to 1 GB, to measure in R1 before choosing the plan).
- **Deploys restart everything**, including the scheduler. Mitigations: sync runs are idempotent and resumable, a startup check runs a catch-up sync if the last good run is older than expected, and deploys avoid the 07:00 window.
- **Sync stays a singleton.** The database advisory lock (see section 4) holds even if a second machine appears or someone starts Sync locally.
- **Shared fate.** A crash loop in one service must not take the others down; the supervisor restarts each independently and the health endpoint reports which one is unhealthy.

Region: the Los Angeles region (`lax`) for Las Vegas; confirm with `fly platform regions` when creating the app.

**Postgres (decided 2026-12-08, final: standard self-managed Fly Postgres, as in Tripperist; Fly Managed Postgres is never used).** The owner chose this knowingly after R0 found that Fly now lists unmanaged Postgres as archived: no longer maintained, and Fly Support will not help with it (R0 finding S2). That makes the controls below **R1 requirements**, not options, because we own everything a managed service would do for us:

1. **Automated off-Fly backup to OneDrive (decided):** a nightly `pg_dump` (compressed and encrypted) uploaded to OneDrive, 14 days kept. It runs as a hosted job inside the app (the image includes the Postgres client).
   - **Upload path:** Microsoft Graph, using a dedicated app registration limited to a single app folder where the account type allows it, with its token stored as a Fly secret. Refresh tokens must be kept alive by regular use; the nightly upload does that.
   - **Encryption:** the dump contains personal data, so it is encrypted before upload. The passphrase is stored as a Fly secret *and* kept offline by the owner; losing both makes the backups unreadable.
   - **Monitoring:** a backup alert fires if there is no successful upload in 36 hours or the token needs re-linking (the same pattern as the OneHome token alert).
   - **Fallback:** if Graph auth proves fiddly, a scheduled task on the PC can pull the dump through `fly proxy` into the local OneDrive folder. It is simpler to authenticate but only runs when the PC is on.
2. **A tested restore:** `restore-prod-copy.ps1` restores the latest dump into the local Postgres container; we run it once before go-live and then monthly.
3. **Know the limits:** a single node has no failover (an outage means downtime until it is restarted or restored); Fly's volume snapshots are short-lived (reported at 5 days) and are not a substitute; major version upgrades are manual; and Fly Support will not help with the database, so problems are ours to fix.
4. **Accepted risk and exit path:** the archived status means no new features or fixes from Fly. We accept this. Watch the Postgres image version, keep the dump-and-restore path tested (item 2), and if the cluster ever becomes unworkable, the nightly dump restores into any other Postgres (including a different host). This is a decision the owner can reopen at any time; it is not a technical dead end.

## 3. How Aspire fits

Aspire is the local orchestrator and the app model; Fly is where it runs in production. **Locally, Aspire runs each of our projects (Api, Web, Sync) as its own process with its own port and dashboard entry, and runs PostgreSQL as a container.** Projects are not containers by default; they are packaged into the one production image only when we build for Fly. Aspire can also run a project from its Dockerfile, which we use as an occasional smoke test (a `local-container` run) to prove the production image and supervisor start correctly before deploying. Aspire does not deploy to Fly directly, so each deployable project gets its own `Dockerfile` and `fly.<app>.toml`, built remotely by `fly deploy` exactly as in Tripperist.

Production configuration comes from Fly secrets and environment variables with the same keys Aspire injects locally (for example `ConnectionStrings__homey` or `DATABASE_URL` mapped at startup), so the same code runs in both places. Aspire's dashboard stays a local tool; production telemetry can use a small OpenTelemetry collector app as Tripperist does, if needed later.

## 4. Running locally against production

Goal: use the local Aspire app, with its debugger and dashboard, against the production API and/or database. This is powerful and can damage real data, so it is explicit and guarded.

The AppHost takes one mode, chosen at startup (for example `dotnet run --project src/Homey.AppHost -- --mode <name>`):

| Mode | Runs locally | Talks to | Typical use |
|---|---|---|---|
| `local` (default) | Postgres container, Api, Sync, Web | nothing remote | Normal development and tests |
| `prod-api` | Web only | The production API URL, with a credential | Develop UI against real data |
| `prod-db` | Api and Web | The production database through `fly proxy` (for example local port 15432 to `homey-db` 5432) | Reproduce a data bug, test a migration against a copy |

Guardrails (all required, not optional):

1. **Read-only by default.** `prod-db` connects with a read-only database role. Writing requires an explicit `--allow-prod-writes` flag and a typed confirmation.
2. **Sync never runs locally against production.** In `prod-db` and `prod-api` the Sync worker is disabled, so two schedulers cannot run the same sync. A database advisory lock in Sync enforces this even if someone forgets.
3. **No automatic migrations against production.** Migrations auto-apply only in `local`; for production they run as a deliberate deploy step.
4. **Impossible to miss.** A fixed banner in the web UI and a warning in the Aspire dashboard resource names ("homey-api (PRODUCTION)").
5. **Credentials are secrets.** The production API key or token and database password come from user-secrets, never from committed files.
6. **A scratch copy is better.** For anything that writes, restore a recent backup into the local Postgres container instead of using the production database. A helper script (`restore-prod-copy.ps1`) makes that one command.

Needs to be checked in the current Aspire version: how to model an externally hosted API and database in the AppHost (Aspire has support for connection strings and external services supplied by parameters; exact API names vary by version).

## 5. Script layout

```
fly-deploy.ps1          sections: 1 create app/db, 2 secrets, 3 deploy
fly-secrets.ps1         pushes values from a git-ignored .env to Fly
fly.toml                single-machine form: one process group "all"
fly.split.toml          example split form: groups api, web, sync (kept in the repo, not deployed)
Dockerfile              one image: publishes Api, Web, Sync; supervisor entrypoint; HOMEY_ROLES switch
docker/supervisor/      supervisor config for the three services
restore-prod-copy.ps1   restores a production dump into local Postgres
backup-offsite (job)    nightly pg_dump to external storage
version.json            nbgv versioning
```

## 6. Environments

| Environment | Where | Data |
|---|---|---|
| Local | Aspire on the developer PC | Seeded or restored test data |
| Production | Fly.io | Real data for the two buyers and the agent |

A separate Fly "staging" app set is not planned for now (cost and effort for two users); testing happens locally. Revisit if the agent view makes outages costly.
