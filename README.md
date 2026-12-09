# Homey

Homey helps a home buyer find their next home. It watches the homes you favorite on OneHome (and optionally Zillow), tells you each morning what changed, and helps you *decide*: total monthly cost, a weighted score you control, negotiation signals, per-person ratings, and tour support.

It started as a daily "check my Zillow favorites" routine that rebuilds an Excel tracker. Homey replaces the fragile parts of that routine (browser scraping, Excel as the database, rules buried in a prompt) with a small .NET Aspire application backed by PostgreSQL, and replaces the spreadsheet with mobile-friendly web pages (a simple Excel/CSV download remains for backup and sharing).

> **Status:** design phase. No code yet. The documents below are the starting point for collaboration; nothing in them is a hard requirement unless it says so.

## Documents

| Document | What it covers |
|---|---|
| [docs/product-design.md](docs/product-design.md) | Start here. Vision, users, what changes versus the original brief, features, release plan, success metrics. |
| [docs/architecture.md](docs/architecture.md) | Components, sync flow, connectors, tech choices. |
| [docs/listing-lifecycle.md](docs/listing-lifecycle.md) | The stages a home moves through, state diagrams, transition rules, tour sub-flow. |
| [docs/future-considerations.md](docs/future-considerations.md) | Ideas and questions deliberately parked, with what would reopen each. |
| [docs/local-aspire.md](docs/local-aspire.md) | Running everything on one laptop with Aspire, with a database that keeps its data, backups, and what to watch for. |
| [docs/deployment.md](docs/deployment.md) | Fly.io production, local Aspire, and running local against production safely. |
| [docs/r0-spike-plan.md](docs/r0-spike-plan.md) | The one-week R0 spike: questions, day-by-day plan, rules, exit criteria. |
| [docs/r0-findings.md](docs/r0-findings.md) | Running log of what the spike has found. |
| [docs/google-sign-in.md](docs/google-sign-in.md) | Setting up Google sign-in and the list of who may come in. |
| [docs/data-model.md](docs/data-model.md) | Entities, ownership rules, derived values (monthly cost, score, negotiation signals), mapping from the spreadsheet. |
| [docs/decisions.md](docs/decisions.md) | Open questions and decisions log. Please answer these inline in a PR or edit directly. |

## Source material

[Backgrounder/](Backgrounder) holds the originals this design grew from:

- `Homey_ Brief & Architecture.docx`: the early product brief (v0.1). A suggestion, not a spec.
- `favorites_tracker.xlsx`: today's working tracker (tabs: Favorites, Toured, Map, Removed, OneHome Only, Summary).

## Principles

1. **Value first.** Ship the back end (sync, history, digest, export) before new screens.
2. **Help decide, not just track.** Cost, score, and negotiation leverage beat a longer list of fields.
3. **Read-only toward the listing sites.** Homey never favorites, saves, contacts, or requests tours, and never works around bot checks.
4. **People own their opinions.** Sync never writes ratings, notes, rank, or status.
5. **One language, few moving parts.** C# and PostgreSQL, hosted cheaply.

## Planned stack

.NET Aspire, ASP.NET Core minimal APIs, EF Core + Npgsql, a .NET worker for sync, PostgreSQL, and (release 2) a web UI. See [docs/architecture.md](docs/architecture.md).
