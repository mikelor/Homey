# Listing Lifecycle

Status: Draft v0.1. The original brief only had a flat list of "My Status" values (Interested?, Want to tour, Toured, Pass, Offer, Off market) and no lifecycle section. This document defines the states, the allowed transitions, and what each transition requires or triggers.

> **Built, 2026-12-09: the Needs review stage.** (Everything below is in the app except the sold-home clean-up button, which is still only planned.) A *New candidate* can no longer be passed or sent to tour directly. A person first moves it to **Needs review**, and only from there can it become *Want to tour* or *Passed*. A reconsidered *Passed* home goes back to *New candidate* (the inbox), not straight to *Want to tour*, so it has to be sent to review again. Decided with the product owner: a person marks it (no automatic move), either buyer can decide from *Needs review*, the homes that are *New candidate* today stay as they are, and *Passed* reconsiders into *New candidate*. The arrow back from *Needs review* to *New candidate* is included, *Needs review* gets its own Review chip and is left out of Active, and the "no longer available" clean-up may pass waiting homes directly (the one exception to "review first").

## 1. Two axes, not one

A home has two independent things going on, and mixing them in one status field is what made the spreadsheet awkward:

| Axis | Who changes it | Values |
|---|---|---|
| **Listing availability** (what the market says) | Sync only | coming soon, active, active under contract, pending, hold, closed (sold), canceled, expired, withdrawn, deleted (OneHome's own values, confirmed in R0; see [r0-findings.md](r0-findings.md)). `PriceChange`, `NewListing` and `BackOnMarket` are events, not states. |
| **Buyer stage** (what *we* decided) | People only | the lifecycle below |

A home can be *Want to tour* while its availability flips to *pending*. Sync never changes the stage; it raises an alert and shows an "unavailable" flag, and a person decides what to do. This is the old "Off market" status, moved to the axis where it belongs.

## 2. Buyer stages

| Stage | Meaning | Required when entering | Notes kept |
|---|---|---|---|
| **New candidate** | Found, not yet judged. Default for anything favorited or added. The inbox: the way out is **Needs review** (or **Lost** if it sells; the sold-home clean-up may also pass it). A home sent to review by mistake can go straight back. A reconsidered *Passed* home lands here too. | none | Replaces "Interested?". |
| **Needs review** | A buyer marked it for a proper look. Deciding happens here: tour it or pass. | none | The only door to *Want to tour* and *Passed* for a home that has not been toured. |
| **Passed** | Decided no before touring. | **Reason** (pick one or more: price, location, condition, layout, HOA, lot, other) plus a free note | Sticky: sync and re-favoriting never revive it. Only a person can *reconsider* it, and must say why (see rule 3a). |
| **Want to tour** | We want to see it. | none | Appears in the agent's tour request list. |
| **Toured: discarded** | Saw it, no. | Reason plus note | Notes and tour record kept. Sticky like Passed. |
| **Toured: candidate** | Saw it, still in the running. | none (tour outcome recorded) | Competes for rank with other candidates. |
| **Want to offer** | We intend to make an offer. | A negotiation plan (see 4) | Holds target price, walk-away price, tactics, evidence. |
| **Offered** | An offer is in. | Offer details: amount, date, contingencies, expiry | Tracks counters (see 5). |

Suggested additions beyond the list you gave, each earning its place:

| Stage | Why |
|---|---|
| **Under contract** | An accepted offer is its own state; everything after is closing logistics, not search. |
| **Closed (won)** | Ends the search for that profile; triggers "export and archive" (decision D-17). |
| **Lost** | The home went to someone else (pending/sold) *after* we wanted it. Separate from Passed so we can learn from what we lost and how fast we moved. |

## 3. State diagram

```mermaid
stateDiagram-v2
    [*] --> NewCandidate: favorited / added by link or address

    NewCandidate --> NeedsReview: send to review (either buyer)
    NeedsReview --> NewCandidate: back to the inbox (either buyer, no reason needed)
    NeedsReview --> WantToTour: want to tour
    NeedsReview --> Passed: pass (reason required)
    WantToTour --> Passed: changed our mind (reason required)
    WantToTour --> NeedsReview: back to review (either buyer, no reason needed)
    NewCandidate --> Passed: pass straight from the inbox (reason required) [decided and built 2026-12-09]
    NewCandidate --> Passed: clean-up only, sold or pending (automatic reason)
    NeedsReview --> Passed: clean-up only, sold or pending (automatic reason)
    WantToTour --> Toured: tour completed

    state Toured {
        [*] --> TouredDecision
        TouredDecision --> TouredCandidate: still in the running
        TouredDecision --> TouredDiscarded: no (reason required)
    }

    TouredCandidate --> WantToOffer: intend to offer (plan required)
    TouredCandidate --> TouredDiscarded: reconsidered (reason required)
    WantToOffer --> Offered: offer submitted
    WantToOffer --> TouredCandidate: stood down
    Offered --> Offered: counter / revise
    Offered --> UnderContract: accepted
    Offered --> TouredCandidate: rejected or withdrawn, still interested
    Offered --> TouredDiscarded: rejected or withdrawn, done
    UnderContract --> Closed: closed
    UnderContract --> TouredCandidate: contract fell through

    NewCandidate --> Lost: went pending or sold (person confirms)
    NeedsReview --> Lost: went pending or sold (person confirms)
    WantToTour --> Lost: went pending or sold (person confirms)
    TouredCandidate --> Lost: went pending or sold (person confirms)
    WantToOffer --> Lost: went pending or sold (person confirms)
    Offered --> Lost: went pending or sold to another buyer

    Passed --> NewCandidate: reconsider (either buyer, reason required)
    TouredDiscarded --> TouredCandidate: reconsider (either buyer, reason required)
    Lost --> TouredCandidate: back on market and we want it again

    Closed --> [*]
```

(The diagram renders on GitHub. The `Toured` composite is only for readability; the stored stage is one of `toured_candidate` or `toured_discarded`.)

**Decided 2026-12-09: pass from the inbox (built), and OneHome follows Passed by hand (built as a reminder; automatic mirroring is not possible, see below).**

```mermaid
stateDiagram-v2
    NewCandidate --> Passed: Pass (reason required, same chips as Review plus "no longer available")
    NeedsReview --> Passed: Pass (reason required)
    WantToTour --> Passed: Pass (reason required)
    Passed --> NewCandidate: Reconsider (reason required)

    note right of Passed
        On entering Passed: OneHome favorite removed and the listing thumbs-downed
    end note
    note left of NewCandidate
        On leaving Passed: OneHome thumbs-down removed and favorite put back
    end note
```

- *Decision (2026-12-09).* New candidate to Passed is built. A toured home's "Discard" (to *Toured: discarded*, with reasons) is also offered on its card. OneHome is **not** changed by Homey: a Passed home that is still a favorite on OneHome shows "Still a favorite on OneHome" on its card and a note on its home page, and the photo opens it in OneHome so the buyer can thumb it down there. Only *Passed* gets this reminder, not *Toured: discarded* or *Lost*.
- *Active to Passed.* "Active" is a list chip, not a stage; its homes are *New candidate* and the later stages. The missing arrow is *New candidate* to *Passed*. Today the inbox only offers "Send to review" and the clean-up. Reason chips are required, as for every pass; "no longer available" is offered here as it is from review.
- *Mirroring to OneHome (blocked, see "Tried on 2026-12-09" below).* Entering *Passed* removes the favorite and records a thumbs-down on the listing in OneHome; *Reconsider* (to *New candidate*, and from there to *Needs review*) removes the thumbs-down and favorites it again. A person's stage change is still the only trigger, and Homey's own stage is the source of truth: if OneHome cannot be reached the move still succeeds and the OneHome change is queued and retried at the next sync, with a visible "OneHome not updated yet" note on the home.
- *How OneHome does it (found by reading the portal's public script, not yet tried).* The portal calls its own REST service behind GraphQL: a **POST** to `/favorite?groupId=...` with a small body (the listing id, who, and `affinity`: true = favorite, false = thumbs-down, null = neither) and a **DELETE** to `/favorite?groupId=...&listingId=...` to clear the choice. The GraphQL schema itself has no mutations, so this is a separate, unofficial interface, and **it is the first time Homey would write to OneHome**. The agreement with the agent (D-01) is a read-only sync.
- *Tried on 2026-12-09 (result: not possible with the link Homey has).* With the agent's link, Homey can read both lists (favorites 41 and thumbs-downs 29 at the time, and each home's `OriginatingSystemKey`, the id the portal's like button uses). Two writes were tried on one Passed home that was still a favorite (9772 Horse Back Cir): a thumbs-down, and a harmless repeat of its existing favorite. **Both were refused with 403 "Access Denied"** and nothing changed (checked after each). The link's session is a view session (the sign-in response says `signedIn: false`); the portal only lets a signed-in session write. Signing in needs a OneHome password or a signed-in session token, which Homey does not hold and which should not be stored lightly. The agreement with the agent also covers read-only.
- *Options if you still want OneHome to follow Passed.* (a) Homey tells you what to do by hand: a "Still a favorite on OneHome" note on Passed homes with a one-press "Open in OneHome" (already built) so you can thumb it down there; (b) ask the agent whether OneHome can give the link write access; (c) a signed-in session token kept in the local `.env` only, with the agent's agreement. None of these is built.
- *The sync must not misread our own change.* An unfavorite or favorite Homey just made would otherwise show up as an "Unfavorited" or "Favorited" event on the next read; those two events are suppressed for changes Homey made.

**Points for the Needs review change (all decided):**

1. **Undoing a send to review (decided).** *Needs review* has a direct arrow back to *New candidate* (either buyer, no reason, no notification), so a home sent to review by mistake does not have to be passed or sent to tour and reconsidered. The move is still recorded in `stage_history`.
2. **Where it shows (decided).** *Needs review* is **left out of the Active chip**. A new **Review** chip sits between Active and Tour and lists the *Needs review* homes, so the chips read Active, Review, Tour, Toured, Passed, All. Active then holds the inbox (*New candidate*) and the later stages. The ranking board and the CSV export still include every live home, including *Needs review* (my assumption: it can be ranked like any other live home).
3. **Alerts (decided).** Availability alerts for a *Needs review* home are informational, like *New candidate*.
4. **Entry points (decided).** *Add a home*, agent suggestions and the spreadsheet's "Interested?" still create *New candidate*. The one-time import may still set *Want to tour* directly.
5. **The "no longer available" clean-up (decided).** A planned housekeeping button, not built yet: when homes that are still waiting (*New candidate* or *Needs review*) go pending or sell, clear them out in one click instead of one by one. It *passes* them straight to *Passed* with the automatic reason "no longer available", no input, and the partner is not notified for each one. This is the **one exception** to "review first": it is bookkeeping, not a decision about the home. The moves are recorded in `stage_history` like any other, and the *Reconsider* rules apply if one comes back on the market.

**Relisted homes (decided 2026-12-10, built).** A home withdrawn and listed again under a new MLS number stays *one* home with its stage, notes and ratings. When the address matches exactly and the old listing has ended, sync folds the new listing into the existing home on its own: the home takes the new MLS number, the old listing stays in its history ("Relisted under MLS 2839324; the old listing, MLS 2811534, was withdrawn after 99 days", like a price change), a notice appears at the top of the list and of the home page for one day (the purple Relisted chip on the card stays for good), and days on market add up across the listings ("100 days (99 + 1)"). A relist at a different price is also written to the history as an ordinary price change ("Price dropped from $544,900 to $520,000"), after the relist line, so it reaches the card and the digest like any other drop, and the price chart on the home page runs across the old and the new listing. When Homey is not sure (the old listing is still live, say) it asks on the home's page: "Is this the same home?" with Yes, merge them and No, different homes (remembered). It never merges two homes that both hold your decisions. Stage does not change: a Passed home stays Passed. Tracked as issue 26.

**A passed home listed again (decided 2026-12-10, built).** Passed homes are checked like any other. A new favorite at the address of a home the household already holds, where Homey cannot tell the old listing has ended (a passed home from the spreadsheet has no OneHome listing to read), is *not* merged on its own and is not left looking like a new favorite either: a notice at the top of every list chip, a "Possible duplicate" chip on both cards, a line in the Refresh message (first run that saw it), and the question on the home's page. Answering Yes merges into the home that holds the decisions (a passed home stays passed); No is remembered.

**Relists nobody favorited (decided 2026-12-12, built).** For homes still being followed (not Passed, Toured: discarded, Lost or Closed) whose OneHome listing has ended, each sync searches OneHome by address for a new listing at exactly the same address (at most 10 homes a run, each at most every 3 days; read-only). One live match that Homey does not already hold is attached to the same home as a non-favorite listing: new MLS number, Relisted line, price change if the price differs, stage unchanged. Passed and other finished homes are not searched. Doubtful cases (two matches, an older listing, one Homey already holds as another home, a home with a unit number) are left alone, or left to the existing merge step.

**Order of the buttons (decided 2026-12-09).** Wherever the moves for a home are listed (its card, the select-several bar, the home page) they run from the state each one leads to, earliest first: New candidate, Needs review, Want to tour, Toured: candidate, then the later stages. The ways out come after those, always in the order Pass, Toured: not for us, Went pending or sold. On a tie the positive step comes first. So a Review card reads: Back to inbox, Want to tour, Pass. The order is decided once, in `StageRules.From`, and each option carries its place (`Order`), so no screen sorts on its own.

## 4. Want to offer: the negotiation plan

Entering this stage opens a short plan the buyers fill in, with Homey supplying the evidence.

| Field | Source |
|---|---|
| Target price and walk-away price | Buyers |
| Estimated monthly cost at each price | Computed from the cost assumptions |
| **Leverage evidence** | Computed: days on market, number and size of price cuts, back-on-market history, comparison to similar active homes in the shortlist |
| Tactics and notes | Buyers (free text; for example repairs to request, seller concessions, closing date flexibility, escalation limits) |
| Contingencies to ask for | Buyers |

This plan is private to the buyers. The agent never sees it (see the agent view in [product-design.md](product-design.md)).

## 5. Offered: tracking the back and forth

Offers are a small log, not a status field, because they go back and forth:

| Entry | Fields |
|---|---|
| Offer or counter | direction (ours or theirs), amount, date, contingencies, concessions, expires_at, note |
| Outcome | accepted, rejected, withdrawn, expired |

An offer nearing `expires_at` raises an urgent alert.

## 6. Transition rules

1. **People only.** Every stage change is made by a person and recorded with who, when, and why. Sync can raise alerts about availability but cannot move a home between stages.
2. **Reasons are required** for *Passed* and *Toured: discarded*: pick at least one reason chip (price, location, condition, layout, HOA or fees, outside or lot, neighborhood, other); a free note is encouraged but optional. This lets Homey show why we pass and notice when criteria need changing (for example, "price" chosen repeatedly). **Exception:** a home that went pending or sold while still waiting in *New candidate* or *Needs review* can be archived in bulk straight to *Passed* with the automatic reason "no longer available" and no input. This is the one place a *New candidate* may be passed without going through *Needs review* (see point 5 in section 3).
3. **Passed is sticky.** A passed home that reappears in a favorites list stays passed and raises no event. Only an explicit *Reconsider* brings it back.
3a. **Reconsidering needs a reason too (decided).** Either buyer can move a home from *Passed* back to *New candidate* (no partner approval; it only re-enters the inbox and still has to be sent to review), and must pick at least one reconsider chip: price dropped, new information, criteria changed, passed by mistake, partner or agent suggestion, other. A note is optional. The same applies to *Toured: discarded* back to *Toured: candidate*, which is likewise one buyer with a reason (confirmed 2026-12-07), even though discarding needs both. The reconsider reason is stored in `stage_history` beside the original pass reason, so the full "passed because X, came back because Y" story is kept. The partner is notified.
4. **Notes always survive.** No transition deletes ratings, notes, tour records, or the negotiation plan.
5. **The agent sets only tour dates.** The agent role can confirm or decline a tour request and set its date; it cannot change a stage.
6. **Whose decision? (decided, D-15: tiered.)** Stage is shared by the household. Either buyer can send a *New candidate* to *Needs review* (and back again), and either buyer can decide a *Needs review* home (*Want to tour* or *Pass*) immediately; either buyer can also *Pass* a *Want to tour* home. The partner is notified of a pass or a tour request and can *Reconsider*. From *Toured: candidate* onward (including *Want to offer* and *Offered*), moving a home to *Toured: discarded* needs **both buyers**: one proposes, the other confirms, and the home stays where it is until then. At the moment of passing, the pass dialog shows the partner's rating or score for that home so the person passing sees the disagreement.
6a. **Leaving Want to tour cancels the tour.** If the home has a requested or confirmed tour, passing it, losing it, or sending it back to review cancels that tour (and, with the agent view, notifies the agent).
7. **Availability alerts follow stage.** A home going pending is urgent if its stage is *Want to tour* or later, and informational if it is *New candidate* or *Needs review*. Passed homes never alert.
8. **History is append-only.** Every transition is a row in `stage_history`, which is also the source for the success metrics (time from price drop to decision, tours ending in an immediate Pass).

## 7. Tour sub-flow (feeds *Want to tour* to *Toured*)

> **Built so far:** marking a home *Want to tour* opens a *Requested* tour automatically; passing on it, marking it lost, or sending it back to review cancels the open tour; a buyer can enter the date the agent gave (the tour becomes *Confirmed*, with no agent account involved); recording the outcome finishes the tour and, if the home is still *Want to tour*, moves it to *Toured: candidate* or *Toured: discarded* by the same rules and reasons as any stage change (all saved together or not at all). *Declined*, *Rescheduled* and the agent's own confirm, decline and propose actions arrive with the agent view.

Tours have their own small lifecycle so the agent and buyers see the same thing:

```mermaid
stateDiagram-v2
    [*] --> Requested: buyer marks Want to tour
    Requested --> Confirmed: agent confirms the date
    Requested --> Declined: agent can't (reason)
    Confirmed --> Rescheduled: agent or buyer changes time
    Rescheduled --> Confirmed
    Confirmed --> Done: tour happens
    Confirmed --> Cancelled: buyer or agent cancels
    Declined --> Requested: buyer re-requests
    Done --> [*]: buyer records outcome (candidate or discarded)
```

Completing a tour prompts the buyer for the outcome, which moves the home to *Toured: candidate* or *Toured: discarded*. Tours are described further in [product-design.md](product-design.md) (agent view).

## 8. Mapping from the spreadsheet

| Spreadsheet "My Status" | Homey |
|---|---|
| Interested? | New candidate |
| Want to tour | Want to tour (the one-time import may set it directly; the review step applies to changes made in Homey) |
| Toured | Toured: candidate (discarded if also Pass) |
| Pass | Passed (reason: "imported, unspecified") |
| Offer | Offered (details to be filled in) |
| Off market | Availability flag, stage unchanged (or Lost if we wanted it) |
