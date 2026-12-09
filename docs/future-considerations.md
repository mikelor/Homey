# Future Considerations

Things we looked at and deliberately did not build. Each entry says why, and what would make us reconsider. Nothing here is scheduled. The bigger "Later" list (compare view, tour planner, MCP server, licensed MLS feed, commute and school data) is in [product-design.md](product-design.md) section 4.

## Property tax from Clark County Assessor records (was D-19)

**Decision (2026-12-08):** not now. Homey uses the listing's annual tax amount (`TaxAnnualAmount`, present on every home sampled) and the tax-rate assumption the owner sets in Settings (D-11) for homes with no figure.

**Why:**
- The Assessor offers no public API. Bulk data files (secured and unsecured rolls, sales history) are sold by subscription or request form, and a separate GIS subscription is about $7,500 a year. Free downloads are limited to GIS layers such as parcel boundaries.
- The web parcel lookup is meant for people, and its terms on automated use were not checked.
- Assessed value is not a tax bill; turning it into tax dollars needs the district rate and exemptions, which is the same estimate the owner's rate assumption already makes.
- The listing's tax figure may differ from the buyers' real bill (the tax year was empty on every sampled home), so the monthly cost carries an "estimate" caveat instead.

**Reopen if:** a short list of homes is close to an offer and the tax figure matters to the decision (then look up those parcels by hand), the Assessor publishes a free or permitted feed, or the agent or lender can supply a licensed data source. Details: [r0-findings.md](r0-findings.md) section S1.

## Mirroring Zillow favorites into OneHome

**Status:** unanswered. The agent agreed to a daily read-only sync (D-01 closed), but we did not ask or learn whether they will also add homes the buyers favorite on Zillow to the OneHome portal.

**Why it can wait:** Zillow is off by default and OneHome is the primary source. Homes found elsewhere can be added by link or address (R2, add-by-link).

**Reopen if:** the buyers keep finding homes on Zillow that never reach OneHome. Ask the agent then, in the same message as the licensed-feed question (D-18).
