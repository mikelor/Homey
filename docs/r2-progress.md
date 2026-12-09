# R2 progress

R2 ("Board, map, partner, agent") is being built in two halves. This page says what is done, what was checked, and what is left. The plan is in [product-design.md](product-design.md) section 4.

## Built: the local half (no hosting needed)

| Piece | What it does | Checked how |
|---|---|---|
| **Price chart** | A step chart on each home: the price holds level and drops or rises at the moment it changed, with drops (green) and rises (red) marked, price labels on the left and dates underneath. | Unit tests on the geometry; looked at on a phone-size screen against a copy of your real data with sample price history added (the copy only). That caught the two price labels being swapped, now fixed with a test. |
| **Add a home** | Link, address or MLS number in, looked up in OneHome, saved as a New candidate. See [local-aspire.md](local-aspire.md). | Parser and service tests (links, addresses, ambiguous and missing matches, already-tracked and passed homes, OneHome failures); web action tests. Not run against the live OneHome. |
| **Tours (buyer side)** | Request, enter the date, cancel, record how it went; a Tours page with Coming up, Waiting for a date and Recently finished. | API tests including the all-or-nothing rule, another household cannot touch a tour, and the one-open-tour database rule; web tests; clicked through on the copy. |
| **Ranking board** | Drag or arrow buttons to set the whole ranking at once. | Move logic and API tests; drag tried on the copy with synthetic touch events, which saved and persisted. Not tried with a real finger. |

All of it was also run against a copy of your real data (restored from a backup into a throwaway database), including the new `AddTour` migration. Your live database was not touched.

## Not built: the hosted half

These need Fly, your partner's Google sign-in, or both:

- **Agent view** (invitation link; confirm, decline, propose a time; role-scoped endpoints with tests that the agent can never read ratings, notes or offers).
- **Partner login and "where we disagree"**, and the both-buyers-confirm step for discarding a toured home (D-15).
- **Notifications** (email to the agent when a tour is requested; push for urgent alerts).
- **Map** (needs coordinates, which OneHome may or may not give; provider not chosen).
- **Tour checklist** on the phone, beyond the record-how-it-went form.

## Known limits

- Tour times: a buyer types them in `Web:TimeZone`; a time that does not exist (the spring clock change) is refused.
- Add a home: the OneHome address search was built for linking imported homes, so searching by MLS number depends on how OneHome's search treats numbers; it is checked by exact match on the result, never guessed.
- The drag handle uses pointer events; browsers without them still have the arrow buttons.
