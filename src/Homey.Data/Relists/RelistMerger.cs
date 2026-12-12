using Microsoft.EntityFrameworkCore;

namespace Homey.Data.Relists;

/// <summary>What the merger found for a home: another home at the same address, and whether it can be merged without asking.</summary>
public sealed record RelistCandidate(int KeepId, int DropId, bool Certain);

public sealed record RelistMergeResult(int KeepId, int DropId, string OldMls, string NewMls, string OldStatus, int? OldDays);

/// <summary>
/// A home is withdrawn and listed again under a new MLS number: OneHome then has two listings, and Homey two homes. This finds such pairs and
/// folds them into one. The home that holds the buyers' decisions (or, failing that, the older one) is kept: it takes the new MLS number and the
/// new listing, keeps the old listing as history, and gets a "Relisted" event. The other home must hold no decisions of its own (no stage,
/// ratings, tour, link or typed fee), so nothing a buyer wrote can be lost. Pure data work on the context it is given; the caller saves
/// in its own transaction where it needs one.
/// </summary>
public sealed class RelistMerger(HomeyDbContext db)
{
    private static readonly Availability[] Ended = [Availability.Withdrawn, Availability.Expired, Availability.Canceled, Availability.Closed, Availability.Deleted];

    public static bool IsEnded(Availability a) => Ended.Contains(a);

    private sealed record Row(int Id, string MlsNumber, string? City, string? Key, DateTimeOffset CreatedAt);

    private async Task<List<Row>> RowsAsync(CancellationToken ct) =>
        (await db.Properties.Select(p => new { p.Id, p.MlsNumber, p.City, p.StreetNumber, p.StreetName, p.UnitNumber, p.CreatedAt }).ToListAsync(ct))
        .Select(p => new Row(p.Id, p.MlsNumber, p.City, AddressKey.Of(p.StreetNumber, p.StreetName, p.UnitNumber), p.CreatedAt)).ToList();

    private static bool SameCity(Row a, Row b) => string.IsNullOrWhiteSpace(a.City) || string.IsNullOrWhiteSpace(b.City) || string.Equals(a.City.Trim(), b.City.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Homes that hold something a buyer wrote. Such a home is never the one that is folded away.</summary>
    private async Task<HashSet<int>> WithDecisionsAsync(CancellationToken ct)
    {
        var ids = new HashSet<int>();
        ids.UnionWith(await db.HouseholdProperties.Select(h => h.PropertyId).ToListAsync(ct));
        ids.UnionWith(await db.Assessments.Select(a => a.PropertyId).ToListAsync(ct));
        ids.UnionWith(await db.Tours.Select(t => t.PropertyId).ToListAsync(ct));
        ids.UnionWith(await db.PropertyLinks.Select(l => l.PropertyId).ToListAsync(ct));
        ids.UnionWith(await db.StageHistories.Select(h => h.PropertyId).ToListAsync(ct));
        ids.UnionWith(await db.HoaFees.Where(f => f.Source == FeeSource.Manual).Select(f => f.PropertyId).ToListAsync(ct));
        // Figures a buyer typed or confirmed on the home itself.
        ids.UnionWith(await db.Properties.Where(p => p.TaxAnnualOverride != null || p.InsuranceAnnualOverride != null || p.HoaNoneConfirmed).Select(p => p.Id).ToListAsync(ct));
        return ids;
    }

    /// <summary>
    /// Every pair of homes at one address, as "keep this, fold away that". Certain: exactly two homes at the address, the older one's OneHome listings
    /// have all ended and the newer one has a listing that began later. Anything else with two homes (and at most one with decisions) is a question for a buyer.
    /// Addresses with three or more homes, or two homes that both hold decisions, are left alone.
    /// </summary>
    public async Task<List<RelistCandidate>> FindAsync(CancellationToken ct)
    {
        var rows = await RowsAsync(ct);
        var decided = await WithDecisionsAsync(ct);
        var dismissed = (await db.RelistDismissals.Select(d => new { d.LowPropertyId, d.HighPropertyId }).ToListAsync(ct)).Select(d => (d.LowPropertyId, d.HighPropertyId)).ToHashSet();
        var listings = (await db.SourceListings.Where(l => l.Source == ListingSource.OneHome).ToListAsync(ct)).GroupBy(l => l.PropertyId).ToDictionary(g => g.Key, g => g.ToList());

        var found = new List<RelistCandidate>();
        foreach (var group in rows.Where(r => r.Key is not null).GroupBy(r => r.Key!))
        {
            var homes = group.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).ToList();
            if (homes.Count != 2 || !SameCity(homes[0], homes[1])) continue;
            var (older, newer) = (homes[0], homes[1]);
            if (dismissed.Contains((Math.Min(older.Id, newer.Id), Math.Max(older.Id, newer.Id)))) continue;

            // Who is kept: the one with decisions. If both hold decisions there is nothing to fold safely.
            var (keep, drop) = (decided.Contains(older.Id), decided.Contains(newer.Id)) switch
            {
                (true, true) => (null, null),
                (false, true) => ((Row?)newer, (Row?)older),
                _ => ((Row?)older, (Row?)newer),
            };
            if (keep is null || drop is null) continue;

            var keepListings = listings.GetValueOrDefault(keep.Id) ?? [];
            var dropListings = listings.GetValueOrDefault(drop.Id) ?? [];
            if (dropListings.Count == 0) continue;           // nothing from OneHome to fold in

            // The ended one is the old listing, the other the new one. Certain when the home that was listed first is wholly ended and the other began after it.
            var firstEnded = keep.Id == older.Id ? keepListings : dropListings;
            var laterListings = keep.Id == older.Id ? dropListings : keepListings;
            var certain = firstEnded.Count > 0 && firstEnded.All(l => IsEnded(l.Availability))
                          && laterListings.Count > 0 && laterListings.Any(l => !IsEnded(l.Availability))
                          && ListedAfter(laterListings, firstEnded);
            found.Add(new RelistCandidate(keep.Id, drop.Id, certain));
        }
        return found;
    }

    /// <summary>True unless both sides say when they were listed and the "later" one was listed before the first.</summary>
    private static bool ListedAfter(List<SourceListing> later, List<SourceListing> first)
    {
        var laterDay = later.Where(l => l.ListedOn is not null).Select(l => l.ListedOn!.Value).DefaultIfEmpty().Max();
        var firstDay = first.Where(l => l.ListedOn is not null).Select(l => l.ListedOn!.Value).DefaultIfEmpty().Max();
        return laterDay == default || firstDay == default || laterDay >= firstDay;
    }

    /// <summary>Folds the certain pairs. Returns what was merged, so the caller can say so.</summary>
    public async Task<List<RelistMergeResult>> MergeCertainAsync(DateTimeOffset now, CancellationToken ct)
    {
        var results = new List<RelistMergeResult>();
        foreach (var c in (await FindAsync(ct)).Where(c => c.Certain))
            if (await MergeAsync(c.KeepId, c.DropId, now, ct) is { } r) results.Add(r);
        return results;
    }

    /// <summary>The other home that could be the same home as this one and has not been ruled out, for the question on its page. Null when there is none.</summary>
    public async Task<RelistCandidate?> QuestionFor(int propertyId, CancellationToken ct) =>
        (await FindAsync(ct)).FirstOrDefault(c => !c.Certain && (c.KeepId == propertyId || c.DropId == propertyId));

    /// <summary>
    /// Folds <paramref name="dropId"/> into <paramref name="keepId"/>. Returns null (and changes nothing) when the home to fold away holds a buyer's
    /// decisions or has no OneHome listing to bring over.
    /// </summary>
    public async Task<RelistMergeResult?> MergeAsync(int keepId, int dropId, DateTimeOffset now, CancellationToken ct)
    {
        // All or nothing. Inside the sync the pass already runs in one transaction, which this joins; from the web page there is none, so one is opened here:
        // a failure half-way must never leave listings, photos or fees moved with the home still there.
        if (db.Database.CurrentTransaction is not null) return await MergeCoreAsync(keepId, dropId, now, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var result = await MergeCoreAsync(keepId, dropId, now, ct);
        await transaction.CommitAsync(ct);
        return result;
    }

    private async Task<RelistMergeResult?> MergeCoreAsync(int keepId, int dropId, DateTimeOffset now, CancellationToken ct)
    {
        if (keepId == dropId) return null;
        if ((await WithDecisionsAsync(ct)).Contains(dropId)) return null;
        var keep = await db.Properties.FirstOrDefaultAsync(p => p.Id == keepId, ct);
        var drop = await db.Properties.FirstOrDefaultAsync(p => p.Id == dropId, ct);
        if (keep is null || drop is null) return null;
        var dropListings = await db.SourceListings.Where(l => l.PropertyId == dropId).ToListAsync(ct);
        if (!dropListings.Any(l => l.Source == ListingSource.OneHome)) return null;
        var keepListings = await db.SourceListings.Where(l => l.PropertyId == keepId).ToListAsync(ct);

        // The listing that ended is the "old" one: it says which MLS number it was and how long it ran.
        var all = keepListings.Concat(dropListings).Where(l => l.Source == ListingSource.OneHome).ToList();
        var oldListing = all.Where(l => IsEnded(l.Availability)).OrderByDescending(l => l.ListedOn ?? DateOnly.MinValue).ThenByDescending(l => l.LastSeenAt).FirstOrDefault();
        var oldMls = oldListing is null ? keep.MlsNumber : (oldListing.PropertyId == keepId ? keep.MlsNumber : drop.MlsNumber);
        int? oldDays = oldListing?.ListedOn is { } listed ? Math.Max(0, (oldListing.EndedOn ?? DateOnly.FromDateTime(oldListing.LastSeenAt.UtcDateTime)).DayNumber - listed.DayNumber) : null;

        // Whose MLS number is the newer one: the home whose listing began later (a live one beats an ended one, then the later-created home). The kept
        // home ends up with that number, whichever of the two homes it was.
        DateOnly LastListed(IEnumerable<SourceListing> l) => l.Where(x => x.Source == ListingSource.OneHome).Select(x => x.ListedOn ?? DateOnly.MinValue).DefaultIfEmpty(DateOnly.MinValue).Max();
        bool AnyLive(IEnumerable<SourceListing> l) => l.Any(x => x.Source == ListingSource.OneHome && !IsEnded(x.Availability));
        var dropIsNewer = (LastListed(dropListings), AnyLive(dropListings), drop.CreatedAt).CompareTo((LastListed(keepListings), AnyLive(keepListings), keep.CreatedAt)) >= 0;
        var newMls = dropIsNewer ? drop.MlsNumber : keep.MlsNumber;

        // What the dropped home knew that ours lacks.
        keep.Beds ??= drop.Beds; keep.Baths ??= drop.Baths; keep.SquareFeet ??= drop.SquareFeet; keep.YearBuilt ??= drop.YearBuilt;
        keep.Latitude ??= drop.Latitude; keep.Longitude ??= drop.Longitude; keep.Subdivision ??= drop.Subdivision;
        keep.City ??= drop.City; keep.State ??= drop.State; keep.PostalCode ??= drop.PostalCode;

        foreach (var l in dropListings) l.PropertyId = keepId;

        // Its history comes with it, except the "new favorite" noise of a home that was never really new.
        var events = await db.ChangeEvents.Where(e => e.PropertyId == dropId).ToListAsync(ct);
        foreach (var e in events)
        {
            if (e.Kind is ChangeEventKind.Favorited or ChangeEventKind.NewListing) db.ChangeEvents.Remove(e);
            else e.PropertyId = keepId;
        }

        // The photo and the fees of the newer listing are the fresher ones.
        var dropPhoto = await db.PropertyPhotos.FirstOrDefaultAsync(p => p.PropertyId == dropId, ct);
        var keepPhoto = await db.PropertyPhotos.FirstOrDefaultAsync(p => p.PropertyId == keepId, ct);
        if (dropPhoto is not null && (keepPhoto is null || dropPhoto.FetchedAt >= keepPhoto.FetchedAt))
        {
            if (keepPhoto is null) db.PropertyPhotos.Add(new PropertyPhoto { PropertyId = keepId, MediaKey = dropPhoto.MediaKey, ContentType = dropPhoto.ContentType, Bytes = dropPhoto.Bytes, FetchedAt = dropPhoto.FetchedAt });
            else (keepPhoto.MediaKey, keepPhoto.ContentType, keepPhoto.Bytes, keepPhoto.FetchedAt) = (dropPhoto.MediaKey, dropPhoto.ContentType, dropPhoto.Bytes, dropPhoto.FetchedAt);
        }
        var dropFees = await db.HoaFees.Where(f => f.PropertyId == dropId && f.Source == FeeSource.OneHome).ToListAsync(ct);
        if (dropFees.Count > 0)
        {
            db.HoaFees.RemoveRange(await db.HoaFees.Where(f => f.PropertyId == keepId && f.Source == FeeSource.OneHome).ToListAsync(ct));
            await db.SaveChangesAsync(ct);               // the old fees must be gone before the new ones take their names
            foreach (var f in dropFees) f.PropertyId = keepId;
        }
        await db.SaveChangesAsync(ct);

        db.Properties.Remove(drop);
        await db.SaveChangesAsync(ct);                   // the MLS number is unique: free it before the kept home takes it
        keep.MlsNumber = newMls;
        var status = await WriteRelistEventsAsync(keepId, oldMls, newMls, oldListing, oldDays, all, now, ct);
        return new RelistMergeResult(keepId, dropId, oldMls, newMls, status, oldDays);
    }

    /// <summary>
    /// The history of a relist: the "Relisted" line (new MLS number, the old one, how that listing ended and after how many days), and, when the new listing
    /// is at a different price from the old one, an ordinary price change after it. A relist at a different price is a price change like any other: it reaches
    /// the digest and the card too. The listings are compared newest first by the day they went on the market. Returns how the old listing ended.
    /// </summary>
    private async Task<string> WriteRelistEventsAsync(int keepId, string oldMls, string newMls, SourceListing? oldListing, int? oldDays, List<SourceListing> all, DateTimeOffset now, CancellationToken ct)
    {
        var status = oldListing is null ? "ended" : Snake(oldListing.Availability);
        db.ChangeEvents.Add(new ChangeEvent
        {
            PropertyId = keepId, Kind = ChangeEventKind.Relisted, DetectedAt = now,
            OldValue = $"{oldMls}|{status}|{(oldDays is { } d ? d.ToString(System.Globalization.CultureInfo.InvariantCulture) : "")}", NewValue = newMls,
        });
        await db.SaveChangesAsync(ct);

        var byAge = all.OrderByDescending(l => l.ListedOn ?? DateOnly.MinValue).ThenByDescending(l => l.FirstSeenAt).ToList();
        var newest = byAge.FirstOrDefault();
        var before = byAge.Skip(1).FirstOrDefault(l => l.ListPrice is not null);
        if (newest?.ListPrice is { } price && before?.ListPrice is { } was && price != was)
        {
            db.ChangeEvents.Add(new ChangeEvent
            {
                PropertyId = keepId, SourceListingId = newest.Id, Kind = ChangeEventKind.PriceChange, DetectedAt = now,
                OldValue = was.ToString("F2", System.Globalization.CultureInfo.InvariantCulture), NewValue = price.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
            });
            await db.SaveChangesAsync(ct);
        }
        return status;
    }

    /// <summary>
    /// A relist found by searching OneHome rather than folded in from a second home: <paramref name="newListing"/> (already saved, read from OneHome) now belongs to
    /// <paramref name="keep"/>, which takes its MLS number, and the history says so. Nothing else of the home changes. The home's older listings must all have ended.
    /// </summary>
    public async Task<RelistMergeResult> AttachAsync(Property keep, SourceListing newListing, string newMls, DateTimeOffset now, CancellationToken ct)
    {
        var all = await db.SourceListings.Where(l => l.PropertyId == keep.Id && l.Source == ListingSource.OneHome).ToListAsync(ct);
        var oldListing = all.Where(l => l.Id != newListing.Id && IsEnded(l.Availability)).OrderByDescending(l => l.ListedOn ?? DateOnly.MinValue).ThenByDescending(l => l.LastSeenAt).FirstOrDefault();
        int? oldDays = oldListing?.ListedOn is { } listed ? Math.Max(0, (oldListing.EndedOn ?? DateOnly.FromDateTime(oldListing.LastSeenAt.UtcDateTime)).DayNumber - listed.DayNumber) : null;
        var oldMls = keep.MlsNumber;
        keep.MlsNumber = newMls;
        var status = await WriteRelistEventsAsync(keep.Id, oldMls, newMls, oldListing, oldDays, all, now, ct);
        return new RelistMergeResult(keep.Id, 0, oldMls, newMls, status, oldDays);
    }

    /// <summary>A buyer said these two are not the same home: remember it so the question is not asked again.</summary>
    public async Task DismissAsync(int a, int b, DateTimeOffset now, CancellationToken ct)
    {
        var (low, high) = (Math.Min(a, b), Math.Max(a, b));
        if (low == high || await db.RelistDismissals.AnyAsync(d => d.LowPropertyId == low && d.HighPropertyId == high, ct)) return;
        db.RelistDismissals.Add(new RelistDismissal { LowPropertyId = low, HighPropertyId = high, At = now });
        await db.SaveChangesAsync(ct);
    }

    private static string Snake(Availability a) => string.Concat(a.ToString().Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));
}
