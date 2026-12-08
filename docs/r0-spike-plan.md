# R0 Spike Plan

A timeboxed (one week) spike that answers the questions the rest of the design depends on, using the real OneHome account. It produces **findings and recorded fixtures, not product code**. Anything written is throwaway except the Aspire skeleton and the fixtures.

Status: **approved 2026-12-07; closed 2026-12-08. See the summary in [r0-findings.md](r0-findings.md).**

## 1. Goal

Know exactly what data we can get, from where, how reliably, and whether the hosting assumptions hold, so R1 can be sized with confidence.

The spike succeeds if we can answer yes or no, with evidence, to each question in section 2.

## 2. Questions the spike must answer

| # | Question | Why it matters | Settles |
|---|---|---|---|
| Q1 | Can we read the buyers' OneHome favorites (list and detail) with a token or magic link, read-only? | OneHome is the primary source. | D-05, scope |
| Q2 | Which fields come back: price, status, tags, MLS #, address, beds/baths/sqft, lot, year built, list date, days on market, price history, photos, **each HOA fee with frequency**, tax, open houses? | Defines the data model and which fields are manual. | [data-model.md](data-model.md) 2.3, 2.7 |
| Q3 | Does price history come back, or must Homey build it from daily snapshots? Do status changes (pending, back on market) carry dates? | Negotiation signals depend on it. | negotiation signals |
| Q4 | MCP child process vs direct GraphQL: does direct work, and how much more code and maintenance is it? | Avoids Node.js in the hosted image. | D-05 |
| Q5 | Token lifetime, refresh behavior, and how expiry looks (error shape). Can expiry be detected before a sync fails silently? | Drives the re-link alert and the agent conversation. | D-01, connector design |
| Q6 | Does a request from a cloud IP (Fly) behave the same as from the home PC? Any blocking, rate limits, or bot checks? | Decides whether the PC bridge is needed for OneHome. | [product-design.md](product-design.md) 3.2 |
| Q7 | Are saved searches and agent-sent recommendations readable? Do they expose "new match" data? | R3 suggestions. | later scope |
| Q8 | Does the favorites list match what the buyers see in the OneHome app, including homes the agent added? Are removed favorites detectable? | Correctness of sync. | sync design |
| Q9 | How do the spreadsheet's 30-ish rows map to OneHome records (MLS # match rate, address match rate)? | Feasibility of the one-time import. | migration in [data-model.md](data-model.md) |
| Q10 | What does one daily sync cost in time, requests, and memory? | Fly machine sizing. | [deployment.md](deployment.md) 2 |

Secondary checks (cheap, answer if time allows):

| # | Check | Settles |
|---|---|---|
| S1 | Clark County Assessor: is parcel and property-tax data available in a permitted, usable form? | D-19 |
| S2 | Fly Postgres status: still offered and supported? Managed Postgres pricing and backup features. Region `lax` available? | D-16 open item |
| S3 | Aspire: how do we model external Postgres and external API URLs for the `prod-api` and `prod-db` modes? How do three projects run locally? | [deployment.md](deployment.md) 3 and 4 |
| S4 | License check of the candidate libraries (ClosedXML, SkiaSharp or ImageSharp). | architecture library list |
| S5 | Can an MLS alert email be parsed into a listing (sample email from the agent)? | D-20 |

## 3. Out of scope

- Any user interface, sign-in, digest, scoring, or cost calculation.
- Writing to OneHome in any way (no saving, no tours, no messages to the agent). Read-only is a hard rule.
- Zillow or any scraping. Zillow stays link-out only until D-10.
- Production deploy. Fly is only used for the one-off connectivity test in Q6.

## 4. Rules of engagement

1. **Read-only.** The spike only issues read requests, a few per run, at human-like pace. It never loops or crawls beyond the buyers' own favorites and saved searches.
2. **Agent first, if possible.** Send the D-01 message before running against the real account. If the agent has not replied, run only manual, low-volume reads of our own data and note this in the findings.
3. **Secrets stay out of the repo.** Tokens and magic links go in user secrets, never in files, logs, or fixtures. Treat a magic link as a password.
4. **Fixtures are redacted.** Recorded responses contain real addresses and possibly agent and buyer names, phone numbers, or tokens. Redact before committing, or keep them outside the repo and commit only a redacted copy (see section 6).
5. **Unofficial API.** Pin the version of any library used, record the date of each finding, and expect it to change.
6. **Stop conditions.** Stop and ask if we see a login challenge or CAPTCHA, an explicit terms-of-use restriction, a rate-limit response, or any sign the account is flagged. Do not work around bot detection.

## 5. Plan (about 5 working days)

| Day | Work | Output |
|---|---|---|
| 1 | **Skeleton and access.** Create the Aspire solution with the AppHost, `Homey.Api`, `Homey.Sync`, `Homey.Web` as empty projects, and a Postgres container. Confirm everything starts with one command. Obtain the OneHome token or link (user does the login). Read onehome-mcp's source to see what it calls. | Skeleton runs (S3 partly). Notes on how auth works. |
| 2 | **MCP path.** Run onehome-mcp locally and list favorites and details. Record the raw responses. | Raw samples, field list (Q1, Q2). |
| 3 | **Direct path.** Call the same GraphQL operations directly from a small C# console project. Compare fields, errors, and effort against the MCP path. | Q4 verdict. Q3 and Q8 evidence. |
| 4 | **Reliability.** Token lifetime and expiry behavior (Q5), request cost (Q10), saved searches (Q7). Repeat the same read from a Fly machine using a throwaway app (Q6), then delete it. Match spreadsheet rows to OneHome records (Q9). | Q5, Q6, Q7, Q9, Q10. |
| 5 | **Secondary checks and write-up.** S1 to S5 as time allows. Write the findings document and update the decisions and design docs. | `docs/r0-findings.md`, updated docs. |

If Q1 fails on day 2 (no usable read access), stop and take the fallback decision to the owner instead of spending the rest of the week: forwarded alert emails (D-20), manual add-by-link only, or licensed feed (D-18).

## 6. What gets kept

| Keep | Where | Notes |
|---|---|---|
| Aspire skeleton (empty projects, Postgres, AppHost) | `src/` in the repo | Becomes the R1 starting point. |
| Redacted fixtures: one list response, a few detail responses covering normal, multi-HOA, pending, price-cut, and back-on-market homes, plus error and expired-token shapes | `tests/fixtures/onehome/` | Used by connector tests so CI never calls the real service. Hand-edit to cover cases the real account does not contain. |
| Findings document | `docs/r0-findings.md` | Answers Q1 to Q10 and S1 to S5 with dates and evidence. |
| Spike code (MCP wrapper, GraphQL console) | a `spike/` folder or a branch | Throwaway; the real connector is written test-first against the fixtures in R1. |

## 7. Exit criteria

R0 is done when:

- Q1 to Q10 each have a written answer in `docs/r0-findings.md`.
- D-05 is decided (MCP or direct), with the evidence.
- The field-coverage table shows, per Homey field, whether it is **from OneHome**, **derived from snapshots**, or **manual**.
- The cloud-vs-PC question is settled for OneHome, and the architecture doc is updated to match (drop or keep the PC bridge).
- Fixtures are committed in redacted form and replay in an offline test.
- R1 sizing in [product-design.md](product-design.md) is revised from "about 3-4 weeks" if the findings warrant it.
- Open decisions affected (D-01, D-05, D-10, D-16, D-19, D-20) are updated in [decisions.md](decisions.md).

## 8. Risks

| Risk | Mitigation |
|---|---|
| OneHome changes or blocks the unofficial API mid-spike. | Record fixtures early (day 2). Decide fallbacks up front (section 5). |
| The token expires every few hours or days, making unattended sync impractical. | Q5 measures it. If short, the plan is a re-link flow with an alert, or the agent-email fallback. |
| Cloud IP is blocked but home IP works. | Keep the PC bridge for OneHome. Costs one extra component; the design already allows it. |
| The agent objects to automated access. | Ask before the live run (rule 2). Fall back to manual add-by-link plus forwarded alert emails. |
| Fixtures leak personal data. | Redaction step, and review the diff before committing (rule 4). |
| Spike grows into building the product. | Throwaway rule in section 1 and the one-week timebox. Stop on day 5 regardless. |

## 9. What I need from you

1. Approval of this plan, or edits.
2. Whether the D-01 message has gone to the agent (decides rule 2).
3. You to perform the OneHome login and put the token or link into user secrets on day 1. I will not handle credentials directly.
4. Confirmation that a throwaway Fly app can be created for Q6 (small cost, deleted afterwards), or that Q6 should be skipped.
