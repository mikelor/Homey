# Code review, 2026-12-09

A read-through of the whole codebase on `main` (after PRs 1 to 15), looking for bugs, security problems, and ways to make the code easier to change (SOLID, DRY, dead code, test gaps). Three reviewers each read one part (Api, Data, Contracts and Domain; the Web app and its tests; Sync, connectors, backups, scripts and deployment). Nothing was run. **Every finding below was read in the code; the ones marked "checked" I confirmed myself afterwards, the rest are the reviewers' reading and should be treated as likely, not proven.**

The review looked at `main` only. Pull requests 16, 17 and 18 (listing links, tour-day sheet, button order) were open at the time and are not covered, except where noted.

## 1. Fixed in the follow-up pull request ("review-fixes")

These were confirmed and are small, so they were fixed straight away.

| # | Finding | Where |
|---|---|---|
| 1 | **The map's tile cache and its two-connection limit did nothing.** A typed `HttpClient` makes `TileSource` transient, so every request got its own empty cache and its own gate. A map page could open about 30 connections to the tile server. (Checked.) | `Program.cs`, `Tiles.cs` |
| 2 | **The ranking board's top five rows reused the page header's CSS class `top`**, so they turned sticky and white-text. (Checked.) | `Board.razor`, `board.js`, `app.css` |
| 3 | **Secrets and decrypted data were not git-ignored:** `backup-token.json` (the OneDrive refresh token), `*.dump` and `*.hybk`. (Checked.) | `.gitignore` |
| 4 | **A photo-save failure left the sync's record "running".** Only network errors were caught after the commit; any other error skipped writing the run record, and the next sync then wrongly said the committed run "saved nothing". (Checked.) | `SyncRunner.cs` |
| 5 | **Reconsidering a passed home left its old pass reasons and note on the row** (the page hid them, the API still returned them). (Checked.) | `HomeCommandService.cs` |
| 6 | **The "what changed" feed cut off at 500 events before dropping discarded homes**, so a noisy sync on passed homes could push live news out. (Checked.) | `HomeReadService.cs` |
| 7 | **`docs/deployment.md` had a form-feed character** where `.\fly-deploy.ps1` should read. (Checked.) | docs |

## 2. Bugs and risks not fixed yet (most important first)

| Pri | Finding | Where | Fix |
|---|---|---|---|
| High | **The read side is not scoped to the caller's household.** Writes filter by search profile; the list, the stage history, the rating categories and the cost assumptions read by property id or "the first profile". With two households, one could see the other's nicknames, stages and notes. Latent today (one couple). (Checked.) | `HomeReadService.cs` (`LoadAsync`, `DetailAsync`, `AssumptionsAsync`) | Pass the member's `SearchProfileId` through every read and filter by it; one shared "visible to this household" rule. |
| Med | A truncated or empty favorites list unfavorites everything. The client stops silently at 20 pages, and an empty response makes every listing "no longer a favorite". | `OneHomeClient.cs`, `SyncRunner.cs` | Throw when the page cap is hit; refuse to unfavorite when the list is empty but the database holds favorites. |
| Med | One unreadable detail fails the whole sync, every day. A delisted, un-hearted but tracked home returns no detail; the exception rolls the whole pass back. | `SyncRunner.cs` | Isolate per home (count a warning, keep old values); read details for un-hearted homes only when due. |
| Med | A card with no listing id is trusted (MLS number becomes empty and such cards merge). | `OneHomeParser.cs` | Skip with a warning. |
| Med | The Web client only turns `ApiException` into a friendly page. Api down, a timeout, or bad JSON each end on the generic error page and lose the form. | `HomeyApi.cs` | Map `HttpRequestException`, `TaskCanceledException` and `JsonException` to `ApiException(503)`. |
| Med | `restore-prod-copy.ps1` publishes the scratch database on all interfaces with a fixed password, and leaves the plaintext dump inside the container (the header says it is deleted). | `restore-prod-copy.ps1` | Bind to `127.0.0.1`; remove the dump in the container. |
| Med | `local-tool.ps1` runs from the project folder, so a relative output path (`backup decrypt a.hybk out.dump`) writes the plaintext dump into `src/Homey.Admin/`. | `local-tool.ps1` | Resolve relative paths against the caller's folder first. (The new ignore entries stop it being committed.) |
| Med | Two buyers first-touching the same favorite, or a double submit, hit a unique index and surface as a 500, not a 409. | `HomeCommandService.cs`, `AddHomeService.cs` | Catch the Postgres unique-violation and answer 409. |
| Med | Adding a home can create a second property with no listing when an imported MLS number is formatted differently from OneHome's. | `AddHomeService.cs` | Look the listing up by its OneHome id first and reuse its property. |
| Med | Hosted only: the OneDrive token file sits in the root-owned `/data`, but the service runs as uid 1654, so nightly backups could fail after a "successful" login. | `docker/entrypoint.sh`, `Graph.cs` | Own the folder or move the token to `/data/backup/`; catch the load error. |
| Med | The status banner shows any `?err=` or `?msg=` from the address (HTML-encoded, so not XSS, but a link can show a trusted-looking red banner). | `FlashBanner.razor`, `Actions.cs` | Use short codes or sign the message. |
| Med | Mortgage inputs are silently reinterpreted ("6,5" becomes 65; blank term becomes 30; bad rate saves nothing). | `Settings.razor`, `Format.cs`, `Actions.cs` | Reject what cannot be read, with a message. |
| Low | Two time-zone lookups for one setting; a typo in `Web:TimeZone` breaks `/changes` but only silently shows UTC on tours. | `Changes.razor`, `Program.cs` | One zone service. |
| Low | The sign-in cookie is a session cookie, so "30 days" can end at browser restart; the antiforgery cookie is not forced `Secure` in production. | `Actions.cs`, `Program.cs` | `IsPersistent = true`; `SecurePolicy = Always`. |
| Low | The photo proxy forwards any content type, buffers the whole body, and has no cache validation. | `Actions.cs` | Allow-list image types, cap size, add `ETag`. |
| Low | No limit on bulk-move ids or posted ratings; a half-finished drag is saved if the OS cancels it. | `Actions.cs`, `board.js` | Cap ids, validate ratings, restore on `pointercancel`. |
| Low | `pg_dump` is not killed when the host shuts down; the read-back check misses auth errors and timeouts; the PBKDF2 cost is paid three times per backup. | `PgDump.cs`, `BackupService.cs` | Kill in `finally`; widen the catch; validate the passphrase once. |
| Low | The fly-deploy script passes the backup passphrase through `fly secrets import`, which parses dotenv syntax (`#`, `$`, quotes). | `fly-deploy.ps1` | Quote values and reject unsafe characters. |
| Low | Accessibility: `role="tablist"` without tabs, no `aria-current`, quick buttons whose accessible name omits the home. | `Homes.razor`, `MainLayout.razor`, `HomeCard.razor` | Drop `tablist`, add `aria-current="page"` and an `aria-label` with the name. |
| Low | `Format.SparklinePoints` and `.spark`, `Score`'s unused parameter, `HouseholdScore`, `GraphTokenProvider.IsSignedIn`, `DigestService.Discarded` are unused. | various | Delete. |
| Low | `docs/local-aspire.md` is stale in two places (migrations list; where digest files go). | docs | Update. |

## 3. Design and duplication worth doing

These are not bugs. They are what makes the next feature slower than it should be. Ordered by payoff.

1. **One "household scope".** The rule "this household's homes, or a OneHome favorite" is written three times, every endpoint repeats the same three-line sign-in preamble (about 20 times), and reads are unscoped (see above). A `ICurrentMember` plus an `IHouseholdScope` (`Visible(ids)`, `Require(id)`, profile-scoped loading) would remove all of that.
2. **Typed names instead of strings.** Stage names, view names (`active`, `review`, `tour`, `toured`, `passed`, `all`), tour statuses and transition kinds are string literals in the Api, the Web pages, the JavaScript and the CSS. Chip names alone are listed in four places. One `HomeViews` class, constants in Contracts, a `TransitionKind` enum, a single `SnakeCase` helper (today a "snake-case this enum" call goes through `SnakeEnumConverter<Stage>` even for other enums), and one shared `Limits` class for the bare 4000, 2000, 500, 100 and 40.
3. **Split the big classes.** `SyncRunner` (about 450 lines: lock, throttle, run record, diffing, linking, fees, photos, snapshots) into an orchestrator plus `PhotoSaver`, `HoaFeeReplacer`, `ListingLinker`, a run recorder. `Actions.Map()` (240 lines, four concerns) into sign-in, homes, tours and media groups, with shared `ParseRatings`, `ParseReasons`, `SignInMember`. `HomeDetail.razor` (320 lines) into section components, with `ReasonChips` and `RatingSelect` components used in five and two places.
4. **A transaction-owning unit of work.** `TourService.CompleteAsync` composes several saves across two services inside one transaction; it works because they share a scoped context, but nothing says so. Small non-saving collaborators (`StageTransitioner`, `AssessmentWriter`) with one owner of `SaveChanges` would also give one place to map unique-violation races to 409 and remove the bulk move's per-home queries.
5. **Remove global mutable state.** `TourFormat.Zone` is a static that every test host overwrites; inject a zone service. The `AllowAutoRedirect = false` security setting is copied into the Api and Sync hosts (and a similar one in Web): one `AddOneHomeClient()` extension.
6. **Smaller duplicates.** The terminal-stage list appears five times; the active-stage list twice; address formatting twice; the 500-character truncation four times; two parallel `Availability` enums mapped with `Enum.Parse` (adding a member to one makes every sync throw; add a parity test or an explicit switch); two cookie-option blocks; the map colours live in both `map.js` and `app.css`.
7. **Performance, only if it shows.** Enum parsing allocates for every row (build a static dictionary); the CSV export loads everything twice; the bulk move queries per home; the favorites diff and the tile and photo proxies buffer whole bodies.

## 4. Test gaps

- **No read-side isolation test.** Only tours, photos and writes have one; a test would have caught the main bug above.
- **No concurrency tests** for first-touch, add-the-same-MLS, or a bulk move racing a single one.
- **Sync failure paths are barely covered:** an un-hearted home whose detail fails, an empty or truncated favorites list, a card with a blank MLS number, an exception while saving photos. The fake OneHome client can only fail a detail by a missing dictionary key, and one existing test passes by accident that way.
- **The route-safety tests are weak.** "Every form post refuses a signed-out visitor" only asserts "not 200 and not 204", from a hand-written route list. Enumerating the real endpoints and asserting antiforgery plus a redirect or 401 would replace five near-duplicate tests.
- **The Web `FakeApi` only throws `ApiException`**, so a down Api is untested.
- **The CSP test** checks two directives; adding `'unsafe-inline'` would still pass. Assert the exact policy and that no page has an inline `style=` or inline script.
- The tile-cache test builds the source by hand, so it never exercised the real (broken) registration.
- Nothing tests the PowerShell scripts or `entrypoint.sh`, or runs the sync as the container's service user.

## 5. What was checked and found sound

Retention (14 days, never fewer than 3), the 36-hour backup warning, AES-256-GCM with PBKDF2 at 600,000 rounds, read-back verification before pruning, the Postgres 18 pin, the sync waiting for the Api, `Sync__RunMissedOnStartup=false` locally, no open redirects in the Web app (every redirect is a fixed local path or an integer id), and the map's data block (safe and tested).
