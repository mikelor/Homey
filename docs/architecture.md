# Homey Architecture

Status: Draft v0.2. Revises section 3 of the original brief: single language (C#), Fly.io hosting, thin PC bridge.

## 1. Shape of the system

```
                  phone / browser
                        |
                 +------v------+        +------------------+
                 | Homey.Web   |        | Notifications    |
                 | (R2)        |        | email / push     |
                 +------+------+        +--------^---------+
                        |                        |
+--------------+  +-----v------+  +--------------+---+
| PostgreSQL   |<-+ Homey.Api  |<-+ Homey.Sync       |
| (source of   |  | minimal    |  | worker: schedule,|
| truth)       |  | APIs       |  | connectors,      |
+--------------+  +-----^------+  | rules, digest    |
                        |         +---------^--------+
                        |                   |
                 +------+-------+   +-------+---------+
                 | Download     |   | Connectors      |
                 +--------------+   | OneHome (cloud?)|
                                    | Import (files)  |
                                    +-------^---------+
                                            |
                                  +---------+---------+
                                  | PC bridge (optional)|
                                  | Zillow via browser |
                                  | pushes to Api      |
                                  +--------------------+
```

Everything above the PC bridge runs in one Aspire app model, locally during development and on Fly.io in production.

## 2. Components

| Component | Tech | Responsibility |
|---|---|---|
| Homey.AppHost | .NET Aspire | Declares Postgres, Api, Sync (and Web in R2); wires config and discovery; local dashboard. |
| Homey.ServiceDefaults | Aspire defaults | OpenTelemetry, health checks, HTTP resilience. |
| Homey.Domain | C# library, no I/O | Entities, merge and change-detection rules, criteria, **monthly-cost, score, and negotiation calculations**. Heavily unit tested. |
| Homey.Data | EF Core + Npgsql | DbContext, migrations, enum mapping. |
| Homey.Connectors | C# library | `ISourceConnector` implementations (OneHome, Import; Zillow optional). Read-only by contract. |
| Homey.Sync | .NET Worker Service | Scheduled run, per-source results, snapshots, events, digest, alerts, export generation. |
| Homey.Api | ASP.NET Core minimal APIs | Assessments, ratings, weights, read models, import/export endpoints, **agent-view and tour-request endpoints**, PC-bridge ingest endpoint, auth with role-scoped access. |
| Homey.Export | C# library | Simple Excel/CSV download and thumbnails (replaces the Python service). |
| Homey.Web | Blazor Web App (or React) | **Release 1:** mobile-first list, detail, what-changed, and edit pages. **Release 2:** map, drag-to-rank, partner views. |
| Homey.Bridge (optional, only if Zillow is enabled; not needed for OneHome, proven in R0) | small .NET console/service on the PC | Runs the Zillow connector against the signed-in browser and posts results to the API. Holds no database. |

Api, Web, and Sync are separate projects with separate entry points. Production runs them from one image on one Fly machine at first and can split them across machines by configuration alone (see [deployment.md](deployment.md) section 2).

Suggested solution layout:

```
Homey.sln
  src/  Homey.AppHost  Homey.ServiceDefaults  Homey.Domain  Homey.Data
        Homey.Connectors  Homey.Sync  Homey.Api  Homey.Export  Homey.Web
        Homey.Bridge
  tests/ Homey.Domain.Tests  Homey.Connectors.Tests  Homey.Api.Tests
```

## 3. Hosting

**Decision: Fly.io for production, Aspire for local development and testing.** The local Aspire app can also point at the production API or database, with guardrails. The full plan, including what we reuse from the Tripperist and PodSlacker `fly-deploy.ps1` scripts, the Fly app layout, and the local-to-production modes, is in [deployment.md](deployment.md).

**Access and security.** Sign-in is required from day one now that it is public (passkeys with ASP.NET Core Identity, or Microsoft Entra ID), with three roles: buyer, partner buyer, and agent (see the agent view in [product-design.md](product-design.md)). HTTPS only. Secrets in Fly secrets, never in the database, toml files, or logs.

## 4. Sources and connectors

```csharp
public interface ISourceConnector
{
    SourceKind Source { get; }
    Task<ConnectorHealth> CheckHealthAsync(CancellationToken ct);
    Task<FavoritesResult> GetFavoritesAsync(FavoritesList list, CancellationToken ct);
    Task<ListingDetail?> GetDetailAsync(string externalId, CancellationToken ct);
}
// FavoritesResult: Listings, ReportedTotal, IsComplete, Warning
```

| Connector | Role | Notes |
|---|---|---|
| OneHome | **Primary.** Favorites, saved searches, detail (price, status, tags, MLS #, HOA, list date). | Uses the open-source onehome-mcp (token or magic link) or calls its GraphQL API directly. Unofficial: pin the version, record fixtures. Read-only. Needs an expiry check and re-link alert. |
| Import | Always-available fallback, and the one-time migration. Also **add-by-link/address**. | CSV, JSON, the current xlsx, or a pasted URL or address, matched by MLS #. |
| Zillow | Optional, off by default, needs the owner's explicit opt-in. | Terms of Use prohibit automated access. Runs via the PC bridge only. Never retried after a bot challenge. |
| RESO / MLS | Later, only if the agent or a vendor offers licensed access. | |

The OneHome connector calls the GraphQL API directly from C# (decision D-05, 2026-12-08), so the hosted image has no Node.js. The API is unofficial: keep redacted fixtures, check the live schema regularly, and alert on GraphQL validation errors. Favorites come from `listingSentimentsSorted(isFavorite: true)`; details from `listingDetail`. See [r0-findings.md](r0-findings.md).

## 5. Daily sync

1. Trigger: schedule (default 07:00 America/Los_Angeles) or on demand.
2. For each enabled source: health check, read favorites (all pages), compare count to the reported total to set `IsComplete`.
3. Match listings to properties (source id, MLS #, normalized address); queue ambiguous matches.
4. Insert a snapshot only when the content hash changes; always bump `last_seen_at`.
5. Emit events: price changed, status changed, added, relisted, removed (complete reads only), passed.
6. Recompute derived values (monthly cost, score, negotiation signals) for changed homes.
7. Build the digest; classify each item by the rank of the home; send immediate alerts and batch the rest.
8. Refresh read models for the web pages. The Excel/CSV download is generated on request.

Per-source results (succeeded, partial, failed, skipped) are independent: one source failing never blocks another and never causes removals. Runs are idempotent.

## 6. Notifications

Default is a single email for the digest plus a push for urgent items. Channel choice is decision D-07. Candidates: email (SMTP/API), web push once the PWA exists in R2, ntfy, a Teams webhook. No message on a no-change day.

## 7. Library candidates (replacing Python)

| Need | Candidates | Check before adopting |
|---|---|---|
| Simple Excel download | ClosedXML (built on Open XML SDK); or CSV with no library | License; output must open in Excel with no repair prompt |
| Thumbnails | SkiaSharp; SixLabors.ImageSharp | ImageSharp's license terms depend on use; confirm for this project |
| Scheduling | Quartz.NET or the platform's scheduler | Hosted scheduler may make an in-process timer unnecessary |
| MCP client (if used) | Official ModelContextProtocol C# SDK | API names change between versions |

The download is a flat export of the shortlist, not a replica of today's multi-tab workbook, so no layout-parity test is needed.

## 8. Observability and safety

- OpenTelemetry traces: one per sync run with a span per source; structured logs; never log tokens.
- Connector health: Healthy, Degraded (token expiring within 3 days, partial list), Unhealthy (signed out, bot challenge). Shown in the digest.
- Retries: exponential backoff, 3 attempts, for transient errors only; no retry on bot challenges or 401/403.
- Dead-man alert if no successful run in 48 hours.
- Mass-removal guard: more than 30% of a list marked removed is held for review.
- Backups: nightly database dump to storage outside the primary host; keep 14 days. User data is also in the Excel/CSV download.

## 9. Testing

- Domain rules at 90%+ unit coverage, including the cost, score, and negotiation calculations with worked examples.
- Connector contract tests against recorded responses.
- Scenario tests: price cut, status change, add, remove, relist, pass, partial read, failed read, signed out.
- API integration tests with a real Postgres in a container.
- Download test: file opens in Excel and contains all user fields.

## Sync core (built in R1)

`src/Homey.Sync.Core` holds one routine, `SyncRunner.RunAsync(trigger)`, with three ways to start it: the daily schedule in the `Homey.Sync` worker (built), the command line `Homey.Sync --once` (built), and a manual trigger from the Api and a Refresh button (not built; needs sign-in). Triggers are recorded as `daily`, `manual` or `cli` in `sync_run`.

What a run does:

1. Takes a Postgres advisory lock (key 7245001) on its own connection. If another run holds it, it returns `AlreadyRunning` and writes nothing. The lock is released in a `finally`, so a crash cannot wedge later runs.
2. Manual runs are refused with a retry-after if any run started within `MinManualInterval` (default 5 minutes). Daily runs are never throttled.
3. Records a `sync_run` row (status running), then reads the favorites list (cards with price, status and last change).
4. For each favorite: creates the home if it is new, creates or links its OneHome `source_listing` by MLS #, and decides whether to read the full detail. Detail is read for tracked homes when it is the first sight, the card changed, or it is older than `DetailRefreshDays` (default 7). Homes the household has passed or discarded are never detail-read.
5. For every OneHome listing no longer in the favorites: marks it un-hearted (event), and still reads its detail if the household is still tracking the home (a toured home is refreshed even after it is un-hearted).
6. Compares the new observation with the stored one and writes `change_event` rows: price change (old and new), availability change, back on market (once per event, by timestamp), favorited and unfavorited. The first sight of a listing linked to an imported home writes no price or availability events, because the spreadsheet price was only a stale baseline.
7. Replaces only the OneHome-sourced `hoa_fee` rows; imported manual fees are left as the owner had them. Writes a `listing_snapshot` for every listing it checked, including the monthly HOA equivalent.
8. Ends the `sync_run` row as succeeded, `needs_new_link` (link rejected or expired), `blocked` (block page or rate limit; nothing is retried), `schema_drift` (a field disappeared) or `failed`, with a short message that never contains tokens.

Ownership: sync never writes `household_property`, `stage_history`, `assessment` or `rating`. A new favorite has a property and listing but no household row yet; read models treat that as a *New candidate*, and the first person action creates the row.

Tracked means: no household row yet, or a stage other than Passed, Toured: discarded, Closed or Lost.

### Daily schedule and `--once` (built in R1)

- **Daily:** `DailySyncService` waits until the next `Sync:DailyAt` (default 07:00) in `Sync:TimeZone` (default America/Los_Angeles, so 07:00 stays 07:00 across daylight saving; a time the clock skips runs an hour later). A run that fails or is blocked is **not retried the same day**; the next scheduled time always comes round. A crash in a run never stops the schedule.
- **Catch-up:** with `Sync:RunMissedOnStartup` (default true) the service runs at once on start if the most recent scheduled run did not happen, which also gives a brand-new install its first data. Local Aspire sets it to false, so starting the app locally never calls OneHome by surprise.
- **`--once`:** `dotnet run --project src/Homey.Sync -- --once [--migrate]` runs one sync with trigger `cli` and exits. Exit codes: 0 succeeded, 1 failed or schema changed, 2 needs a person (new link, or blocked), 3 nothing done (another sync is running, or `Sync:Enabled` is false).
- **Switches:** `Sync:Enabled=false` turns off both the scheduler and `--once`, which is how the local production modes keep two schedulers from running. `Database:MigrateOnStart` applies migrations at startup (set only by local Aspire; never against production).
- **Secrets:** the magic link comes from `OneHome__MagicLink` (environment, user secrets or a Fly secret), never from `appsettings.json`. The connection string comes from `ConnectionStrings__homey`, which Aspire sets.
- **Verified end to end (2026-12-08, scratch database):** import of the latest tracker (58 homes), then one real sync: 37 favorites checked, the 28 imported favorites linked with no events, 9 favorites not in the tracker recorded as new, every stage unchanged, 7 quarterly and 2 semiannual HOA fees mapped; a second run straight after wrote 0 events and took 18 seconds.

### Linking imported homes by address (built in R1)

Imported homes that are not on the OneHome favorites list would never be refreshed. Each run therefore looks up **tracked** homes that have no OneHome listing yet, by street number and street name, using OneHome's address search.

- **Exact MLS match only.** A search hit is trusted only when its MLS number equals the home's. A neighbor on the same street is never linked. If nothing matches, the home stays unlinked, the run counts a warning, and the miss is remembered (`property.one_home_link_checked_at`).
- **Retry weekly, not daily** (`Sync:LinkRetryDays`, default 7). At most `Sync:MaxLinkSearchesPerRun` (default 25) searches per run, oldest check first, so a big import cannot become hundreds of calls.
- **Passed, discarded, closed and lost homes are never searched.** Reconsidering one makes it tracked again, and it is linked on the next run.
- **Linking is a baseline, not news.** A newly linked home gets its detail read and a snapshot, but no price, availability or back-on-market event, because there was nothing earlier to compare with. Later runs refresh it like any tracked home, and real changes become events.
- **Visible:** `sync_run.homes_linked` counts links per run; unmatched homes add to `sync_run.warnings`.
- **Verified live (2026-12-08, scratch database):** after importing the latest tracker, one sync linked 3 homes the favorites list did not include (all Active), left no tracked home unlinked, searched no passed home, wrote no events for the linked homes, and changed no stage. The second run linked nothing and wrote 0 events (23 seconds).

## Digest (built in R1)

`src/Homey.Digest` turns what the sync recorded into one short message. It runs after every daily sync (whatever the sync's outcome, because a blocked or failed sync is itself news), or on demand: `Homey.Sync --digest-preview` shows it on screen and changes nothing; `Homey.Sync --digest` delivers it now.

**What triggers each tier** (rank is the best rank any buyer gave the home; the thresholds are settings):

| Tier | When | Where it shows |
|---|---|---|
| Urgent | A home ranked in the top `Digest:TopN` (default 5) goes pending, under contract, sold, withdrawn or similar, comes back on the market, or drops in price | Top of the digest, and in the subject ("2 urgent") |
| Today | The same events on homes ranked lower or unranked, price rises, new OneHome favorites, un-hearted homes | Normal section |
| Weekly summary | Price changes on homes ranked below `Digest:LowRankFrom` (default 15) | Only on `Digest:WeeklyOn` (default Monday); held, not lost, on other days |

Rules that keep it trustworthy:

- **Discarded homes never alert.** Passed, Toured: discarded, Closed and Lost are dropped.
- **One entry per home**, in its highest tier, listing every change in plain words ("Price dropped from $500,000 to $485,000 (-$15,000, -3.0%)", "Now pending").
- **Nothing to say, nothing sent.** No changes and a healthy sync means no message and no record. A sync that needs attention (link rejected, blocked, schema changed, failed, or no success for 36 hours) makes a digest even with no changes, with the problem at the top and, for a rejected link, the instruction to ask the agent for a new one.
- **Reported once.** Delivery happens first; only then are the included events marked (`change_event.digest_run_id`) and a `digest_run` row written. A failed delivery is recorded and the events stay unreported, so the next run retries them. Events older than `Digest:MaxEventAgeDays` (14) are never reported, so reconsidering an old home does not replay old news.
- **Never touches decisions**, and the HTML is one small self-contained page with no remote images, scripts or links.

**Delivery** is by channel, set in `Digest:Channels` (empty means file):

- `file` (default): writes `digest-YYYYMMDD-HHmmss.txt` and `.html` to `Digest:OutputFolder` (git-ignored `digests/`). Nothing leaves the machine.
- `email`: SMTP to one address (`Digest:Smtp:Host`, `Port`, `UseSsl`, `User`, `From`, `To`). The password is a secret (`Digest__Smtp__Password`), never in `appsettings.json`. A missing setting stops startup with a clear message instead of failing at 07:00. **Built and unit-tested, but never sent for real**: it needs a mail account the owner chooses, and nothing has been emailed.

D-07 (which channel is the real one) is still open: file and email exist now, push notifications wait for the web app.

**Verified live (2026-12-08, scratch database):** after importing the tracker and one real sync, the preview showed a Today section with the 11 new favorites, "Tracking 41 homes" and "11 new favorites waiting"; `--digest` wrote the two files and recorded one `digest_run` with all 11 events marked; running it again said nothing to report. The HTML had no links, scripts, images or token text.

## Web pages and the Api behind them (built in R1)

Two projects, as designed. **Homey.Api** is internal: it holds the read models and every edit, and is meant to be reachable only on the private network. **Homey.Web** is what people open: server-rendered Blazor pages with ordinary HTML forms (no live connection, so it works on a bad phone signal and a refresh never repeats an action). Web signs the person in, then calls the Api with a shared service key and the buyer's id. Shapes shared by both are in `Homey.Contracts`; the score and monthly-cost maths are pure functions in `Homey.Domain`.

**Pages** (mobile-first, bottom navigation on a phone):

| Page | What it does |
|---|---|
| Homes (`/`) | Ranked cards: rank, nickname, address, price, total monthly cost, stage, availability, score, and the latest change in plain words. Tabs for Active, Passed and All. Shows how many new favorites are waiting, a banner when the OneHome sync needs attention (including "ask your agent for a new link"), and a **Refresh from OneHome** button (a manual sync, throttled to once every 5 minutes). |
| Home (`/home/{id}`) | Nickname, facts, price and total monthly cost with its breakdown, every HOA fee with its frequency and the monthly total (and "HOA unknown" vs "No HOA"), price-history line, recent changes, your rank, ratings and notes, the decisions you can make (with reason chips), and the history. |
| What changed (`/changes`) | The feed of price changes, status changes, back-on-market and new favorites for tracked homes, grouped by day. Discarded homes never appear. |
| Settings (`/settings`) | Your mortgage numbers (typed as percent), the CSV download, sign out. |

**Rules the pages follow:**

- **No made-up money.** The total monthly cost appears only after the owner fills in rate, down payment and insurance; until then the pages say so. Property tax comes from the listing, then an override, then the owner's rate.
- **Stage changes follow the lifecycle** ([listing-lifecycle.md](listing-lifecycle.md)): passing needs at least one reason chip, reconsidering needs a reconsider reason, and every change is written to the history. In R1 the offer stages and a two-buyer discard are not offered; they arrive with the negotiation plan and partner sign-in (R2).
- **Edits cannot silently overwrite each other.** The rating form carries a version; saving from a stale page is refused with a message. The first edit of a new favorite creates its decision row.
- **Everything typed is escaped.** Nicknames, notes and listing text cannot inject markup. Pages carry a strict Content-Security-Policy (no inline scripts or styles, no framing) and the usual hardening headers.
- **Forms are CSRF-protected.** Every action binds its form as a handler parameter so the framework checks the antiforgery token; a post without the token is refused. (A test caught an early version that read the form by hand and skipped the check.)
- **CSV export** is formula-safe (cells that start like a formula are neutralized) and opens in Excel as UTF-8.

**Sign-in is Google (D-12), set up by the owner.** Google proves who someone is and the allow-list decides who may enter: only a buyer with that verified Google email in the database gets a session, with one plain refusal message for everything else. Steps and settings are in [google-sign-in.md](google-sign-in.md). Until a Google client id and secret are configured, the only way in is a local development sign-in that exists only in the Development environment; in any other environment the site refuses everyone, and the Api likewise refuses every call unless a service key is configured.

**Verified live (2026-12-08):** with a scratch database (the imported tracker plus one real sync), the pages were used in a phone-sized browser: sign in, enter mortgage numbers (every home then showed its all-in monthly cost), edit a rank and a rating (score recalculated, notes kept), try to pass a home with no reason (refused with a message), then pass it with reasons (stage, reasons, note and history all showed, and only "Reconsider" was offered).

### Turning on the digest email (Gmail)

Email is configured the same way as everything else, from several places. Highest wins: command line, environment variables (a `.env` file loaded by `local-env.ps1` becomes these), user secrets, `src/Homey.Sync/appsettings.Local.json` (git-ignored; copy `appsettings.Local.example.json`), then the committed `appsettings.json`, which holds only the Gmail server defaults (`smtp.gmail.com`, port 587, SSL). **The recipient and the login never go in committed files**, because the repository is public.

| Setting | `.env` name | Meaning |
|---|---|---|
| `Digest:Smtp:To` | `Digest__Smtp__To` | Where the digest goes |
| `Digest:Smtp:From` | `Digest__Smtp__From` | The sender (the Gmail account that owns the app password) |
| `Digest:Smtp:User` | `Digest__Smtp__User` | The Gmail login (usually the same address) |
| `Digest:Smtp:Password` | `Digest__Smtp__Password` | A Google **app password** (Google Account, Security, App passwords; needs 2-Step Verification). A credential: never in a committed file, never in chat |
| `Digest:Channels` | `Digest__Channels__0`, `__1` | `file` and `email`. Email is off until `email` is listed |

Steps: set the password line in `.env`, run `Homey.Sync --digest-test` (sends one clearly labelled test message with no homes in it, and refuses with a list of the missing setting names if anything is not set), then add `email` to the channels. If email is turned on while a setting is missing, the worker stops at startup and names the missing keys, instead of failing at 07:00. A failed delivery is recorded and retried at the next digest; nothing is lost.

