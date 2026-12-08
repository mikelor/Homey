# OneHome fixtures

Redacted samples of real OneHome responses, recorded during the R0 spike (2026-12-07/08). Addresses, listing ids, coordinates, photo URLs, account ids and tokens are replaced with fixture values. Prices, statuses, change types and fees are real (they are what the connector must parse).

| File | Covers |
|---|---|
| `favorites-page.json` | `listingSentimentsSorted` page: one home each for Pending, ComingSoon, BackOnMarket, NewListing and PriceChange |
| `listing-detail-multi-hoa.json` | `listingDetail` with three association fees (mixed frequencies) and the monthly total |
| `listing-detail-single-hoa.json` | `listingDetail` with a single fee |
| `checktoken-response.json` | token exchange response shape (values fake) |
| `listing-suggestions.json` | `listingSuggestionsSearch` result: several candidates (HAND-BUILT from the query's field list; the real call was verified live on 2026-12-08, see r0-findings) and one empty row that must be dropped |
| `error-schema-drift.json` | GraphQL validation error when a field disappears from the schema |
| `error-partial-data.json` | partial data with a data-fetching error (`createdBy`) |

Not yet captured (build by hand and mark as such when added): expired or revoked token, CDN/WAF edge block, rate limit, ActiveUnderContract detail, a favorites page with no results.

Do not add raw responses here. Raw captures stay in `spike/raw/` (git-ignored).
