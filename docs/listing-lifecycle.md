# Listing Lifecycle

Status: Draft v0.1. The original brief only had a flat list of "My Status" values (Interested?, Want to tour, Toured, Pass, Offer, Off market) and no lifecycle section. This document defines the states, the allowed transitions, and what each transition requires or triggers.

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
| **New candidate** | Found, not yet judged. Default for anything favorited or added. | none | Replaces "Interested?". |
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

    NewCandidate --> Passed: pass (reason required)
    NewCandidate --> WantToTour: want to tour
    WantToTour --> Passed: changed our mind (reason required)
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
    WantToTour --> Lost: went pending or sold (person confirms)
    TouredCandidate --> Lost: went pending or sold (person confirms)
    WantToOffer --> Lost: went pending or sold (person confirms)
    Offered --> Lost: went pending or sold to another buyer

    Passed --> WantToTour: reconsider (either buyer, reason required)
    TouredDiscarded --> TouredCandidate: reconsider (either buyer, reason required)
    Lost --> TouredCandidate: back on market and we want it again

    Closed --> [*]
```

(The diagram renders on GitHub. The `Toured` composite is only for readability; the stored stage is one of `toured_candidate` or `toured_discarded`.)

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
2. **Reasons are required** for *Passed* and *Toured: discarded*: pick at least one reason chip (price, location, condition, layout, HOA or fees, outside or lot, neighborhood, other); a free note is encouraged but optional. This lets Homey show why we pass and notice when criteria need changing (for example, "price" chosen repeatedly). **Exception:** a home that went pending or sold while still a *New candidate* can be archived in bulk with the automatic reason "no longer available" and no input.
3. **Passed is sticky.** A passed home that reappears in a favorites list stays passed and raises no event. Only an explicit *Reconsider* brings it back.
3a. **Reconsidering needs a reason too (decided).** Either buyer can move a home from *Passed* straight to *Want to tour* (no partner approval, since a tour is cheap to cancel), and must pick at least one reconsider chip: price dropped, new information, criteria changed, passed by mistake, partner or agent suggestion, other. A note is optional. The same applies to *Toured: discarded* back to *Toured: candidate*, which is likewise one buyer with a reason (confirmed 2026-12-07), even though discarding needs both. The reconsider reason is stored in `stage_history` beside the original pass reason, so the full "passed because X, came back because Y" story is kept. The partner is notified.
4. **Notes always survive.** No transition deletes ratings, notes, tour records, or the negotiation plan.
5. **The agent sets only tour dates.** The agent role can confirm or decline a tour request and set its date; it cannot change a stage.
6. **Whose decision? (decided, D-15: tiered.)** Stage is shared by the household. Either buyer can *Pass* a *New candidate* or *Want to tour* home immediately; the partner is notified and can *Reconsider*. From *Toured: candidate* onward (including *Want to offer* and *Offered*), moving a home to *Toured: discarded* needs **both buyers**: one proposes, the other confirms, and the home stays where it is until then. At the moment of passing, the pass dialog shows the partner's rating or score for that home so the person passing sees the disagreement.
6a. **Passing cancels the tour.** If the home has a requested or confirmed tour, passing offers to cancel it and notifies the agent through the agent view.
7. **Availability alerts follow stage.** A home going pending is urgent if its stage is *Want to tour* or later, and informational if it is *New candidate*. Passed homes never alert.
8. **History is append-only.** Every transition is a row in `stage_history`, which is also the source for the success metrics (time from price drop to decision, tours ending in an immediate Pass).

## 7. Tour sub-flow (feeds *Want to tour* to *Toured*)

> **Built so far:** marking a home *Want to tour* opens a *Requested* tour automatically; passing on it or marking it lost cancels the open tour; a buyer can enter the date the agent gave (the tour becomes *Confirmed*, with no agent account involved); recording the outcome finishes the tour and, if the home is still *Want to tour*, moves it to *Toured: candidate* or *Toured: discarded* by the same rules and reasons as any stage change (all saved together or not at all). *Declined*, *Rescheduled* and the agent's own confirm, decline and propose actions arrive with the agent view.

Tours have their own small lifecycle so the agent and buyers see the same thing:

```mermaid
stateDiagram-v2
    [*] --> Requested: buyer marks Want to tour
    Requested --> Confirmed: agent confirms date and time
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
| Want to tour | Want to tour |
| Toured | Toured: candidate (discarded if also Pass) |
| Pass | Passed (reason: "imported, unspecified") |
| Offer | Offered (details to be filled in) |
| Off market | Availability flag, stage unchanged (or Lost if we wanted it) |
