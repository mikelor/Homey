# R0 Findings (running log)

Dated notes from the R0 spike. Plan: [r0-spike-plan.md](r0-spike-plan.md). Nothing here is confirmed against the real account until marked **verified**.

## R0 summary (closed 2026-12-08)

**Outcome: the plan holds.** OneHome can be the primary source, read directly from C#, from Fly, with no PC bridge. Four design changes came out of it (below). One question (token lifetime) is still being measured and does not block R1.

### Exit criteria

| Criterion | Status |
|---|---|
| Q1 to Q10 answered | **Met, except Q5 (token lifetime) which is running**, and Q7 (agent recommendations), which was found in the schema but not called. Both are low risk for R1. |
| D-05 decided | **Met: direct GraphQL from C#.** |
| Field-coverage table | **Met** (below). |
| Cloud vs PC settled; docs updated | **Met: Fly works; PC bridge only for Zillow.** product-design 3.2 and architecture updated. |
| Fixtures committed in redacted form | **Met:** [`tests/fixtures/onehome/`](../tests/fixtures/onehome/README.md) (not yet committed to git; nothing is committed yet). |
| Fixtures replay in an offline test | **Met in R1 (2026-12-08):** `tests/Homey.Connectors.Tests` parses every fixture offline (38 tests passing): availability and event mapping, multi-HOA fees and the monthly equivalent against OneHome's own total, tax and year built, and the schema-drift and partial-data error shapes. |
| R1 sizing revised | **No change: about 3 to 4 weeks.** Savings from dropping the bridge are offset by per-home detail reads and importer rules. |
| Affected decisions updated | **Met**: D-05, D-16, D-19 (see decisions.md). D-01 and D-20 wait for the agent. |

### Field coverage (Homey field to source)

| Homey field | Source |
|---|---|
| Address parts, beds, baths, sq ft, lot, year built, property type | OneHome (listing card or detail) |
| List price, previous price, status, latest change event and time | OneHome |
| Price history, days on market | **Derived by Homey** from daily snapshots (OneHome gives only the latest change; list date not requested yet) |
| HOA fees (up to three, with frequency), monthly HOA total | OneHome; Homey checks the total |
| Annual tax | OneHome (year often empty); owner's rate when missing |
| Favorited and when | OneHome (household level only) |
| Photos, remarks, open houses, virtual tour links | OneHome (open house and remarks seen in the schema; photos via card media) |
| MLS # | OneHome (`ListingId`); the join key to the spreadsheet |
| Insurance, PMI, rate, down payment | **Manual** (D-11) |
| Nickname, rank, stage, ratings, notes, tours | **Manual** (Homey owns these) |
| Notes and tour requests on a listing in OneHome; agent recommendations | Available in the schema, not used yet (candidates for R2/R3) |

### Design changes caused by R0

1. Connector is a direct C# GraphQL client with a schema check and fixtures (D-05).
2. The PC bridge is dropped for OneHome; it exists only if Zillow is enabled.
3. Sync discovers through the favorites list but **refreshes every tracked home by detail reads**, so a non-favorite like a toured home still raises alerts.
4. Importer and sync rules (MLS # match; un-hearting is not leaving the market; up to three HOA fees; household-level favorites) are in [data-model.md](data-model.md).

### Carried forward

| Item | Next step |
|---|---|
| Token lifetime (Q5) | Run `spike\check-session.ps1` at about 1, 8 and 24 hours; log is `spike/raw/session-checks.log`. Then delete `spike/raw/session.txt`. If the token dies quickly, the design needs the re-link alert early in R1. |
| D-01 agent reply | Record it in decisions.md when it arrives. If the agent objects to automated reads, the fallback is manual add-by-link plus alert emails (D-20). |
| D-19 | Closed 2026-12-08: no county data integration for now (see [future-considerations.md](future-considerations.md)). |
| D-20 / S5 | Needs a sample alert email from the agent. |
| Cleanup | `spike/OneHomeProbe` and `spike/check-session.ps1` are throwaway; the Aspire skeleton in `src/` is kept. Raw captures in `spike/raw/` contain personal data and are git-ignored; delete them when no longer needed. |
| Open schema leads | `listingNotes`, `agentRecommendations`, `alerts`, `driveTime`, `groupDetails`. |

---

## Day 1 (2026-12-07)

### Skeleton (S3, partly)

- Created `src/` with `Homey.slnx`, `Homey.AppHost`, `Homey.Api`, `Homey.Web` and `Homey.Sync` (empty templates), plus a Postgres container with a data volume. The projects use the .NET 11 SDK, and Aspire is 17.0.1 using the current `AddDotnetProject` pattern (not the obsolete `AddProject<T>`).
- **Verified:** one command (`dotnet run --project src/Homey.AppHost`) starts Postgres, Api, Sync and Web as separate processes, all healthy, and the dashboard works. Docker Desktop must be running first (it was not, and had to be started).
- The Aspire CLI is present (`aspire run`, `aspire describe`, `aspire stop`). The Aspire templates package is not installed, so the AppHost was written by hand.
- Not yet checked: external Postgres and external API URL modes for `prod-api` and `prod-db`.
- Node.js is not installed on this machine. Running onehome-mcp (day 2) needs it, which is itself an argument for the direct path (D-05).

### How onehome-mcp works (read from its source, not yet run)

Source: [chrischall/onehome-mcp](https://github.com/chrischall/onehome-mcp), MIT license, version 1.2.1 (2026-11-04). The README says it is AI-developed and used at your own discretion. It has no terms-of-use or rate-limit guidance.

| Topic | What the source shows |
|---|---|
| Credential | The agent's magic link carries a `token` parameter (an "email token"). It is exchanged at `POST services.onehome.com/api/authentication/checkToken` (JSON body `emailToken`) for a `sessionToken`, the bearer JWT. A three-part JWT can also be used directly. |
| Data calls | `POST services.onehome.com/graphql` with `Authorization: Bearer`, operation name, query and variables. |
| Headers | The client sends `Origin` and `Referer` of `portal.onehome.com` and a fixed desktop Chrome `User-Agent`, so it presents itself as the OneHome portal. |
| Expiry | Read from the JWT `exp` claim. No proactive refresh and no retry on 401. If the bearer has expired and the source is an email token, it re-runs checkToken once; if that is still expired it fails. A pasted JWT just fails. |
| Errors | 401/403 means rejected token. A CDN/WAF block is detected and reported separately as an edge block. checkToken failure says to ask the agent to resend the link. |
| Stated lifetime | None in the README. Must be measured (Q5). |

### Early answers and new questions

| Question | Early read | Status |
|---|---|---|
| Q1 favorites | **No favorites operation exists** in the library. The nearest are the saved-search operations (`GetSavedSearchBySearchId` returns `listingIds`; `GetSavedListings` returns listing cards). The agent may deliver favorites as a saved search or collection. Must confirm what the buyers' link actually exposes. | open, day 2 |
| Q2 fields | The detail query (`ListingById`) requests list price, previous list price, major change type and timestamp, close price, year built, **association fee and frequency**, annual tax and year, remarks, rooms, open houses. | open, to verify with real data |
| Q3 price history | **No history operation.** Only the current price, the previous price and the last major change (type, timestamp). Homey must build history from daily snapshots, as the design assumed. | open, likely confirmed |
| HOA (new) | The query shows a **single** association fee and frequency. Multi-HOA breakdowns, which the portal shows, may live in other fields or only in the portal. Check the raw response and the portal for a home with several HOAs. | open, important for D-14 and the data model |
| Q4 MCP vs direct | The wire protocol is small: one checkToken call plus plain GraphQL POSTs with seven documented operations. A direct C# client looks feasible and avoids Node.js. | leaning direct |
| Q6 cloud IP | The library has explicit edge-block detection, which suggests WAF blocks do happen. Must test from Fly. | open, day 4 |

### Concerns to settle before the live run

1. **Impersonation headers.** The library mimics the portal's origin and a browser user agent. A direct client should send an honest `User-Agent` (for example `Homey/0.1`) first and add the portal `Origin` and `Referer` only if calls fail without them. If they are required, record that as a terms-of-use risk for the owner to accept or reject (similar to D-10 for Zillow). Faking a browser is not the same as the agent's read-only permission.
2. **The magic link is a credential** that may also identify the buyers and agent. It goes in user secrets only, and fixtures must be redacted.
3. **Unofficial and AI-written.** The operation shapes were captured from the portal's own web app (2026-05-26) and can break without notice. Pin them and keep fixtures.
4. The agent's answer to D-01 is still pending. The live run is limited to a few manual, read-only calls until it arrives.

### Next (day 2)

- Owner puts the magic link or token into user secrets (`dotnet user-secrets` on `Homey.AppHost`).
- Install Node.js only if the MCP path is still wanted for comparison. Otherwise go straight to a small direct C# client (day 3 work, moved forward).
- First live calls, in order: checkToken, `GetOneHomeUser`, the saved-search operations. Stop at any challenge, block or rate limit.

## Day 2 (2026-12-07): first live read-only calls

Tool: `spike/OneHomeProbe` (C# console, throwaway). It reads the link from `OneHome__MagicLink` and writes raw responses to `spike/raw/` (git-ignored, contains personal data). About 8 requests in total, paced one second apart.

| Item | Result |
|---|---|
| Token exchange (checkToken) | **Verified: works.** HTTP 200 with an **honest `User-Agent` and no portal `Origin`/`Referer`**. The impersonation headers the library sends were not needed (from the home PC). |
| checkToken response | Returns the session token plus ids for group, saved search, contact, agent and MLS, and a `contact` object (personal data). |
| Session token | A 3-part JWT with claims `AOTF-TOKEN-PAYLOAD`, `jti`, `iat`, `nbf`. **There is no `exp` claim**, so expiry is enforced by the server or in the opaque payload. Lifetime is still unmeasured (Q5): retest by reusing the same token after hours and days. |
| Saved search | Read works. It is the **agent's saved search** (`AGENT_SAVED_SEARCH`, active) with **169 listing ids**, not a favorites list. |
| Listing cards | Read works. 50 of 169 returned (one page; paging not yet exercised). All 50 had status Active in this sample. Each card has price, previous price, change type (`PriceChange`, `BackOnMarket`, `NewListing`) and change timestamp. |
| Library bug | The library's `UnparsedAddress` field is **undefined in the live schema** (GraphQL validation error). Removed it; the address is built from the street parts. The unofficial API has already drifted from the library, which supports writing our own client and keeping fixtures. |
| Listing detail | Read works. HOA fee and frequency came back for one home (101, Quarterly) and empty for the other. Tax annual amount returned. `TaxYear` came back empty, and `YearBuilt` is a decimal. |

### What this changes

- **Q6 (cloud IP) and the honest header question** are partly answered: the home PC works with an honest user agent. The Fly test is still needed.
- **Q3 (price history):** confirmed as predicted. Only current price, previous price and the last change event. History must come from daily snapshots. The `NewListing`, `BackOnMarket` and `PriceChange` events with timestamps are enough to seed negotiation signals (back-on-market, recent cuts).
- **Q1 (favorites) is not answered.** What the link exposes is the agent's search of 169 homes. The buyers' own favorites may sit behind a different operation that the library does not have. Options: (a) ask which homes the buyers have favorited and look for a favorite flag or list in the schema, (b) treat the agent's saved search as the pool and let Homey's own *New candidate* and rank act as the favorites, (c) ask the agent to put chosen homes in a separate collection. This is a design decision for the owner (see below).
- **Sync volume:** 169 homes means paging (4 pages of 50) and 169 detail calls for a full refresh. A daily sync should refresh details only for homes that are in Homey (not passed) or whose change timestamp moved.

## Day 2, later: favorites found (2026-12-07)

Introspection is enabled on the GraphQL endpoint (one standard query, 236 types). It showed the schema has "sentiment" operations that back the portal's favorite hearts. Three more read-only calls confirmed them.

| Item | Result |
|---|---|
| Favorites list | **Verified: readable.** `listingSentiments(groupId, type: true, pageInput)` returned **27 favorited homes** (id, `affinity`, `timestamp`). `listingSentimentsSorted(groupId, isFavorite: true, browseParameter)` returns the same 27 as full listing cards in one call, with price, previous price, status and change event. This is the favorites list the design assumed. |
| Statuses seen | In the 27 favorites: 25 Active, **1 Pending**, **1 Coming soon**. Pending and Coming soon are exactly the market-availability changes the sync must flag. |
| Dislikes | `type: false` returned none. The portal also has a dislike concept (`includeDislikes` on listing queries); dislikes could feed an automatic *Pass* suggestion later. |
| Timestamps | The sentiment `timestamp` is epoch milliseconds, a favorited-at time. Useful for ordering and for "newly favorited" detection. |
| Per-person favorites | **Not available so far.** `createdBy` and `updatedBy` fail with a server-side data-fetching error (`GE20000`), so who hearted each home could not be read. Treat favorites as one household list unless this changes. Do not request those fields in the sync. |
| Schema extras worth a look in later releases | `listingNotes` (agent and consumer notes per listing, including tour requests), `agentRecommendations` (homes the agent recommends, for R3 suggestions), `alerts`, `planner`, `groupDetails`, `driveTime`, `routeTravelTime`. |
| Schema drift | The library and the live schema already disagree (`UnparsedAddress`). The introspection output is kept in `spike/raw/` so the client can be validated against the schema. |

### Effect on the plan

- Q1 (read favorites): **answered, yes.** The fallback decision is not needed.
- Q7 (saved searches and agent recommendations): saved search readable; `agentRecommendations` exists, not yet called.
- D-05: the direct C# path is clearly viable (the probe is about 200 lines). Leaning direct; the MCP path adds Node.js and carries a stale schema.
- Sync design: one call (`listingSentimentsSorted`) gives the favorites list with status and price events. A daily sync then needs detail calls only for new or changed homes (HOA and tax come from `listingDetail`).
- Still open: token lifetime (no `exp` claim), cloud-IP behavior, multi-HOA breakdown, paging beyond 50, per-person favorites, and the agent's reply to D-01.

## Day 3 (2026-12-07 to 08): HOA, paging, sync cost, token check, D-05

| Item | Result |
|---|---|
| **Multi-HOA (Q2, key finding)** | **Verified: OneHome returns up to three association fees per home**: `AssociationFee`/`AssociationFee2`/`AssociationFee3`, each with its own frequency, plus names for the first two and an `AssociationYN` flag. It also returns a computed `customProperty.AssociationFeeTotal` already **normalized to monthly** (for example 76/month + 118/quarter + 160/quarter = 168.67/month, which checks out). In the first 9 of 27 favorites: 9 had a fee, 4 had two fees, 1 had three; mixes of Monthly and Quarterly were common. This matches the `hoa_fee` table in [data-model.md](data-model.md) and supports importing fees per row rather than the single "HOA (imported)" row. |
| Other fees | `customProperty` has `AdditionalFee`, `MembershipFee` and their frequencies, empty on the 9 homes sampled. Keep them in the model, expect few. |
| Tax | `TaxAnnualAmount` present on all 9; `TaxYear` empty on all 9, so treat the year as unknown. `TaxAssessedValue` is available in the schema. Tax is the *listing's* number, which may not match the buyers' real bill: D-19 (county records) stays relevant. |
| Paging | **Works.** `listingSentimentsSorted` reports `totalElements` and `totalPages`; a requested page of 10 returned 9 per page (27 homes over 3 pages, all distinct). The client must loop on `totalPages`, not on "got fewer than requested". |
| Sync cost (Q10, partial) | About 0.5 s per detail call (14 s for 9 details including the 1 s pacing I added). A full pass over 27 favorites is roughly 30 requests, under a minute even when paced politely. Memory and Fly sizing are not measured yet. |
| Token lifetime (Q5, started) | The magic link exchanged successfully on at least 8 separate runs over about an hour, so it is **reusable**, not one-time. The session token (3-part JWT, no `exp` claim) was saved to the git-ignored `spike/raw/session.txt` at 2026-12-08 03:09Z. A first reuse check at age 0 passed. Re-run `spike\check-session.ps1` after about 1 hour, 8 hours and 24 hours; results append to `spike/raw/session-checks.log`. Delete `session.txt` when the spike ends. |

### D-05 verdict (proposed): call the GraphQL API directly

- Everything needed worked from a plain C# `HttpClient` with an honest user agent: one token exchange and a handful of GraphQL operations.
- onehome-mcp was not run (Node.js is not installed, and it would add Node.js to the hosted image). Its source also lags the live schema (`UnparsedAddress`), and it lacks the favorites operation Homey needs; we found it by introspection.
- Cost of going direct: we own the queries. Mitigations: keep redacted fixtures, run a schema-validation test (introspection) in CI or on a schedule, and alert when a sync gets GraphQL validation errors.
- Not yet proven against the real service from a cloud IP (Q6).

### Still open after day 3

Q5 (lifetime, running), Q6 (Fly IP test, needs the owner's go-ahead), Q7 (agent recommendations not yet called), Q9 (spreadsheet match rate), S1 to S5, and the agent's reply to D-01.

## Q6: cloud IP test (2026-12-08)

| Item | Result |
|---|---|
| Test | One throwaway Fly app (`homey-r0-probe`, shared-cpu-1x, 256 MB, region **lax**) ran the same probe as the PC: token exchange, then the favorites list in pages. The magic link was passed as a staged Fly secret. |
| Result | **Verified: works from a Fly cloud IP.** checkToken returned HTTP 200 and the favorites read returned the same 27 homes over 3 pages, with the same honest user agent and no portal headers. No edge block, CAPTCHA or rate-limit response. |
| Consequence | **OneHome does not need the PC bridge.** The Sync service can run on Fly. The PC bridge remains only for Zillow, and can be dropped if D-10 stays "off". Update [architecture.md](architecture.md) and [product-design.md](product-design.md) 3.2 accordingly. |
| Side checks | Region `lax` accepted for the app and machine (S2, partly). A self-contained linux-x64 build of the probe is 77 MB; the image was 59 MB; the machine was created and running in about 4.5 s. |
| Cleanup | The app was destroyed (which removes the staged secret) and the local build files deleted. Verified: no `homey` app remains in the Fly account. |
| Caveat | One run from one Fly IP. Cloud IPs can be blocked later without notice; keep the edge-block detection and the "ask the agent for a new link" fallback. |

## Q9: spreadsheet match (2026-12-08)

Method: parse the workbook (zipfile, no Excel needed) and match each row to the 27 OneHome favorites by MLS #, then by street number and name. Counts only; rows with a blank Name count as unmatched (likely blank or total rows, to be skipped by the importer).

| Sheet | Rows | Matched by MLS # | Matched by address only | Not in OneHome favorites |
|---|---|---|---|---|
| Favorites | 19 | 14 | 0 | 5 |
| Toured | 3 | 0 | 0 | 3 |
| Removed | 23 | 1 | 0 | 22 |
| OneHome Only | 7 | 7 | 0 | 0 |

- **MLS # is a reliable key.** Every row has one, every match came from it, and the address fallback found nothing extra. The importer can match on MLS # and keep address as a check.
- **14 of 19 current favorites and all 7 OneHome-only rows link automatically.** Together that is 21 of the 27 OneHome favorites; **5 OneHome favorites have no spreadsheet row** (new since the sheet was last updated, or never tracked) and will arrive as *New candidate*.
- **The 3 toured homes did not match.** They are no longer in the OneHome favorites (probably sold, off market, or un-hearted after touring). The importer must therefore create them from the spreadsheet alone (stage from My Status, address, MLS #, notes) with no live link, and mark market availability "unknown" until a lookup finds them. This is an important case: a toured home must never be dropped because OneHome no longer lists it as a favorite.
- **Removed rows (22 of 23)** are mostly absent from OneHome favorites, as expected; import them as *Passed* history with no link. One of them is currently a OneHome favorite again: flag it as a possible reconsider instead of silently resurrecting it.
- **5 current Favorites-sheet rows are not OneHome favorites** (4 named plus one blank-name row). Likely causes: they were Zillow-only favorites (the agent's mirroring request, D-01 item 3) or have left the market. They stay in Homey as unlinked rows until the agent mirrors them or a link is added by hand.
- **Not yet done:** looking up the 8 unmatched current rows (5 plus 3 toured) by address or MLS # in OneHome search to see whether the listings still exist and what status they have. Cheap (about 8 read calls) and would tell us how much "unlinked" really means.

### Importer rules this implies (to add to data-model.md migration table)

1. Match on MLS #; address is only a sanity check.
2. Never drop a row because OneHome does not return it; import it unlinked.
3. Sync must treat "no longer a favorite" and "no longer on the market" as different facts: un-hearting must not change a buyer stage, and a home that disappears from OneHome favorites after the buyers toured it stays *Toured*.
4. Skip rows with no address and no MLS #.

### Q9 follow-up: lookup of the 7 unmatched homes (2026-12-08)

The 7 named rows that were not OneHome favorites (4 from Favorites, 3 from Toured; the 8th was a blank-name row) were searched by street address (`listingSuggestionsSearch`), then read with `listingDetail`. About 14 read calls.

| Result | Count |
|---|---|
| Found in OneHome, and the listing's MLS # equals the spreadsheet's | **7 of 7** |
| Status Active | 6 |
| Status **ActiveUnderContract** | 1 (changed 2026-12-07, one day before the lookup) |

- **"Unlinked" is a rare, solvable state.** All 7 still exist in OneHome and match by MLS #. They are simply not favorited there (Zillow-only favorites, or un-hearted). The importer can link them automatically by an address search and an MLS # check, with no hearting required. This also proves the **add-by-address** feature planned for R2 works with the same call.
- **All 3 toured homes are still Active on the market.** So "not in favorites" after a tour means the buyers un-hearted them, not that they sold. Reinforces the rule that sync must never change a buyer stage because a home left the favorites list.
- **New availability value: `ActiveUnderContract`** (in addition to Pending, Coming soon, Active). The schema's change-type list is: Active, ActiveUnderContract, BackOnMarket, Canceled, Closed, ComingSoon, Deleted, Expired, Hold, NewListing, Pending, PriceChange, Withdrawn. The availability enum in [listing-lifecycle.md](listing-lifecycle.md) and [data-model.md](data-model.md) should map these explicitly. `PriceChange`, `NewListing` and `BackOnMarket` are events, not availability states.
- One of the 4 Favorites-sheet homes went under contract the day before the lookup: a real example of an alert the owner would want ("a spreadsheet row you track just went under contract") even though it is not a OneHome favorite. Consider syncing every home in Homey, not only OneHome favorites, via per-home detail reads. That changes the sync design: favorites list for discovery, detail reads for everything Homey tracks.

## Secondary checks (2026-12-08)

### S2: Fly Postgres (reopens D-16)

| Finding | Source |
|---|---|
| **Self-managed ("unmanaged") Fly Postgres is archived: no longer maintained, and Fly Support will not help with it.** Its docs are hidden from navigation and search. The D-16 choice of self-managed Postgres rested on it still being a sound option; it is not. | [docs.fly.io/unmanaged-postgres](https://docs.fly.io/unmanaged-postgres) |
| **Fly Managed Postgres Developer plan: $4 per 30 days**, storage included. Primary plus replica (shared-cpu-1x, 256 MB each) with **automatic failover**; 1 GB growing to 5 GB; up to 20 connections; one daily backup **kept for 1 day**; no point-in-time restore; no Fly Support on this plan. | [Developer plan](https://docs.fly.io/postgres/developer-plan.md) |
| Basic plan: $38/month (shared-2x, 1 GB) plus $0.28 per GB of storage; adds connection pooling and support; backups are kept longer with point-in-time restore (reported as 10 days; confirm on the pricing page before relying on it). | [Managed Postgres overview](https://docs.fly.io/postgres) |
| **`lax` (Los Angeles) can host Managed Postgres.** | [Regions reference](https://docs.fly.io/reference/regions.md) |
| There is no automated migration into it; use `pg_dump` and `psql`. | overview |

Implications:

- Homey's database is tiny (tens of homes, a few thousand history rows), so the **$4 Developer plan fits** (5 GB, 20 connections, 256 MB are enough for three small processes). It is also cheaper than running our own two-node cluster and gives failover, which self-managed never had.
- The 1-day backup retention is short, so the **mandatory nightly encrypted `pg_dump` to OneDrive stays**, unchanged. That is now the real long-term backup.
- Upgrade path: Basic at $38 if the household wants point-in-time restore or support.
- **Option offered (declined):** change D-16 from self-managed to **Fly Managed Postgres, Developer plan, region `lax`**, keep OneDrive backups, and revise [deployment.md](deployment.md) (drop the Postgres machine and volume from the deploy script; use `fly mpg create` and attach instead). **Owner's final decision 2026-12-08: keep standard self-managed Fly Postgres and never use Fly Managed Postgres** (the risk above is accepted; see D-16 and [deployment.md](deployment.md) section 2).

### S1: Clark County Assessor data (D-19)

- **No public API.** The Assessor sells bulk data files (secured and unsecured rolls, sales history) by subscription or data-request form, and a separate GIS subscription is $7,500 a year. Free downloads are limited to GIS layers such as parcel boundaries and books. The web parcel lookup is for people, not for automated use, and its terms are unchecked. ([Assessor data files](https://www.clarkcountynv.gov/government/assessor/datafiles))
- Assessed values do not give tax dollars in Nevada (the county's own fact sheets say so), so even bought data would need tax-district rates to estimate a bill.
- **Recommendation: do not build county-records integration.** Use the listing's `TaxAnnualAmount` (present on all homes sampled) and let the owner set a tax-rate assumption (D-11) for homes with no figure. Close D-19 as "not worth it for now".

### S4: Library licenses

| Library | License | Verdict |
|---|---|---|
| ClosedXML (Excel download) | MIT (checked in the repository LICENSE file) | OK. CSV remains the zero-dependency alternative. |
| SkiaSharp (thumbnails) | MIT (Xamarin/Microsoft copyright, checked in LICENSE.md) | OK. |
| ImageSharp | Six Labors **Split License** (Apache 2.0 only in some cases, otherwise paid; reported build-time license key for direct references in recent versions) | **Avoid.** Use SkiaSharp. |

### S3: Aspire with external resources

- Compile-checked with Aspire 17.0.1: `AddConnectionString("homey-prod")` and `AddExternalService("prod-api", url)`, passed to a project with `WithReference`, both build without warnings. These cover the `prod-db` and `prod-api` modes in [deployment.md](deployment.md). Runtime behavior (connection string taken from user secrets, the PRODUCTION banner, read-only role) is for R1.
- The three projects already run side by side from `Homey.AppHost` (day 1).

### S5: Agent MLS alert email (D-20)

Not done: needs a sample email from the agent (and the agent's reply). Park until the agent answers.
