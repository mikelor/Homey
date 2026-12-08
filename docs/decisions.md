# Open Questions and Decisions

Answer inline (edit the **Answer** line) or in a PR. Items marked "blocks R0/R1" should be answered before that release starts.

## Open questions

| ID | Question | Recommendation | Blocks | Answer |
|---|---|---|---|---|
| D-01 | Is the agent comfortable with a daily read-only OneHome sync, and will they mirror Zillow favorites into OneHome? | Ask now; it is a one-line message and decides whether OneHome can be the only automated source. | R0 | |
| D-02 | Does Release 1 include a minimal web edit page, or does Excel stay the edit surface (with write-back)? | Minimal edit page. The Excel round trip costs about the same and is more fragile. | R1 | **Decided 2026-12-07: Option A.** Web edit page in R1; Excel is never an input. Web pages also replace the Excel export (D-13). |
| D-03 | Which fields are shared by the household and which are per person? | Ratings, notes, rank personal; nickname and stage shared (see data-model 2.1 and 2.6). Nickname shared was decided 2026-12-07. | R1 | |
| D-04 | Where to host? | Fly.io. | R1 | **Decided 2026-12-07: Fly.io** for production; Aspire for local; local can point at production API or DB with guardrails. See [deployment.md](deployment.md). Remaining detail is D-16. |
| D-05 | OneHome connector: run onehome-mcp as a child process, or call the GraphQL API directly? | Spike both; prefer direct calls if they work, to avoid Node.js in the host. | R0 | **Decided 2026-12-08: direct GraphQL from C#.** R0 showed it works with an honest user agent (favorites via `listingSentimentsSorted`); onehome-mcp lacks favorites and lags the live schema. Mitigations: redacted fixtures and a schema check that alerts on validation errors. See [r0-findings.md](r0-findings.md). |
| D-06 | Bee voice notes: what does Bee expose (API, export, webhook), and with what timestamps and location? | Treat as exploration in R3; do not block earlier releases. | R3 | |
| D-07 | Digest channel: email, web push, ntfy, or Teams? | Email for the digest; push for urgent items once the PWA exists (R2). Use ntfy as a stopgap if urgent alerts are needed in R1. | R1 | **Open; partly built.** The digest delivers to a file (default) or by SMTP email once an account is configured; nothing has been emailed. Choose the mail account, or ask for ntfy. See architecture.md, Digest. |
| D-08 | What does `keep_active` on one home in the old snapshot mean? | Confirm, or drop it. | R1 | |
| D-09 | Web UI technology: Blazor or React? | Blazor keeps one language; choose React only if the developer prefers TypeScript. | R2 | |
| D-10 | Enable the Zillow connector at all? | Off by default; owner accepts the terms risk if enabled. Revisit after the spike shows how much OneHome covers. | R1 | |
| D-11 | Cost assumptions: rate, down payment, tax rate, insurance, PMI. | Owner supplies; Homey never defaults to a real-looking number. | R1 | |
| D-12 | Who is the partner user and how do they sign in (passkey, Microsoft account, other)? | Whatever the partner already uses. | R2 | |
| D-13 | Do responsive web pages replace the Excel export as the main output, with Excel reduced to an optional download? | Yes: mobile-first list and detail pages in R1; keep a simple xlsx/CSV download for backup and sharing. Map and drag-to-rank stay in R2. | R1 | **Agreed in principle 2026-12-07; docs updated.** Confirm the small download stays. |
| D-14 | Agent view: which release, and exactly what may the agent see and do? | R2, one page, invitation link. Sees only Want-to-tour homes (photo, address, MLS #, price, links, preferred times, optional note to agent). Can confirm, decline, or propose a time; cannot change stage. Never sees ratings, scores, notes, or offer plans. Could move into R1 if the agent is keen, since it is small. | R2 | **Decided 2026-12-07:** R2; access by link only (accepted risk, mitigations in product-design 3.5); sees only Want-to-tour homes, no nicknames or private data; can confirm, decline, or propose a time. Agent can add a showing note (decided). Agent can suggest homes in a later version (decided in principle; release not set, likely R3). |
| D-15 | Can one buyer Pass a home alone, or does the partner need to acknowledge? | One buyer can Pass immediately; the partner is notified and can *Reconsider*. | R2 | **Decided 2026-12-07: tiered.** Either buyer can Pass a New candidate or Want-to-tour home immediately (partner notified, can Reconsider). From Toured: candidate onward, discarding needs both buyers. Reason chips required, note optional. Either buyer can also move Passed to Want to tour, with a required reconsider reason. See listing-lifecycle 3a and 6. |
| D-16 | Fly topology and database: separate `homey-sync` app or run sync inside the API? Self-managed Fly Postgres (as in Tripperist) or Fly's managed Postgres? Which region? | Separate sync app, single machine; compare Fly managed Postgres vs self-managed on cost and backups; Los Angeles region for Las Vegas. Keep an off-Fly `pg_dump` either way. | R1 | **Decided 2026-12-07 (partly):** self-managed Fly Postgres with mandatory off-Fly backups; Api, Web and Sync stay separate projects, deployed in one image on one machine now, split into process groups later by config only. Region lax to confirm. Off-Fly backups go to OneDrive (decided, encrypted, Graph upload). **Final 2026-12-08: standard self-managed Fly Postgres (as Tripperist); never Fly Managed Postgres.** Decided knowingly after R0 S2 found unmanaged Fly Postgres is archived and unsupported; the risk is accepted and mitigated by mandatory OneDrive backups, a tested restore and a documented exit path (deployment.md section 2). Region `lax` still to confirm for the app. |
| D-17 | What happens at *Closed*: archive the profile, export, delete source data? | Export everything, archive the profile, delete source data after confirmation. | later | |
| D-18 | Ask the agent or GLVAR about licensed RESO/IDX feed access for later? | Ask the agent in the same message as D-01; do not build before the MVP is proven. | R3 | |
| D-19 | Use Clark County Assessor public records to improve property-tax estimates? | Investigate in R0 or R1: check whether parcel and tax data is available in a usable, permitted form. | R1 | **Proposed close (R0 S1):** no public API; bulk data is paid, and assessed value does not give tax dollars. Use the listing's tax amount plus the owner's rate (D-11). Awaiting owner. |
| D-20 | Forward agent MLS alert emails into Homey as an extra input? | Test with a sample email; low cost if the agent already sends alerts. | R3 | |

## Decisions made

| Date | Decision | Why |
|---|---|---|
| 2026-12-07 | Documentation lives in `README.md` and `docs/`, in Markdown. | Requested by the product owner. |
| 2026-12-07 | The original brief is a suggestion, not a requirement set. | Product owner. |
| 2026-12-07 | Release 1 uses web pages for viewing and editing; Excel is never an input (D-02, Option A). Web pages replace the Excel tracker as the main output, with a simple Excel/CSV download kept (D-13, agreed in principle). | Product owner; mobile use and no round-trip merge risk. |
| 2026-12-07 | Every listing has a shared household **Nickname** (short recall phrase, replaces the spreadsheet Name column); never shown to the agent unless shared. | Product owner. |
| 2026-12-07 | Agent view ships in R2 with link-only access; Pass is tiered (either buyer early, both from Toured: candidate on) with required reason chips. | Product owner (D-14, D-15). |
| 2026-12-07 | Api, Web and Sync remain separate projects; one image and one Fly machine initially, splittable by configuration; self-managed Fly Postgres (Fly Managed Postgres is never used; unmanaged is archived, risk accepted) with required off-Fly OneDrive backups (D-16, confirmed 2026-12-08). | Product owner. |
| 2026-12-07 | Production hosting is Fly.io; local development uses Aspire; local can target production API/DB with read-only default and sync disabled (D-04). | Product owner. |
| 2026-12-07 | Add an agent view (tour requests and confirmation) and a formal listing lifecycle; model multiple HOAs with per-fee frequency. Details open in D-14 to D-16. | Product owner; see [listing-lifecycle.md](listing-lifecycle.md) and [data-model.md](data-model.md). |
| 2026-12-08 | D-05: the OneHome connector calls the GraphQL API directly from C#; onehome-mcp and Node.js are not used. | R0 evidence; product owner accepted. |
| 2026-12-07 | R0 spike plan approved ([r0-spike-plan.md](r0-spike-plan.md)); start waits for the owner's go-ahead and the section 9 items. | Product owner. |
| 2026-12-07 | Proposed, pending review: back end first; Fly.io hosting with an optional PC bridge; single language (C#); per-person data model; monthly cost, weighted score, negotiation signals, rank-aware alerts; cut compare, tour planner, MCP server, and licensed MLS feed from the MVP. | See [product-design.md](product-design.md). |

## Suggested next step

R0 is closed (see [r0-findings.md](r0-findings.md)). Next: start R1, beginning with connector tests against the fixtures and the schema, then import, sync with snapshots, and the web pages. Answer D-01 when the agent replies, and decide D-19 and the remaining R1 blockers (D-03 remainder, D-07, D-08, D-11) before they are needed.
