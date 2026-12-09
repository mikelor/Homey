using Homey.Connectors.OneHome;
using Homey.Contracts;
using Homey.Data;
using Microsoft.EntityFrameworkCore;

namespace Homey.Api;

/// <summary>
/// Adds a home the buyers found somewhere other than their OneHome favorites. It is looked up in OneHome (the same exact-match rule
/// the sync uses to link imported homes), then saved as a New candidate with its OneHome listing, which the next sync keeps up to date.
/// </summary>
public sealed class AddHomeService(HomeyDbContext db, IOneHomeClient oneHome, TimeProvider clock)
{
    public async Task<AddHomeResultDto> AddAsync(Member member, string? text, CancellationToken ct)
    {
        if (!ListingInputParser.TryParse(text, out var input, out var problem)) throw new HomeyApiException(400, problem);

        var profile = await db.SearchProfiles.FirstOrDefaultAsync(p => p.Id == member.SearchProfileId, ct)
            ?? throw new HomeyApiException(400, "There is no search profile yet. Run the spreadsheet import first.");

        IReadOnlyList<ListingSuggestion> hits;
        try { hits = await oneHome.SearchByAddressAsync(input!.SearchText, ct); }
        catch (OneHomeAuthException) { throw new HomeyApiException(502, "OneHome rejected the saved link. Ask your agent for a new one."); }
        catch (OneHomeBlockedException) { throw new HomeyApiException(502, "OneHome blocked the lookup. Check before trying again."); }
        catch (Exception ex) when (ex is OneHomeSchemaException or HttpRequestException or TaskCanceledException)
        { throw new HomeyApiException(502, "Could not look that up in OneHome right now. Try again in a minute."); }

        var match = Pick(input!, hits);

        // Already in the database? Then there is nothing to create, only (maybe) a household row to add.
        var existing = await db.Properties.FirstOrDefaultAsync(p => p.MlsNumber == match.MlsNumber, ct);
        var now = clock.GetUtcNow();
        if (existing is not null)
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await EnsureOneHomeListingAsync(existing.Id, match, now, ct);
            await KeepLinkAsync(existing.Id, input!, now, ct);
            var household = await db.HouseholdProperties.FirstOrDefaultAsync(h => h.SearchProfileId == profile.Id && h.PropertyId == existing.Id, ct);
            if (household is not null)
            {
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return new AddHomeResultDto(existing.Id, household.Stage is Stage.Passed or Stage.TouredDiscarded
                    ? "You already looked at this one and passed. Open it to reconsider."
                    : "That one is already on your list.", AlreadyHad: true);
            }
            AddHousehold(profile, member, existing.Id, now);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return new AddHomeResultDto(existing.Id, "Added to your list.", AlreadyHad: false);
        }

        // One transaction: a failure part-way leaves no property without its listing and household row.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var property = new Property
        {
            MlsNumber = match.MlsNumber, StreetNumber = match.StreetNumber, StreetName = match.StreetName, City = match.City, CreatedAt = now,
            OneHomeLinkCheckedAt = now,
        };
        db.Properties.Add(property);
        await db.SaveChangesAsync(ct);

        await EnsureOneHomeListingAsync(property.Id, match, now, ct);
        await KeepLinkAsync(property.Id, input!, now, ct);
        AddHousehold(profile, member, property.Id, now);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new AddHomeResultDto(property.Id, "Added. The next refresh fills in the details.", AlreadyHad: false);
    }

    /// <summary>Keeps the Zillow, Redfin or Realtor.com link the buyer pasted (if they pasted one), once, so it can be shown on the home.</summary>
    private async Task KeepLinkAsync(int propertyId, ListingInput input, DateTimeOffset now, CancellationToken ct)
    {
        if (input.SourceUrl is null || input.SourceSite is null) return;
        if (await db.PropertyLinks.AnyAsync(l => l.PropertyId == propertyId && l.Url == input.SourceUrl, ct)) return;
        db.PropertyLinks.Add(new PropertyLink { PropertyId = propertyId, Site = input.SourceSite, Url = input.SourceUrl, AddedAt = now });
    }

    /// <summary>Links the property to the exact OneHome listing so the next sync knows it. Never changes a link that already exists.</summary>
    private async Task EnsureOneHomeListingAsync(int propertyId, ListingSuggestion match, DateTimeOffset now, CancellationToken ct)
    {
        var hasLink = await db.SourceListings.AnyAsync(l => l.Source == ListingSource.OneHome && (l.PropertyId == propertyId || l.SourceKey == match.Id), ct);
        if (hasLink) return;
        db.SourceListings.Add(new SourceListing
        {
            PropertyId = propertyId, Source = ListingSource.OneHome, SourceKey = match.Id, IsFavorite = false,
            FirstSeenAt = now, LastSeenAt = now, Availability = Homey.Data.Availability.Unknown, ListPrice = match.ListPrice,
        });
    }

    /// <summary>Exactly one listing must match. A same-street neighbour or a guess is never taken.</summary>
    private static ListingSuggestion Pick(ListingInput input, IReadOnlyList<ListingSuggestion> hits)
    {
        if (input.IsMls)
        {
            return hits.FirstOrDefault(h => h.MlsNumber == input.MlsNumber)
                ?? throw new HomeyApiException(404, $"OneHome has no listing with MLS {input.MlsNumber}.");
        }

        var key = ListingInputParser.StreetKey(input.StreetName);
        var matches = hits.Where(h => h.StreetNumber == input.StreetNumber && ListingInputParser.StreetKey(h.StreetName) == key).ToList();
        return matches.Count switch
        {
            0 => throw new HomeyApiException(404, $"OneHome has no listing at {input.SearchText}. Check the spelling, or use the MLS number."),
            1 => matches[0],
            _ => throw new HomeyApiException(400, $"More than one home matches {input.SearchText} (MLS {string.Join(", ", matches.Select(m => m.MlsNumber).Take(4))}). Add it by MLS number."),
        };
    }

    private void AddHousehold(SearchProfile profile, Member member, int propertyId, DateTimeOffset now)
    {
        db.HouseholdProperties.Add(new HouseholdProperty { SearchProfileId = profile.Id, PropertyId = propertyId, Stage = Stage.NewCandidate, StageChangedAt = now });
        db.StageHistories.Add(new StageHistory
        {
            SearchProfileId = profile.Id, PropertyId = propertyId, FromStage = null, ToStage = Stage.NewCandidate, MemberId = member.Id, At = now, Note = "Added by link, address or MLS number.",
        });
    }
}
