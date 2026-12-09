# R2 progress

R2 ("Board, map, partner, agent") is being built in two halves. This page says what is done, what was checked, and what is left. The plan is in [product-design.md](product-design.md) section 4.

## Built: the local half (no hosting needed)

| Piece | What it does | Checked how |
|---|---|---|
| **Needs review stage and Review chip** | A New candidate is sent to review first; only from there can it be sent to tour or passed. Passed reconsiders back to New candidate. Homes page chips: Active, Review, Tour, Toured, Passed, All. | Rule, endpoint, tour-hook, view and schema tests. The one-time database change adds the stage; existing homes keep their stage (nothing moves by itself). The sold-home clean-up button is not built. |
| **Quick buttons and select several** | One-press moves on each card on the Homes list (send to review, tour, pass with a reason picker, back), and tick-several with one bar of moves at the bottom of the list. Each move follows the same stage rules as the home page; a home that cannot make the move is skipped and counted. | Rule, endpoint and page tests (stage rules per card, bulk moves, skips, shared reasons, tours opened and cancelled, no buttons inside the card link). Tried on a restored copy of your data: sent 3 homes to review in one go, refused a pass with no reason, passed one with a reason, marked 2 Want to tour (two tour requests appeared). Not tried with a real finger. |
| **Tour-day sheet** | One day's stops with photo, address, price, showing note, preferred times, map links and a link to record how it went; a map with numbered stops and a dashed line; stops in shortest-drive order with arrows to change it (remembered per day); a print layout. | Route tests (nearest next stop, northernmost start, arranged stops keep their places, no-location stops last, ties by id), day and time-zone tests, page tests (order, notes, data block safety, arrows, print), order endpoint tests (all or nothing, refusals, cleared when the date changes). On a restored copy of your data with a real sync: four stops numbered on the map and joined by a line, the arrow moved a stop and the order survived a reload, phone width has no sideways scroll. |
| **Listing links** | An **Open in OneHome** button and the Zillow, Redfin or Realtor.com link you pasted, on each home. The OneHome address is built on the server at click time, so the agent's key is never in a page. | Link-recognition tests (strict hosts, tidy, refuse everything else), keep-link tests (tidied, once, per site), key-never-in-the-data tests, redirect tests (only to portal.onehome.com whatever the Api says), foreign-home refusal. |
| **Card photo and map thumbnail; fresh stylesheets** | Every card shows its photo (click: the home in OneHome, new tab) and a small map with a pin (click: Google Maps, new tab). Our stylesheet and scripts carry a content version, so an update is never shown with an old copy of them. | Tile and pin maths checked against an independent calculation (and a sweep that the window never runs off its tile), link target and fallback tests, no key in the page, no inline styles, version-hash and caching-header tests; Web 347, Api 248. On a restored copy with a real sync: thumbnails with pins, one row of buttons at 1000 and 390 px, only Homey contacted. |
| **Map** | A **Map** page (link under the chips on the Homes page, and "See it on the map" on a home) showing the homes of the chip you are on as coloured pins by stage, with a popup and a link to each home; map links (Google, Apple, OpenStreetMap) on every home page. Locations come from OneHome during the sync (it gives a latitude and longitude for each listing). Leaflet is served by Homey; map tiles are fetched, checked and cached by Homey from OpenStreetMap, so your browser never contacts a tile server. | Parser, sync, tile-source, tile-route, page and link tests (including an injection check on home names). Run against a restored copy of your real data after a real sync: 43 homes had a location, the map drew 39 live homes with pins, tiles loaded, and the browser contacted only Homey. Not tried with a real finger. Homes without a location yet are named under the map. |
| **First photo** | Each home's first listing photo is saved as a small copy during sync and shown as a thumbnail on the home list and at the top of the home page. | Unit tests (parser, link and file checks, sync keeps/replaces/skips, Api and Web). Run against a restored copy of your real data: 42 of 45 homes got a photo (about 244 KB each, 10 MB in all; the other 3 have none from OneHome) and the sync finished with no warnings. Backups grow by about that much, because photos do not compress. |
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
- **Tour checklist** on the phone, beyond the record-how-it-went form.

## Known limits

- Tour dates: day only, no time. A buyer picks the date in `Web:TimeZone`; it is stored as local noon so a clock change never moves it to another day.
- Add a home: the OneHome address search was built for linking imported homes, so searching by MLS number depends on how OneHome's search treats numbers; it is checked by exact match on the result, never guessed.
- The drag handle uses pointer events; browsers without them still have the arrow buttons.
