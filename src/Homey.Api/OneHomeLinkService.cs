using Homey.Connectors.OneHome;
using Homey.Contracts;
using Homey.Data;
using Microsoft.EntityFrameworkCore;

namespace Homey.Api;

/// <summary>
/// Builds the address of a home on the OneHome website, with the agent's key on the end (OneHome pages need it). The key is read from
/// Homey's own settings at the moment a buyer clicks, used for one redirect, and never put in a page, a log or the database.
/// Only homes on this household's list, or OneHome favorites, can be opened.
/// </summary>
public sealed class OneHomeLinkService(HomeyDbContext db, OneHomeOptions options)
{
    public async Task<OneHomeLinkDto> LinkAsync(Member member, int propertyId, CancellationToken ct)
    {
        var visible = await db.HouseholdProperties.AnyAsync(h => h.PropertyId == propertyId && h.SearchProfileId == member.SearchProfileId, ct)
            || await db.SourceListings.AnyAsync(l => l.PropertyId == propertyId && l.Source == ListingSource.OneHome && l.IsFavorite, ct);
        var key = visible
            ? await db.SourceListings.Where(l => l.PropertyId == propertyId && l.Source == ListingSource.OneHome).Select(l => l.SourceKey).FirstOrDefaultAsync(ct)
            : null;
        if (string.IsNullOrEmpty(key)) throw new HomeyApiException(404, "OneHome does not have a page for that home yet.");

        string token;
        try { token = OneHomeClient.ExtractEmailToken(options.MagicLink); }
        catch (ArgumentException) { throw new HomeyApiException(404, "There is no OneHome link saved, so the page cannot be opened."); }

        var url = new Uri(options.PortalAddress, $"/en-US/property/{Uri.EscapeDataString(key)}?token={Uri.EscapeDataString(token)}");
        return new OneHomeLinkDto(url.AbsoluteUri);
    }
}
