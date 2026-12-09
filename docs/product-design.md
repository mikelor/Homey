# Homey Product Design

Status: Draft v0.2 (working document). Supersedes the sequencing and several choices in the original brief in `Backgrounder/`. Everything here is a proposal; see [decisions.md](decisions.md) for what is still open.

## 1. Why this exists

During an active search, the homes a buyer cares about are spread across sites (OneHome through the agent, Zillow), prices and statuses change daily, and the buyer's own judgment lives in a spreadsheet the sites know nothing about. Today a daily routine scrapes the sites in a browser on one PC and rebuilds that spreadsheet. It works, but it is fragile, has no history, and only runs when the PC is on.

**Vision:** Homey tells you each morning what changed, ranks what matters, and explains *why* a home is a good choice, so you decide faster and negotiate better.

**The constraint that shapes everything:** this is an active search. A plan that takes months to build misses the search. Every release below has to be useful on its own and the first one has to land in a few weeks.

## 2. Users

| User | Needs |
|---|---|
| Primary buyer | Morning digest on the phone. One ranked shortlist. Know the real monthly cost and where there is room to negotiate. Capture notes on tours. |
| Partner / co-buyer | Equal user from day one: own ratings and notes on the same homes, and a view of where we disagree. |
| Buyer's agent | A restricted **agent view**: the homes the buyers want to tour, where the agent confirms a tour and sets the date. Sees nothing private (ratings, scores, notes, offer plans). See 3.5. |

## 3. What changes from the original brief

The original brief is a sound technical design for a *tracker*. These changes turn it into a *decision tool* and shorten the path to value. Each one has a rationale and a cost.

### 3.1 Sequence: back end first, rich screens second

- **Release 1:** sync, price and status history, the daily digest, and simple mobile-friendly web pages (list, home detail, what changed) where you also edit your ratings, notes, and status. **Web pages replace the Excel tracker as the main output**; a plain Excel/CSV download remains as a backup and sharing option.
- **Release 2:** map, drag-to-rank board, partner login, offline-friendly tour use.
- **Why:** the highest-value, least-replaceable parts are the history and the digest. The map and drag-and-drop are the most expensive parts of the original plan and can wait; plain responsive pages serve phone and desktop alike.

> **Decided (D-02, Option A): no Excel round trip.** Keeping Excel as the edit surface would force ratings and notes to flow back into the database from a file that may be open in Excel, with merge rules and a risk of stale scores and alerts. Instead, edits happen on web pages from day one and Excel is never an input. Extension (D-13, recommended): the web pages also replace the Excel *export* as the main output. R1 pages are a card-style list sorted by rank, a home detail page with price history and edits, and a what-changed page that mirrors the digest. A simple Excel or CSV download stays for backup, sharing with the agent, and as an exit path. Dropping the multi-tab workbook layout and its parity test offsets most of the cost of the pages.

### 3.2 Hosting: Fly.io in production, Aspire locally

You will check Homey on a phone in the morning and during tours, and the agent will use it too, so it must be reachable anywhere. **Decision: deploy to Fly.io** and keep .NET Aspire for local development and testing. The local Aspire app can point at the production API or database for debugging, with read-only defaults and guardrails. Deployment follows the pattern in the Tripperist and PodSlacker `fly-deploy.ps1` scripts (guided create / secrets / deploy sections, remote builds, one `fly.*.toml` per app). Details: [deployment.md](deployment.md).

Only the optional Zillow connector needs the PC (it relies on a signed-in browser), as a small "PC bridge" that posts results to the API.

> **R0 result (2026-12-08):** the OneHome connector runs from Fly. It talks to a GraphQL API with a token, and a Fly machine in Los Angeles read the favorites exactly like the home PC did, with no block or challenge. So the PC bridge is needed only for the optional Zillow connector, and is dropped if Zillow stays off (D-10). Token lifetime is still being measured; the fallback if the agent's link expires is to ask for a new link.

### 3.3 Help decide, not just track

| Feature | What it does |
|---|---|
| **Total monthly cost** | Estimated principal and interest + property tax + insurance + **all HOA fees** (a home can have several, paid monthly, quarterly, or annually; each is converted to a monthly equivalent), from assumptions you set (rate, down payment, tax rate, insurance estimate). Shown beside list price everywhere. A home that is $20K cheaper with a $350 HOA is not cheaper, and the cost view shows it. Labeled as an estimate, not advice. |
| **Negotiation signals** | Days on market, number of price cuts, total cut ($ and %), back-on-market history, status flags. Presented as a simple "room to negotiate" indicator with the evidence listed. Homey owns the history, so this is nearly free once snapshots exist. |
| **Weighted score** | Your ratings (Kitchen, Bathrooms, Outside, Location, plus any you add) become a 0-100 score using weights you set (for example Location counts 2x Outside). The ranking explains itself: tap a score to see the contribution of each category. Manual rank still wins when you override. |
| **Rank-aware alerts** | Urgency depends on where the home sits. Your #2 going pending is an immediate push; a price cut on #18 goes to the weekly summary. Tiers are configurable. |

### 3.4 Partner as a full user from day one

The original data model stores one set of ratings per household. We store ratings, notes, and votes **per person** and add a "where we disagree" view. This is a small schema change now and a painful migration later, so it goes in Release 1 even though the partner UI arrives in Release 2. Which fields are shared and which are personal is decision D-03.

### 3.5 Tours are part of the product

- Phone checklist filled in during a visit; completing it updates that person's ratings on the spot.
- Voice notes from the tour (you have Bee connected) matched to a home by time and place and attached automatically. *This depends on what Bee exposes; treat it as an exploration, not a commitment (decision D-06).*
- Tour-day route that orders the "Want to tour" homes.

**Agent view (new).** Your buyer's agent gets a restricted page, nothing else in Homey:

| The agent sees | The agent does not see |
|---|---|
| Homes marked *Want to tour*: photo, address, MLS #, price, links to the listings | Ratings, scores, rank, private notes, **nicknames** (unless a buyer shares one) |
| An optional **note to the agent** the buyers choose to write per home ("ask about the roof") | Negotiation plans, target and walk-away prices, offer history |
| The buyers' preferred times, if given | Passed or discarded homes and why |

The agent can **confirm** a tour with a date and time, **decline** with a reason, **propose a different time**, and **add a showing note** (for example lockbox, showing window, or "occupied, call first") that the buyers see on the tour; the buyers see the result immediately and get a notification. Confirmed tours feed the buyers' tour-day list and checklist. The agent cannot change a home's stage, only the tour. **Later version:** the agent can *suggest homes* (a link or MLS #, with an optional note). Suggestions land in a "Suggested by agent" inbox as New candidates for the buyers to accept or ignore; a suggested home the buyers already passed on is held for them with their pass reasons shown, and the agent is not told. Access is by an invitation link only (decided: no password or code for the agent), scoped to the agent role. Because a link is a bearer secret, the accepted risk is that anyone who has it sees the list of homes you want to tour. Mitigations that cost the agent nothing: a long random token, one-click revoke and re-issue for the buyers, automatic expiry (default 90 days) with renewal, an "opened by" log shown to the buyers, and the view shows addresses and MLS # only (no buyer last names, ratings, or notes). Tours follow a small lifecycle (requested, confirmed, declined, rescheduled, done, cancelled) shown in [listing-lifecycle.md](listing-lifecycle.md). Decided (D-14): ships in R2, link-only access.

### 3.6 Rely less on Zillow, and what other sources exist

- **OneHome is the main place to favorite homes.** Homey also accepts any listing link or address pasted in, then matches by MLS #. Zillow stops being a dependency and becomes an optional extra (still subject to Zillow's terms).
- **Suggestions:** use OneHome saved searches to propose new homes similar to your top three. Today the routine only watches homes you have already found.

**Is there a public MLS listing service for Las Vegas?** Not in the sense of a free, open API. The Las Vegas market runs on the MLS operated by the Greater Las Vegas Association of REALTORS (GLVAR / Las Vegas REALTORS). Its data reaches the public through IDX displays on portals and brokerage sites (Redfin and Trulia state this on their Las Vegas pages), and OneHome is the agent-shared view of the same MLS data. Options, from best fit to worst:

| Source | Fit | Notes |
|---|---|---|
| **OneHome** (agent portal) | Best now | MLS-backed, read-only with your own token; this is the primary source. |
| **Agent email alerts forwarded to Homey** | Good, cheap | If your agent sends MLS auto-alert emails, Homey could accept forwarded emails or links and match by MLS #. Idea to test; needs no MLS-side integration. |
| **Licensed RESO Web API / IDX feed** through the agent or an approved vendor | Proper long-term route | Needs the agent or a vendor to sponsor access. Aggregators such as SimplyRETS (reported at roughly $99/month plus a feed add-on, verify), MLS Grid, Bridge, and Spark exist, but whether GLVAR participates with each is unconfirmed. Stays out of the MVP (D-18). |
| **Public records** (Clark County Assessor) | Useful complement | Not listings, but parcel, assessed value, and tax data that could improve the property-tax part of monthly cost. To be verified (D-19). |
| Redfin, Realtor.com, Trulia, Zillow pages | Link-outs only | No official consumer APIs; automated reading conflicts with their terms. Accept pasted links and show them, but do not scrape. |
| Hosted scrapers (Apify and similar) | Avoid | Third party, terms risk, and not logged in as you. |

This came from a quick web search, not a vendor evaluation. GLVAR's current eligibility rules, fees, and Web API status were not found and need a direct question to GLVAR or the agent.

### 3.7 Simplify the build: one language

Drop the separate Python service. C# libraries can write the simple Excel/CSV download and make thumbnails, giving one language, one deployment, and fewer things to break. Python can return later if enrichment gets heavy. Candidate libraries are in [architecture.md](architecture.md) (licenses need checking before adoption).

### 3.8 Cut from the MVP

Compare view, tour planner, Homey MCP server, licensed MLS feed. All good ideas, none needed first. (The tour *checklist* stays; the tour *planner and route* wait.)

## 4. Scope by release

Sizes are rough effort guesses for one developer, to be revised after the spike.

| Release | Scope | Done when | Rough size |
|---|---|---|---|
| **R0: Spike** | Aspire skeleton with Postgres. OneHome connector against the real account. Record responses as fixtures. Confirm cloud vs PC for OneHome, token lifetime, field coverage (price, status, tags, MLS #, HOA, days on market, list date). | We know exactly what data we can get and from where. | about 1 week |
| **R1: Digest and history** | One-time import of the current spreadsheet. Sync with change detection, price and status history. Daily digest (email or push) with rank-aware urgency. Total monthly cost, weighted score, negotiation flags. Mobile-first web pages: ranked card list, home detail with price history, what-changed page, and editing of rank, status, ratings, and notes (see 3.1). Simple Excel/CSV download. Per-person data model. Sign-in. Hosted. | Digest matches a manual check for two weeks; no user edit lost; you can do your daily check and edits on your phone; old routine and spreadsheet switched off. | about 3-4 weeks |
| **R2: Board, map, partner, agent** | **Agent view with tour confirmation**, map, drag-to-rank board, home detail with price chart, partner login and "where we disagree," tour checklist on the phone, add-by-link/address. | Both buyers use it weekly; a tour was recorded in Homey. | about 3-4 weeks |
| **R3: Smarter search** | Similar-home suggestions from saved searches. Tour-day route. Bee voice-note attachment (if feasible). | At least one suggested home was favorited. | later |
| **Later** | Compare view, tour planner with calendar, Homey MCP server, licensed MLS feed, commute and school enrichment. | | not scheduled |

## 5. Listing lifecycle (summary)

Homes move through stages that *people* control: **New candidate, Needs review (the step between the inbox and any decision: a new candidate is sent to review first, and only from there can it be passed or sent to tour), Passed (with reason), Want to tour, Toured: discarded, Toured: candidate, Want to offer (with a negotiation plan), Offered**, plus suggested **Under contract, Closed, and Lost**. Market availability (pending, sold, off market) is a separate flag that only sync sets, so a pending home raises an alert without silently changing a decision. The full state diagram, transition rules, required reasons, and the tour sub-flow are in [listing-lifecycle.md](listing-lifecycle.md).

## 6. Key user journeys

1. **Morning:** phone buzzes only if something changed. Tap an urgent item (your #2 went pending) or skim the summary. Each item opens the home with its history.
2. **Triage:** a price cut shows old to new, $ and %, the new monthly cost, and the negotiation indicator.
3. **Add a home:** paste a link or address; Homey matches it by MLS # and starts tracking.
4. **Rate and rank:** set ratings; the score updates; adjust weights and watch the ranking change.
5. **Tour:** open the checklist on arrival, fill it in, add a voice note; ratings update. Mark Toured or Pass.
6. **Agent confirms a tour:** mark a home *Want to tour*; the agent opens their link, sees the list, picks a date and confirms; you get a notification and the tour appears on your tour day.
7. **Disagree:** the partner view lists homes where your scores differ most, as conversation starters.

## 7. Business rules carried over

These are unchanged from the original routine and must become tested code (full list in the brief, section 1.3):

- MLS # is the cross-source key; match by source id, then MLS #, then normalized address; ambiguous matches go to a review queue, never auto-merged.
- User-owned fields (rank, nickname, stage, ratings, notes) are never written by sync. A **nickname** is a short buyer-given phrase that helps recall a listing without its address; every listing has one (or shows a short address until given one).
- Removals are inferred only from a complete read; a read that would remove more than 30% of a list is held for review.
- Pass is sticky and raises no event.
- Every HOA fee is kept with its own amount and frequency and converted to a monthly equivalent; status from OneHome beats Zillow.
- Fits-criteria (3+ beds, 2+ baths, 1,700 to 2,800 sq ft, $480K to $620K, not pending/sold) is computed, not stored.
- Quiet by default: no message on a no-change day.
- Read-only toward Zillow and OneHome; never bypass bot checks or sign-in walls.

## 8. Success metrics

Technical health (carried over, trimmed):

| Metric | Target |
|---|---|
| Successful daily syncs | 95% or more over 30 days |
| User fields lost or overwritten by sync | Zero |
| Digest accuracy vs a manual check | All price/status changes caught; no false "removed" |

Decision quality (new, these show whether Homey is helping you *choose*):

| Metric | Why it matters | How measured |
|---|---|---|
| **Time from a price drop to your decision** (act, watch, or pass) | Shorter means the digest is driving action | Event timestamp to first status or note change on that home |
| **Tours ending in an immediate Pass** | Each one is a wasted trip; a falling rate means the score and criteria are filtering well | Tour record with outcome Pass at checkout |
| Digest triage time | Digest should be skimmable | Self-reported, under 2 minutes |

## 9. Risks

| Risk | Mitigation |
|---|---|
| Unofficial connectors break (private endpoints) | Pin versions, recorded-response contract tests, manual import fallback |
| Zillow terms prohibit automated access | Optional, off by default, owner's explicit opt-in; OneHome is primary |
| OneHome token expires | Expiry check and early re-link alert |
| Cost estimate is mistaken for advice | Clear "estimate" labeling; assumptions always visible and editable |
| Scope creep back toward the 6-month plan | Each release must be usable alone; items move out, not in |
| Whether the agent is fine with a daily read | Ask early (decision D-01) |
| Agent does not adopt the agent view | Keep it to one page and one action, invitation link only, and fall back to an emailed tour request |
| Private data leaks to the agent role | Role-scoped API (agent endpoints return only whitelisted fields) and tests asserting the agent can never read ratings, notes, or offer data |
| Local debugging damages production data | Read-only default, sync disabled locally, visible banner; see [deployment.md](deployment.md) |

## 10. Out of scope

Listing search engine, redistribution of listing data, mortgage origination or offer paperwork, replacing the agent's MLS tools, multi-tenant SaaS.
