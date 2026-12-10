# Homey Data Model

Status: Draft v0.2. The original brief (`Backgrounder/Homey_ Brief & Architecture.docx`, section 4) remains the detailed reference for `property`, `source_listing`, `listing_snapshot`, and `change_event`. This document records what is **different** and adds the new entities.

## 1. Ownership rule

Three concerns, three owners:

| Concern | Tables | Written by |
|---|---|---|
| What a home *is* | `property` | Sync and import only |
| What sites say over time | `source_listing`, `listing_snapshot`, `change_event` | Sync and import only |
| What *people* think and decide | `member`, `assessment`, `rating`, `household_property` (stage), `stage_history`, `offer_entry`, `tour`, `tour_note` | People, through the API only. The agent role may write only the agent fields of `tour` (see 2.4). |

Sync never writes the third group. This is the rule that protects "zero lost user edits."

## 2. Changes from the original model

### 2.1 People are first-class (new)

```
search_profile 1---* member
member 1---* assessment *---1 property
assessment 1---* rating *---1 rating_category
```

| Table | Key columns | Notes |
|---|---|---|
| `member` | id, search_profile_id, display_name, role (buyer / agent) | One row per person. Auth identity links here. The **agent** role is restricted to the agent view and the agent fields of tours; it has no assessment rows. |
| `assessment` | id, member_id, property_id, notes, rank, updated_at, row_version | **Unique on (member_id, property_id).** Was one row per household. |
| `rating` | assessment_id, category_id, value (low / med / high), updated_at | Per person, per category. |
| `rating_category` | id, search_profile_id, name, weight, sort_order | **`weight` is new** and drives the score. Categories are user-defined. |

Open question (D-03): which fields are *shared by the household* and which are *personal*. Proposal:

| Field | Proposal | Reason |
|---|---|---|
| Ratings, notes | Personal | Opinions differ; disagreement is useful |
| **Nickname** | Shared (on `household_property`) | A recall phrase is shared vocabulary: "Clean Pink Spa" must mean the same home to both buyers. See 2.6 |
| Rank | Personal, plus a computed household rank (average of members' scores) | Lets each person order freely |
| Status (Toured, Pass, Offer) | Shared at household level | Pass, Toured, and Offer are facts about the search, not opinions. Needs a `household_status` on a shared record |

Stage (the lifecycle state) is stored on `household_property`; see 2.5 and [listing-lifecycle.md](listing-lifecycle.md).

### 2.2 Cost assumptions (new)

Stored on `search_profile.cost_assumptions` (jsonb), editable in the UI:

```json
{
  "interest_rate": 0.0,
  "term_years": 30,
  "down_payment_pct": 0.0,
  "property_tax_rate": 0.0,
  "insurance_annual": 0,
  "pmi_rule": "none"
}
```

Values above are placeholders; the owner supplies real numbers. Property tax and insurance can be overridden per property (`property.tax_annual_override`, `property.insurance_annual_override`) when a listing states them.

### 2.3 Listing facts needed for negotiation signals

Add to `property` or `source_listing` (depending on what the sources provide, to be confirmed in the R0 spike):

| Column | Purpose |
|---|---|
| `list_date` | Days on market, independent of when Homey started watching |
| `original_list_price` | Total cut from original price |
| `dom_source` | Whether days on market came from the source or was computed from `first_seen_at` (the latter undercounts) |

### 2.4 Tours and the agent view (new in R2; tables reserved in R1)

> **Built so far (2026-12-08):** the `tour` table only, with the buyer side: request, enter the date the agent gave (which sets *confirmed*), cancel, and record how it went. At most one *open* tour per household and home is enforced by a partial unique index. `tour_note` and `tour_checklist_item` are not built yet (the "record how it went" form saves ratings and a dated note straight into the buyer's assessment instead). The agent role and its endpoints are not built; the agent fields exist so it can plug in.

| Table | Columns |
|---|---|
| `tour` | id, property_id, status (requested / confirmed / declined / rescheduled / done / cancelled), requested_by_member_id, requested_at, preferred_times (text), **note_to_agent**, **confirmed_by_member_id (agent)**, **scheduled_at**, **agent_note**, declined_reason, outcome (candidate / discarded / undecided) |
| `tour_note` | id, tour_id, member_id, kind (checklist / text / voice), body, captured_at, lat, lng |
| `tour_checklist_item` | id, search_profile_id, label, rating_category_id (nullable), sort_order |

Bold columns are the only ones the agent role can write (`scheduled_at`, `agent_note`, `declined_reason`, status changes between requested, confirmed, declined, and rescheduled). `note_to_agent` is the only free text the buyers write for the agent to read. `tour_note` and everything in `assessment` are never visible to the agent.

The agent view is served by dedicated endpoints that return a whitelisted projection (photo, address, MLS #, price, listing links, preferred times, note to agent). It does not reuse the buyer read models, so a new buyer-side field can never leak to the agent by accident. Agent-view access uses an invitation link bound to one `member` with role agent.

Checklist items can map to a rating category so completing them updates the rating. `tour_note.captured_at` plus location is what lets a voice note be matched to a home automatically (if the Bee exploration works).

### 2.4e Size, area, list day and relists (built, R2)

`property.subdivision` (OneHome's `SubdivisionName`, used to group the list by area) and `source_listing.listed_on` / `ended_on` (the day OneHome says the listing went on the market, and the day sync first saw it withdrawn, sold, expired or cancelled) are written by sync only. Beds, baths and square feet are also refreshed from OneHome (a good value replaces an older one; a missing one never erases). **Days on market** are computed, not stored: for each OneHome listing, from `listed_on` to today (live) or to `ended_on`; a relisted home sums its listings (shown "100 (99 + 1)").

**Relists.** A home withdrawn and listed again under a new MLS number is one home with several `source_listing` rows: the old one (ended) stays as history, the new one is live, and `property.mls_number` is the newest. Sync finds a listing's home by the listing's own key first (then by MLS number), and after each pass folds *certain* relists (`Homey.Data.Relists.RelistMerger`): exactly two homes at one address (street number, street name without its type word, unit; the city when both have one), the older one's OneHome listings all ended, the newer one live and listed later, and the folded-away home holding nothing a buyer wrote (no stage, rating, tour, link, typed fee, or tax, insurance or "no HOA" figure on the home). The kept home ends up with the newest MLS number whichever home it was, and the whole merge is one transaction. The kept home is the one with decisions (else the older); it gets a `relisted` change event (`old MLS|how it ended|days` and the new MLS). Doubtful pairs (a live old listing, say) are asked on the home's page; "not the same" is stored in `relist_dismissal` (low id, high id). Two homes that both hold decisions are never merged.

### 2.4d Tour-day order (built, R2)

`tour.stop_order` (integer, nullable) is the place a stop takes on its day's tour-day sheet (1, 2, 3...), set when the buyers move it with the arrows (`PUT /api/tours/order`, all or nothing, only this household's confirmed or finished tours, up to 50, **all on the same day**; tours of that day that were not in the list follow in their old order, so a day is always numbered 1 to n and other days are never touched). The sheet reads its tours from `GET /api/tours/sheet`: every dated, confirmed or finished tour of any age (newest 500), not the Tours page's 30-day list. Null means "not arranged yet": the sheet places it by the shortest drive (see `TourRoute`). It is cleared when the tour's date changes, so a moved tour starts fresh on its new day.
### 2.4c Listing links (built, R2)

`property_link` (id, property_id, site, url, added_at; unique on property and url) keeps the Zillow, Redfin or Realtor.com link a buyer pasted into *Add a home*. Only those three sites are kept (host checked strictly, so "evilzillow.com" is not Zillow), as https with no query, fragment, user info or port, up to 500 characters. It is text only: Homey never fetches it, and it is shown as a link only if it still passes the same check. The OneHome button is not stored: it is built when clicked from the listing's OneHome id and the key in Homey's settings (`/onehome/<id>`, then one redirect to `portal.onehome.com`, marked `no-store`), so the key is never in a page, a log or the database.

### 2.4b Home location (built, R2)

`property.latitude` and `property.longitude` (double precision, nullable) hold where the home is. Sync fills them from OneHome's `Latitude` and `Longitude` on every pass (the favorites card and the listing detail). A position is accepted only when both numbers are present, finite, inside the world and not (0, 0); a missing or invalid one never erases a good one, and a changed position is not a change event (a home does not move). They feed the map and the "open in maps" links, and nothing else. The map pictures themselves come from a tile provider through Homey (see `docs/local-aspire.md`); no buyer data goes to it.

### 2.4a Listing photo (built, R2)

One `property_photo` row per home: `property_id` (key), `media_key`, `content_type`, `bytes`, `fetched_at`. It holds a copy of the listing's **first photo** (lowest `Order`, OneHome's "Medium" size, about 250 KB), so it keeps working after OneHome's links expire or the home is delisted. Sync fills it **after** its pass has committed (a slow or broken download can never undo a sync): it downloads only when a home has no copy or OneHome reports a different `MediaKey`. OneHome's photo links change on every request, so the link is used once and never stored; the key is what says "same photo". Only https links on the data provider's own hosts are fetched, the file must be a real JPEG, PNG or WebP by its first bytes, and 1 MB is the most kept. At most 60 photos are fetched per run. Served only to signed-in buyers (`/photo/{id}`, private cache), never public, never in the digest email. The retention rule below still holds: photos are not republished; the copy is for the buyers' own use and goes when the search ends.

### 2.5 Lifecycle stage, history, and offers (new)

Full definitions are in [listing-lifecycle.md](listing-lifecycle.md). Storage:

| Table | Columns | Notes |
|---|---|---|
| `household_property` | search_profile_id, property_id, **nickname**, **stage**, stage_changed_at, pass_reasons (array of: price, location, condition, layout, hoa_fees, outside_lot, neighborhood, other, no_longer_available, imported_unspecified; the last is used only by the one-time spreadsheet import), pass_note, row_version | One row per household and home. `stage` is an enum: new_candidate, needs_review, passed, want_to_tour, toured_candidate, toured_discarded, want_to_offer, offered, under_contract, closed, lost. Unique on (search_profile_id, property_id). |
| `stage_history` | id, search_profile_id, property_id, from_stage, to_stage, member_id, at, note, reasons (array; pass reasons or reconsider reasons: price_dropped, new_information, criteria_changed, passed_by_mistake, partner_or_agent_suggestion, other), confirmed_by_member_id (for two-buyer discards) | Append-only. Source for the decision-quality metrics. |
| `stage_proposal` | id, property_id, proposed_to_stage, proposed_by_member_id, reasons, note, created_at, status (pending / confirmed / rejected) | Holds a "discard" proposed from Toured: candidate onward until the other buyer confirms (D-15). |
| `agent_link` | id, member_id (agent), token_hash, expires_at, revoked_at, last_opened_at | Link-only access. Store only a hash of the token; expiry and revoke supported. |
| `negotiation_plan` | property_id, search_profile_id, target_price, walk_away_price, tactics, contingencies | Private to buyers. Created on entering want_to_offer. |
| `offer_entry` | id, property_id, direction (ours / theirs), amount, entered_at, contingencies, concessions, expires_at, note, outcome (open / accepted / rejected / withdrawn / expired) | Log of offers and counters. |

**Availability is not stage.** `source_listing`/`listing_snapshot.status` (for sale, pending, sold, and so on) is written only by sync. Stage is written only by people. A pending listing sets an "unavailable" flag in the read model; it never changes `stage`.

### 2.6 Nickname

Every listing the household tracks has a **nickname**: a short phrase a buyer gives it so they can recall it without an address (for example "Clean Pink Spa" or "Sm Rambler Living"; this was the Name column in the spreadsheet).

- Stored as `household_property.nickname` (text, up to about 40 characters), shared by the household. Any buyer can edit it; each change is recorded in `stage_history`-style audit (who, when, old value).
- Prompted when a home is added or first opened; not required to save, but homes without one show a short address as the fallback. Not required to be unique, though the UI warns on a duplicate.
- Displayed everywhere a home is listed, with the address in smaller text: digest items, the board, the map pin popup, tour checklists. Searchable.
- **Never shown to the agent** unless a buyer explicitly shares it (nicknames can be candid). Never written by sync or import except the one-time spreadsheet import of the Name column.

### 2.7 HOA fees (replaces `property.hoa_monthly` and `hoa_source`)

Some homes have more than one HOA (for example a master association and a sub-association), each with its own amount and payment frequency. OneHome breaks these down well, so we store them as they are and compute the monthly total.

| Table | Columns | Notes |
|---|---|---|
| `hoa_fee` | id, property_id, name, amount numeric(10,2), frequency (monthly / quarterly / semiannual / annual / one_time), source (onehome / zillow / manual), is_mandatory, as_of, note | One row per fee. Unique on (property_id, source, name). |

Monthly equivalents (computed, not stored):

| Frequency | Monthly equivalent |
|---|---|
| monthly | amount |
| quarterly | amount / 3 |
| semiannual | amount / 6 |
| annual | amount / 12 |
| one_time | excluded from monthly; shown separately as a cash-to-close item (transfer, capital contribution, move-in) |

`hoa_monthly_total` is the sum of monthly equivalents over mandatory fees, exposed in a view and used by the cost calculation.

Rules: a property with no HOA has zero `hoa_fee` rows and a "none confirmed" flag, so unknown is distinguishable from none. When sources disagree, the whole fee set from the highest-precedence source wins (OneHome, then Zillow, then manual), rather than mixing fees from different sources, and the source is shown. The UI shows each fee with its frequency, plus the total per month, so a $350-per-quarter fee and a $60-per-month fee read as $177/month, with the breakdown one tap away.

## 3. Derived values (computed, not stored)

Implemented as pure functions in `Homey.Domain` and exposed through views or read models. Never imported, never typed in.

### 3.1 Total monthly cost

```
monthly_cost = principal_and_interest(price, down_payment_pct, rate, term)
             + property_tax_annual / 12
             + insurance_annual / 12
             + hoa_monthly_total   (sum of monthly equivalents of all mandatory hoa_fee rows, see 2.7)
             (+ pmi if the rule applies)
```

Display price, HOA, and monthly cost together. Show "cheaper by X/month" when comparing two homes. Always show which assumptions produced the number.

### 3.2 Weighted score

```
score = 100 * sum(weight_c * value_c) / (sum(weight_c) * max_value)
        for categories c that this member has rated
```

Where Low = 1, Med = 2, High = 3 (so `max_value` = 3). Unrated categories are excluded and flagged so a half-rated home does not look worse than a fully rated one. Score is per member; household score is the mean across members who rated it. The UI shows per-category contribution.

Worked example: weights Location 2, Kitchen 1, Bathrooms 1, Outside 1; ratings Location High, Kitchen Med, Bathrooms High, Outside Low gives (2*3 + 1*2 + 1*3 + 1*1) / (5 * 3) = 12 / 15 = 80.

### 3.3 Negotiation signals

Inputs: days on market, count of price cuts, cumulative cut ($ and %), back-on-market events, status. Output: an indicator (Low / Medium / High) **plus the evidence list**, so the number is never a black box. Thresholds are configuration, not code, and will need tuning against real outcomes. Example evidence: "74 days on market, 2 cuts totaling $18,000 (3.2%), back on market once."

Caveat: before Homey has history, cuts and relists are known only if the source reports them (OneHome tags such as Price Decrease and Back on Market help). The signal should say so when it is working from partial data.

### 3.4 Alert urgency

```
urgency = f(event type, household rank of the home)
```

| Tier | Example | Delivery |
|---|---|---|
| Urgent | Top N homes: pending, back on market, price cut | Immediate push |
| Daily | Homes ranked below N, or any addition or removal | Daily digest |
| Weekly | Low-ranked homes (price cuts only) | Weekly summary |

N and the tiers are configuration. Pass homes never alert.

### 3.5 Other views

- `v_property_fit`: fits criteria from `search_profile.criteria`.
- `v_onehome_only`: favorited on OneHome, not on Zillow, not passed or removed.
- `v_disagreement`: per property, the spread between members' scores and per-category differences, sorted by spread.

## 4. Migrating from the spreadsheet

The mapping table in section 4.4 of the brief stands, with these adjustments:

| Spreadsheet | Homey |
|---|---|
| Name | `household_property.nickname` (shared; where the Favorites and Map tabs disagree, the Map tab wins, as today) |
| Ranking, Kitchen, Bathrooms, Outside, Location, Notes | One `assessment` plus `rating` rows for the **primary buyer's** `member` |
| Hidden "MLS #" column | `property.mls_number` (cross-source key) |
| HOA ($/mo) | One `hoa_fee` row (name "HOA (imported)", frequency monthly, source as recorded) per home, to be replaced by the real breakdown from OneHome on first sync |
| My Status | `household_property.stage`, mapped per [listing-lifecycle.md](listing-lifecycle.md) section 8 |
| Map # | Computed from rank, not stored |
| Zestimate | Kept as an optional snapshot field; not used in scoring |
| `$ / Sq Ft`, Fits Criteria | Computed |
| Any new rating columns | Become `rating_category` rows with default weight 1 |

Import produces a reconciliation report (counts per tab, unmatched rows). Current snapshot at the time of the brief: 22 active favorites, 23 removed, 7 OneHome-only, plus Toured rows. The spreadsheet's rating scale is Low / Med / High, so the score above uses the same three levels; a finer scale can come later.

Open: the `keep_active` flag found on one home in the old JSON is unused by the build script. Confirm its meaning before importing (D-08).

## 5. Retention

Keep all snapshots and events for the life of the search; prune raw source payloads after 90 days. Keep links back to sources, do not republish photos or descriptions, and export then delete source data when the search ends.


## Importer and sync rules from R0 (2026-12-08)

Evidence is in [r0-findings.md](r0-findings.md).

1. **Match spreadsheet rows to OneHome by MLS #**, with the street address as a sanity check. If a row is not a OneHome favorite, find it by an address search and confirm the MLS #; never drop a row because OneHome does not return it.
2. **Un-hearting is not leaving the market.** Sync must treat "no longer a OneHome favorite" and a change of market availability as separate facts, and neither may change a buyer stage. Homes Homey tracks are refreshed by per-home detail reads, not only through the favorites list.
3. **HOA fees:** import up to three OneHome fees per home (fee, frequency, name) into `hoa_fee` rows. OneHome also supplies a monthly total (`AssociationFeeTotal`) that can serve as a check on our own monthly equivalent. Additional and membership fees are separate optional rows.
4. **Tax:** use `TaxAnnualAmount` from the listing; the tax year is often empty, so treat it as unknown. Homes with no figure use the owner's tax-rate assumption (D-11).
5. **Price history is built by Homey from daily snapshots.** OneHome supplies only the current price, previous price, and the latest change event with a timestamp.
6. **Availability values** to map: Coming soon, Active, Active under contract, Pending, Hold, Closed, Canceled, Expired, Withdrawn, Deleted. `NewListing`, `PriceChange` and `BackOnMarket` are events.
7. **Favorites are household-level.** Who hearted a home is not readable (server error on `createdBy`), so there is no per-buyer favorite.

## Implemented in R1: schema and spreadsheet import

The schema lives in `src/Homey.Data` (EF Core, Npgsql, one migration `InitialSchema`). Tables are singular snake_case as above; enums are stored as snake_case text with CHECK constraints; `household_property` and `assessment` use Postgres `xmin` for optimistic concurrency. Integration tests run against a real Postgres container (`tests/Homey.Data.Tests`). Tables for tours, offers, negotiation plans and the agent link are still design only (R2).

The one-time import is `src/Homey.Import` (library) and `src/Homey.Import.Cli`. The buyer it files ratings, rank and notes under is the setting `Import:BuyerName` in the CLI's `appsettings.json` (currently "Mike"), overridable with `--buyer` or the `Import__BuyerName` environment variable. It reads the **latest** tracker (see the OneDrive path in the owner's notes, not the stale copy in `Backgrounder/`), never changes the file, and follows these rules:

| Rule | Behavior |
|---|---|
| Key | MLS #. A row with no MLS # is skipped and reported, never silently dropped. |
| Stage | Favorites tab: the **Map tab's My Status** (Interested? to New candidate, Want to tour to Want to tour). Toured tab: Toured to Toured: candidate. Removed tab: Passed with reason `imported_unspecified`. OneHome Only: Interested? to New candidate. |
| Nickname | Map tab wins over the Favorites tab Name (a difference is reported). Longer than 40 characters is shortened with a warning. |
| Same MLS # on several tabs | The active tab wins (Toured, then Favorites, then OneHome Only, then Removed), and the report says so. |
| Ratings, rank, notes | One `assessment` for the named buyer; Kitchen, Bathrooms, Outside, Location become rating categories with weight 1 on first use. Rank is ignored on Passed homes (14 stale ranks in the current sheet). |
| HOA | A number becomes one monthly `hoa_fee` named "HOA (imported)" (source manual), to be replaced by the real breakdown on first sync. "None" or 0 sets `hoa_none_confirmed`. Blank stays unknown. |
| Price | Kept as a manual `source_listing` (availability unknown) until a source replaces it. |
| Address | Split into number, street, unit, city, state, zip where present (the sheet has no city; sync fills it). |
| Safe to repeat | A home that already has a household row is left alone, so re-running never overwrites a change made in Homey. `--dry-run` runs everything inside a transaction and rolls back. |
| Report | Counts and row numbers per tab; never addresses or nicknames. |

Dry run on the latest tracker (2026-12-08, scratch database): 58 homes (1 Toured, 21 Favorites, 8 OneHome Only, 28 Removed), none skipped, no warnings; 34 assessments, 125 ratings, 44 HOA fees, 4 HOA none-confirmed; a second run created nothing.
