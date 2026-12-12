using System.Globalization;
using Homey.Data;
using Homey.Data.Relists;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using C = Homey.Connectors.OneHome;

namespace Homey.Sync;

public sealed class SyncOptions
{
    /// <summary>Re-read a listing's full detail (HOA, tax) at least this often, even when nothing else changed.</summary>
    public int DetailRefreshDays { get; set; } = 7;
    /// <summary>Minimum time between runs for manual triggers, so repeated clicks cannot hammer OneHome.</summary>
    public TimeSpan MinManualInterval { get; set; } = TimeSpan.FromMinutes(5);
    /// <summary>A tracked home that OneHome could not match by address is searched again only after this many days.</summary>
    public int LinkRetryDays { get; set; } = 7;
    /// <summary>At most this many address searches per run, so a big import cannot turn one run into hundreds of calls.</summary>
    public int MaxLinkSearchesPerRun { get; set; } = 25;
    /// <summary>A home whose listing ended is searched for a relisting (by address) at most this often.</summary>
    public int RelistSearchRetryDays { get; set; } = 3;
    /// <summary>At most this many relist searches per run (each is an address search and, on a hit, one detail read).</summary>
    public int MaxRelistSearchesPerRun { get; set; } = 10;
    /// <summary>At most this many photos are downloaded per run (a first sync of a big list is spread over a few days).</summary>
    public int MaxPhotosPerRun { get; set; } = 60;
}

public enum SyncOutcome { Succeeded, Failed, NeedsNewLink, Blocked, SchemaDrift, AlreadyRunning, Throttled }

public sealed record SyncResult(
    SyncOutcome Outcome, int? RunId, int HomesChecked, int HomesChanged, int EventsWritten, string? Message, TimeSpan? RetryAfter = null, int HomesLinked = 0, IReadOnlyList<int>? RelistedHomeIds = null, IReadOnlyList<int>? PossibleDuplicateHomeIds = null);

/// <summary>
/// One sync pass: read OneHome, record what changed, never touch a person's decisions.
/// Writes only property, source_listing, listing_snapshot, change_event, hoa_fee (OneHome rows) and sync_run.
/// </summary>
public sealed class SyncRunner(HomeyDbContext db, C.IOneHomeClient client, SyncOptions options, TimeProvider clock)
{
    /// <summary>Postgres advisory lock key: only one sync runs at a time, even across machines.</summary>
    public const long AdvisoryLockKey = 7_245_001;

    private static readonly Stage[] TerminalStages = [Stage.Passed, Stage.TouredDiscarded, Stage.Closed, Stage.Lost];

    private sealed record Observation(
        Availability Availability, decimal? Price, decimal? Previous, string? Change, DateTimeOffset? ChangeAt,
        bool FromDetail, decimal? Tax = null, int? TaxYear = null, IReadOnlyList<C.HoaFee>? Fees = null, C.ListingPhoto? Photo = null, C.GeoPoint? Location = null, C.HomeFacts? Facts = null, string? Subdivision = null, DateOnly? ListedOn = null, bool IsForSale = true);

    private sealed class Counters
    {
        public int Checked, Warnings, Linked, Relisted;
        public HashSet<int> CreatedHomeIds = [];           // homes this run made (a favorite Homey had not seen)
        public List<int> DuplicateHomeIds = [];            // new homes that look like a home we already had, and could not be merged without asking
        public List<int> RelistedHomeIds = [];            // the homes that a relist was folded into, in the order it happened
        public HashSet<int> LinkedListingIds = [];
        public HashSet<int> ChangedProperties = [];
        public Dictionary<int, C.ListingPhoto> Photos = [];   // property id -> its current first photo, to fetch after the pass commits
        public int Events;
    }

    public async Task<SyncResult> RunAsync(SyncTrigger trigger, CancellationToken ct = default)
    {
        await db.Database.OpenConnectionAsync(ct);
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        try
        {
            if (!await TryLockAsync(connection, ct))
                return new SyncResult(SyncOutcome.AlreadyRunning, null, 0, 0, 0, "Another sync is already running.");
            try
            {
                var now = clock.GetUtcNow();
                if (trigger == SyncTrigger.Manual)
                {
                    var last = await db.SyncRuns.OrderByDescending(r => r.StartedAt).FirstOrDefaultAsync(ct);
                    if (last is not null && now - last.StartedAt < options.MinManualInterval)
                    {
                        var wait = options.MinManualInterval - (now - last.StartedAt);
                        return new SyncResult(SyncOutcome.Throttled, null, 0, 0, 0, "A sync ran a moment ago. Try again shortly.", wait);
                    }
                }
                return await RunLockedAsync(trigger, now, ct);
            }
            finally
            {
                await UnlockAsync(connection);
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private async Task<SyncResult> RunLockedAsync(SyncTrigger trigger, DateTimeOffset now, CancellationToken ct)
    {
        // We hold the sync lock, so no other sync is running: any run still marked Running was cut off when its program stopped.
        // Close those rows so they do not stay "running" forever.
        await db.SyncRuns.Where(r => r.Status == SyncStatus.Running)
            .ExecuteUpdateAsync(u => u
                .SetProperty(r => r.Status, SyncStatus.Failed)
                .SetProperty(r => r.FinishedAt, now)
                .SetProperty(r => r.Error, "Interrupted: the program stopped before this sync finished. Nothing from it was saved."), ct);

        var run = new SyncRun { Trigger = trigger, StartedAt = now, Status = SyncStatus.Running };
        db.SyncRuns.Add(run);
        await db.SaveChangesAsync(ct);

        var counters = new Counters();
        SyncOutcome outcome;
        string? message = null;
        // The whole pass is one transaction: either every home's changes are kept, or (on any failure) none are, so a half-finished
        // run never leaves a home without its first snapshot. The run record itself is saved after, outside the transaction.
        var transaction = await db.Database.BeginTransactionAsync(ct);
        IReadOnlyDictionary<int, C.ListingPhoto> photos = new Dictionary<int, C.ListingPhoto>();
        try
        {
            await SyncAsync(now, counters, ct);
            await transaction.CommitAsync(ct);
            run.Status = SyncStatus.Succeeded;
            outcome = SyncOutcome.Succeeded;
            photos = counters.Photos;
        }
        catch (C.OneHomeAuthException ex) { (run.Status, outcome, message) = (SyncStatus.NeedsNewLink, SyncOutcome.NeedsNewLink, ex.Message); }
        catch (C.OneHomeBlockedException ex) { (run.Status, outcome, message) = (SyncStatus.Blocked, SyncOutcome.Blocked, ex.Message); }
        catch (C.OneHomeSchemaException ex) { (run.Status, outcome, message) = (SyncStatus.SchemaDrift, SyncOutcome.SchemaDrift, ex.Message); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Stopped part-way (the program is shutting down). A timeout talking to OneHome is not this: it is an ordinary failure below. The whole pass rolls back below, so nothing half-done is kept; the run
            // record is closed so it does not stay "running", and saving it must not itself be cancelled.
            (run.Status, outcome, message) = (SyncStatus.Failed, SyncOutcome.Failed, "Stopped before it finished. Nothing from it was saved.");
        }
        catch (Exception ex)
        {
            (run.Status, outcome, message) = (SyncStatus.Failed, SyncOutcome.Failed, $"{ex.GetType().Name}: {ex.Message}");
        }

        await transaction.DisposeAsync(); // rolls back if the pass did not commit
        if (outcome != SyncOutcome.Succeeded) counters = new Counters { Warnings = counters.Warnings }; // do not claim work that was rolled back
        db.ChangeTracker.Clear(); // drop anything half-written by a failed pass before saving the run itself
        if (outcome == SyncOutcome.Succeeded)
        {
            // Photos are best effort. If the program is stopping, the ones not yet saved come with the next sync; the run still gets its record.
            try { counters.Warnings += await SavePhotosAsync(photos, now, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { counters.Warnings++; db.ChangeTracker.Clear(); }
            catch (Exception) when (!ct.IsCancellationRequested) { counters.Warnings++; db.ChangeTracker.Clear(); }   // the pass already committed: never lose the run's record over a photo
        }
        run.FinishedAt = clock.GetUtcNow();
        run.HomesChecked = counters.Checked;
        run.HomesChanged = counters.ChangedProperties.Count;
        run.HomesLinked = counters.Linked;
        run.EventsWritten = counters.Events;
        run.Warnings = counters.Warnings;
        run.Error = message is null ? null : message[..Math.Min(500, message.Length)];
        db.SyncRuns.Update(run);
        await db.SaveChangesAsync(CancellationToken.None);   // the record of how the run ended is always saved, even if the run was cancelled

        return new SyncResult(outcome, run.Id, counters.Checked, counters.ChangedProperties.Count, counters.Events, run.Error, HomesLinked: counters.Linked, RelistedHomeIds: counters.RelistedHomeIds, PossibleDuplicateHomeIds: counters.DuplicateHomeIds);
    }

    /// <summary>
    /// After the pass has committed (so a slow or failing download can never undo it), downloads the first photo of each home whose
    /// photo is new or changed. Best effort: a refused or broken photo is skipped and counted as a warning, never a failed sync.
    /// Returns the number of photos that could not be kept.
    /// </summary>
    private async Task<int> SavePhotosAsync(IReadOnlyDictionary<int, C.ListingPhoto> photos, DateTimeOffset now, CancellationToken ct)
    {
        if (photos.Count == 0) return 0;
        var ids = photos.Keys.ToList();
        var have = await db.PropertyPhotos.Where(p => ids.Contains(p.PropertyId)).Select(p => new { p.PropertyId, p.MediaKey }).ToDictionaryAsync(p => p.PropertyId, p => p.MediaKey, ct);
        var failed = 0;
        var fetched = 0;
        foreach (var (propertyId, photo) in photos)
        {
            // Same photo key as the copy we hold: nothing to do. A photo with no key is fetched only when we hold none.
            if (have.TryGetValue(propertyId, out var key) && (photo.Key is null || photo.Key == key)) continue;
            if (fetched++ >= options.MaxPhotosPerRun) break;
            try
            {
                var data = await client.DownloadPhotoAsync(photo.Url, ct);
                if (data is null) { failed++; continue; }
                var row = await db.PropertyPhotos.FirstOrDefaultAsync(p => p.PropertyId == propertyId, ct);
                if (row is null) db.PropertyPhotos.Add(row = new PropertyPhoto { PropertyId = propertyId });
                row.MediaKey = photo.Key ?? "";
                row.ContentType = data.ContentType;
                row.Bytes = data.Bytes;
                row.FetchedAt = now;
                await db.SaveChangesAsync(ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                failed++;
                db.ChangeTracker.Clear();
            }
        }
        return failed;
    }

    private async Task SyncAsync(DateTimeOffset now, Counters counters, CancellationToken ct)
    {
        var favorites = await client.GetFavoritesAsync(ct);
        var seenListingIds = new HashSet<int>();
        var favoriteKeys = favorites.Select(f => f.Id).ToHashSet();

        foreach (var card in favorites)
        {
            // A listing we already hold finds its home by its own key first: after a relist the home carries the new MLS number, and the old
            // listing (still a favorite on OneHome) must go on belonging to it instead of making a second home.
            var byKey = await db.SourceListings.Where(l => l.Source == ListingSource.OneHome && l.SourceKey == card.Id).Select(l => (int?)l.PropertyId).FirstOrDefaultAsync(ct);
            var property = byKey is { } keyedId
                ? await db.Properties.FirstOrDefaultAsync(p => p.Id == keyedId, ct)
                : await db.Properties.FirstOrDefaultAsync(p => p.MlsNumber == card.MlsNumber, ct);
            var propertyIsNew = property is null;
            if (property is null)
            {
                property = new Property
                {
                    MlsNumber = card.MlsNumber, StreetNumber = card.StreetNumber, StreetName = card.StreetName, City = card.City, CreatedAt = now,
                };
                db.Properties.Add(property);
                await db.SaveChangesAsync(ct);
                counters.CreatedHomeIds.Add(property.Id);
            }

            // The card's own listing, by key. A home can hold several (a relist leaves the old one beside the new one), so "the home's listing"
            // is not enough. A lone listing under another key that no favorite claims is still ours (it was linked by address), so it is reused.
            var homeListings = await db.SourceListings.Where(l => l.PropertyId == property.Id && l.Source == ListingSource.OneHome).ToListAsync(ct);
            var listing = homeListings.FirstOrDefault(l => l.SourceKey == card.Id)
                          ?? (homeListings.Count == 1 && !favoriteKeys.Contains(homeListings[0].SourceKey) ? homeListings[0] : null);
            var isFirst = listing is null;
            var wasFavorite = listing?.IsFavorite ?? false;
            if (listing is null)
            {
                listing = new SourceListing
                {
                    PropertyId = property.Id, Source = ListingSource.OneHome, SourceKey = card.Id, FirstSeenAt = now, LastSeenAt = now,
                };
                db.SourceListings.Add(listing);
                await db.SaveChangesAsync(ct);
            }
            seenListingIds.Add(listing.Id);

            var cardObs = new Observation(Map(card.Availability), card.ListPrice, card.PreviousListPrice, card.LastChange.ToString(), card.LastChangeAt, FromDetail: false, Photo: card.Photo, Location: card.Location, Facts: card.Facts, Subdivision: card.Subdivision, ListedOn: card.ListedOn);
            var stage = await StageOfAsync(property.Id, ct);
            var obs = cardObs;
            if (IsTracked(stage) && NeedsDetail(listing, cardObs, isFirst, now))
                obs = (await ReadDetailAsync(card.Id, ct)) with { Photo = card.Photo, Location = card.Location, Facts = card.Facts, Subdivision = card.Subdivision, ListedOn = card.ListedOn };

            var events = new List<(ChangeEventKind Kind, string? Old, string? New)>();
            if (propertyIsNew || (!isFirst && !wasFavorite)) events.Add((ChangeEventKind.Favorited, null, null));
            if (!isFirst) events.AddRange(Compare(listing, obs));

            listing.IsFavorite = true;
            await ApplyAsync(property, listing, obs, events, now, counters, ct);
        }

        await LinkUnlinkedHomesAsync(now, counters, ct);

        // Homes being followed whose listing ended: look on OneHome for the same address listed again, even though nobody favorited the new listing.
        await FindRelistsAsync(now, counters, ct);

        // Fold a relisted home (withdrawn, then listed again under a new MLS number) into the one home it already is. Only the certain cases; the
        // doubtful ones are put to the buyers on the home's page.
        var relists = new RelistMerger(db);
        foreach (var merged in await relists.MergeCertainAsync(now, ct))
        {
            counters.Relisted++;
            counters.RelistedHomeIds.Add(merged.KeepId);
            // The folded-away home no longer exists: what was noted for it now belongs to the home that took its place.
            if (counters.Photos.Remove(merged.DropId, out var photo)) counters.Photos[merged.KeepId] = photo;
            if (counters.ChangedProperties.Remove(merged.DropId)) counters.ChangedProperties.Add(merged.KeepId);
        }

        // A favorite this run saw for the first time that looks like a home we already hold (a passed home listed again, say) but that could not be
        // folded in without asking: say so, so it is not taken for a brand new home. (Pairs already known are on the list's notices, not repeated here.)
        foreach (var doubtful in (await relists.FindAsync(ct)).Where(c => !c.Certain))
        {
            var fresh = counters.CreatedHomeIds.Contains(doubtful.DropId) ? doubtful.DropId : counters.CreatedHomeIds.Contains(doubtful.KeepId) ? doubtful.KeepId : 0;
            if (fresh != 0) counters.DuplicateHomeIds.Add(fresh);
        }

        // Listings that were favorites and are not any more: record it, never touch a stage.
        var others =await db.SourceListings.Where(l => l.Source == ListingSource.OneHome && !seenListingIds.Contains(l.Id)).ToListAsync(ct);
        foreach (var listing in others)
        {
            var property = await db.Properties.SingleAsync(p => p.Id == listing.PropertyId, ct);
            var events = new List<(ChangeEventKind Kind, string? Old, string? New)>();
            if (listing.IsFavorite) { listing.IsFavorite = false; events.Add((ChangeEventKind.Unfavorited, null, null)); }

            var stage = await StageOfAsync(property.Id, ct);
            if (stage is null || !IsTracked(stage))
            {
                await ApplyAsync(property, listing, null, events, now, counters, ct);
                continue;
            }
            var obs = await ReadDetailAsync(listing.SourceKey, ct);
            // A listing linked in this very run has no earlier observation, so there is nothing to compare against.
            if (!counters.LinkedListingIds.Contains(listing.Id)) events.AddRange(Compare(listing, obs));
            await ApplyAsync(property, listing, obs, events, now, counters, ct);
        }
    }

    /// <summary>
    /// Tracked homes that have no OneHome listing yet (imported from the spreadsheet, not on the favorites list) are looked up
    /// by street address. A hit counts only when its MLS number equals ours exactly: a same-street neighbor is never linked.
    /// A miss is remembered and retried after <see cref="SyncOptions.LinkRetryDays"/>.
    /// </summary>
    private async Task LinkUnlinkedHomesAsync(DateTimeOffset now, Counters counters, CancellationToken ct)
    {
        var retryBefore = now - TimeSpan.FromDays(options.LinkRetryDays);
        var due = await db.Properties
            .Where(p => db.HouseholdProperties.Any(h => h.PropertyId == p.Id
                        && h.Stage != Stage.Passed && h.Stage != Stage.TouredDiscarded && h.Stage != Stage.Closed && h.Stage != Stage.Lost)
                     && !db.SourceListings.Any(l => l.PropertyId == p.Id && l.Source == ListingSource.OneHome)
                     && (p.OneHomeLinkCheckedAt == null || p.OneHomeLinkCheckedAt <= retryBefore))
            .OrderBy(p => p.OneHomeLinkCheckedAt).ThenBy(p => p.Id)
            .Take(options.MaxLinkSearchesPerRun)
            .ToListAsync(ct);

        foreach (var property in due)
        {
            property.OneHomeLinkCheckedAt = now;
            if (string.IsNullOrWhiteSpace(property.StreetNumber) || string.IsNullOrWhiteSpace(property.StreetName))
            {
                counters.Warnings++; // not enough address to search with
                await db.SaveChangesAsync(ct);
                continue;
            }

            var hits = await client.SearchByAddressAsync($"{property.StreetNumber} {property.StreetName}".Trim(), ct);
            var match = hits.FirstOrDefault(h => h.MlsNumber == property.MlsNumber);
            if (match is null)
            {
                counters.Warnings++;
                await db.SaveChangesAsync(ct);
                continue;
            }

            var listing = new SourceListing
            {
                PropertyId = property.Id, Source = ListingSource.OneHome, SourceKey = match.Id, IsFavorite = false,
                FirstSeenAt = now, LastSeenAt = now, Availability = Availability.Unknown,
            };
            db.SourceListings.Add(listing);
            await db.SaveChangesAsync(ct);
            counters.Linked++;
            counters.LinkedListingIds.Add(listing.Id);
        }
    }

    private static readonly Availability[] EndedStatuses = [Availability.Withdrawn, Availability.Expired, Availability.Canceled, Availability.Closed, Availability.Deleted];

    /// <summary>
    /// A home that is still being followed (not passed, discarded, lost or closed) and whose OneHome listing has ended may have been listed again under a new MLS
    /// number that nobody favorited, so sync would never see it. Each such home is searched on OneHome by its address (read-only, the same search used to link a
    /// home); a match is only taken when it is the one other listing at exactly that address, it is live, and Homey does not already hold it. It then becomes a listing
    /// of the same home, which takes the new MLS number and gets the "Relisted" history, like any other relist. Searched at most every <see cref="SyncOptions.RelistSearchRetryDays"/>
    /// days, and at most <see cref="SyncOptions.MaxRelistSearchesPerRun"/> a run. A search that fails is a warning; a refused or blocked sign-in still stops the run.
    /// </summary>
    private async Task FindRelistsAsync(DateTimeOffset now, Counters counters, CancellationToken ct)
    {
        var retryBefore = now - TimeSpan.FromDays(options.RelistSearchRetryDays);
        var ended = EndedStatuses;
        var due = await db.Properties
            .Where(p => !db.HouseholdProperties.Any(h => h.PropertyId == p.Id && (h.Stage == Stage.Passed || h.Stage == Stage.TouredDiscarded || h.Stage == Stage.Closed || h.Stage == Stage.Lost))
                     && (p.RelistCheckedAt == null || p.RelistCheckedAt <= retryBefore)
                     && p.StreetNumber != null && p.StreetNumber != "" && p.StreetName != null && p.StreetName != ""
                     && (p.UnitNumber == null || p.UnitNumber == "")
                     && db.SourceListings.Any(l => l.PropertyId == p.Id && l.Source == ListingSource.OneHome)
                     && !db.SourceListings.Any(l => l.PropertyId == p.Id && l.Source == ListingSource.OneHome && !ended.Contains(l.Availability)))
            .OrderBy(p => p.RelistCheckedAt).ThenBy(p => p.Id)
            .Take(options.MaxRelistSearchesPerRun)
            .ToListAsync(ct);
        if (due.Count == 0) return;

        var relists = new RelistMerger(db);
        foreach (var property in due)
        {
            property.RelistCheckedAt = now;
            var key = AddressKey.Of(property.StreetNumber, property.StreetName);
            var known = await db.SourceListings.Where(l => l.PropertyId == property.Id).Select(l => new { l.SourceKey, l.ListedOn, l.ListPrice, l.LastSeenAt }).ToListAsync(ct);
            var knownKeys = known.Select(k => k.SourceKey).ToHashSet();
            var lastListed = known.Where(k => k.ListedOn is not null).Select(k => k.ListedOn!.Value).DefaultIfEmpty().Max();
            var lastPrice = known.Where(k => k.ListPrice is > 0).OrderByDescending(k => k.LastSeenAt).Select(k => k.ListPrice).FirstOrDefault();

            C.ListingSuggestion? match;
            Observation obs;
            try
            {
                var hits = await client.SearchByAddressAsync($"{property.StreetNumber} {property.StreetName}".Trim(), ct);
                var same = hits.Where(h => AddressKey.Of(h.StreetNumber, h.StreetName) == key
                                           && (string.IsNullOrWhiteSpace(h.City) || string.IsNullOrWhiteSpace(property.City) || string.Equals(h.City.Trim(), property.City.Trim(), StringComparison.OrdinalIgnoreCase))
                                           && h.MlsNumber != property.MlsNumber && !knownKeys.Contains(h.Id) && !knownKeys.Contains(h.MlsNumber)).ToList();
                if (same.Count > 1) { counters.Warnings++; await db.SaveChangesAsync(ct); continue; }       // two other listings here: not for Homey to choose
                match = same.FirstOrDefault();
                if (match is null) { await db.SaveChangesAsync(ct); continue; }
                // Homey already has a home under that number (a favorite, say): the merge step deals with that pair, not this one.
                if (await db.Properties.AnyAsync(p => p.MlsNumber == match.MlsNumber, ct)) { await db.SaveChangesAsync(ct); continue; }
                obs = await ReadDetailAsync(match.Id, ct);
            }
            catch (Exception ex) when (ex is not (C.OneHomeAuthException or C.OneHomeBlockedException or C.OneHomeSchemaException or OperationCanceledException))
            {
                counters.Warnings++;           // one home's search failing must not stop the others, or the run
                await db.SaveChangesAsync(ct);
                continue;
            }

            var detail = obs;
            // It has to be live, for sale (the same house listed to rent is not it listed again, and its price is a monthly rent), not older than the listing it
            // replaces, and at a price of the same order as before (a tenth or a tenfold change is another kind of listing, not a new asking price).
            var plausiblePrice = lastPrice is not { } before || detail.Price is not { } asking || (asking >= before * 0.4m && asking <= before * 2.5m);
            if (EndedStatuses.Contains(detail.Availability) || !detail.IsForSale || !plausiblePrice || (detail.ListedOn is { } listed && lastListed != default && listed < lastListed))
            {
                await db.SaveChangesAsync(ct);
                continue;
            }

            var listing = new SourceListing
            {
                PropertyId = property.Id, Source = ListingSource.OneHome, SourceKey = match.Id, IsFavorite = false, FirstSeenAt = now, LastSeenAt = now, Availability = Availability.Unknown,
            };
            db.SourceListings.Add(listing);
            await db.SaveChangesAsync(ct);
            await ApplyAsync(property, listing, detail, [], now, counters, ct);
            var result = await relists.AttachAsync(property, listing, match.MlsNumber, now, ct);
            counters.Relisted++;
            counters.RelistedHomeIds.Add(result.KeepId);
            counters.ChangedProperties.Add(property.Id);
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task<Observation> ReadDetailAsync(string listingId, CancellationToken ct)
    {
        var d = await client.GetListingDetailAsync(listingId, ct);
        return new Observation(Map(d.Availability), d.ListPrice, d.PreviousListPrice, d.LastChange.ToString(), d.LastChangeAt,
            FromDetail: true, d.TaxAnnualAmount, d.TaxYear, d.HoaFees, d.Photo, d.Location, d.Facts, d.Subdivision, d.ListedOn, d.IsForSale);
    }

    private bool NeedsDetail(SourceListing listing, Observation card, bool isFirst, DateTimeOffset now) =>
        isFirst
        || listing.DetailRefreshedAt is null
        || now - listing.DetailRefreshedAt >= TimeSpan.FromDays(options.DetailRefreshDays)
        || listing.Availability != card.Availability
        || listing.ListPrice != card.Price
        || listing.PreviousListPrice != card.Previous
        || listing.LastChangeAt != card.ChangeAt;

    /// <summary>A home is tracked until the household discards it. A favorite with no decision yet counts as a new candidate.</summary>
    private static bool IsTracked(Stage? stage) => stage is null || !TerminalStages.Contains(stage.Value);

    private async Task<Stage?> StageOfAsync(int propertyId, CancellationToken ct) =>
        await db.HouseholdProperties.Where(h => h.PropertyId == propertyId).Select(h => (Stage?)h.Stage).FirstOrDefaultAsync(ct);

    private static IEnumerable<(ChangeEventKind, string?, string?)> Compare(SourceListing old, Observation obs)
    {
        if (old.Availability != Availability.Unknown && old.Availability != obs.Availability)
            yield return (ChangeEventKind.AvailabilityChange, Snake(old.Availability), Snake(obs.Availability));
        if (old.ListPrice is { } before && obs.Price is { } after && before != after)
            yield return (ChangeEventKind.PriceChange, Money(before), Money(after));
        if (obs.Change == nameof(C.ChangeEvent.BackOnMarket) && obs.ChangeAt is { } at && (old.LastChangeAt is null || at > old.LastChangeAt))
            yield return (ChangeEventKind.BackOnMarket, null, null);
    }

    private async Task ApplyAsync(Property property, SourceListing listing, Observation? obs,
        List<(ChangeEventKind Kind, string? Old, string? New)> events, DateTimeOffset now, Counters counters, CancellationToken ct)
    {
        listing.LastSeenAt = now;
        if (obs?.Photo is { } photo) counters.Photos[property.Id] = photo;
        // Where the home is. Only a real position replaces what we have; a missing one never erases it. Not a change event: a home does not move.
        // How big it is. Each believable value OneHome gives replaces ours (the listing is the source of truth, and a spreadsheet's number may be
        // out of date); a missing or implausible one never erases what we have. Not a change event: a home does not grow.
        if (obs?.Facts is { } facts)
        {
            if (facts.SquareFeet is { } sq && property.SquareFeet != sq) property.SquareFeet = sq;
            if (facts.Beds is { } beds && property.Beds != beds) property.Beds = beds;
            if (facts.Baths is { } baths && property.Baths != baths) property.Baths = baths;
        }
        // Which subdivision it is in and the day it was listed. Same rule: a value replaces ours, a missing one never erases. The list day belongs to
        // the listing (a relist has its own), the subdivision to the home.
        if (!string.IsNullOrWhiteSpace(obs?.Subdivision) && property.Subdivision != obs!.Subdivision) property.Subdivision = obs.Subdivision;
        if (obs?.ListedOn is { } listed && listing.ListedOn != listed) listing.ListedOn = listed;
        if (obs?.Location is { } place && (property.Latitude != place.Latitude || property.Longitude != place.Longitude))
            (property.Latitude, property.Longitude) = (place.Latitude, place.Longitude);
        if (obs is not null)
        {
            listing.Availability = obs.Availability;
            // The day the listing ended (days on market stop here); cleared if it comes back.
            // OneHome's own change time is the best answer (the listing ended when it said so, not the day we noticed); our run day is the fallback.
            if (RelistMerger.IsEnded(obs.Availability))
            {
                var today = DateOnly.FromDateTime(now.UtcDateTime);
                var said = obs.ChangeAt is { } at && at <= now ? DateOnly.FromDateTime(at.UtcDateTime) : (DateOnly?)null;
                var plausible = said is { } d && d <= today && (listing.ListedOn is not { } l || d >= l);
                listing.EndedOn ??= plausible ? said : today;
            }
            else listing.EndedOn = null;
            listing.ListPrice = obs.Price;
            listing.PreviousListPrice = obs.Previous;
            listing.LastChange = obs.Change;
            listing.LastChangeAt = obs.ChangeAt;
            if (obs.FromDetail)
            {
                listing.TaxAnnualAmount = obs.Tax;
                listing.TaxYear = obs.TaxYear;
                listing.DetailRefreshedAt = now;
                await ReplaceOneHomeFeesAsync(property, obs.Fees ?? [], now, counters, ct);
            }
        }

        foreach (var (kind, oldValue, newValue) in events)
        {
            db.ChangeEvents.Add(new ChangeEvent
            {
                PropertyId = property.Id, SourceListingId = listing.Id, Kind = kind, DetectedAt = now, OldValue = oldValue, NewValue = newValue,
            });
            counters.Events++;
            counters.ChangedProperties.Add(property.Id);
        }
        await db.SaveChangesAsync(ct);

        db.ListingSnapshots.Add(new ListingSnapshot
        {
            SourceListingId = listing.Id, CapturedAt = now, Availability = listing.Availability, ListPrice = listing.ListPrice,
            PreviousListPrice = listing.PreviousListPrice, LastChange = listing.LastChange, LastChangeAt = listing.LastChangeAt,
            HoaMonthlyEquivalent = await OneHomeMonthlyHoaAsync(property.Id, ct), TaxAnnualAmount = listing.TaxAnnualAmount,
        });
        counters.Checked++;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Only OneHome-sourced fees are touched. Imported (manual) fees stay as the owner left them.</summary>
    private async Task ReplaceOneHomeFeesAsync(Property property, IReadOnlyList<C.HoaFee> fees, DateTimeOffset now, Counters counters, CancellationToken ct)
    {
        var existing = await db.HoaFees.Where(f => f.PropertyId == property.Id && f.Source == FeeSource.OneHome).ToListAsync(ct);
        var wanted = new Dictionary<string, (decimal Amount, FeeFrequency Frequency)>();
        for (var i = 0; i < fees.Count; i++)
        {
            if (!TryMap(fees[i].Frequency, out var frequency)) { counters.Warnings++; continue; }
            var name = string.IsNullOrWhiteSpace(fees[i].Name) ? $"HOA {i + 1}" : fees[i].Name!.Trim();
            var unique = name;
            for (var n = 2; wanted.ContainsKey(unique); n++) unique = $"{name} ({n})";
            wanted[unique] = (fees[i].Amount, frequency);
        }

        foreach (var row in existing.Where(r => !wanted.ContainsKey(r.Name))) db.HoaFees.Remove(row);
        foreach (var (name, (amount, frequency)) in wanted)
        {
            var row = existing.FirstOrDefault(r => r.Name == name);
            if (row is null)
                db.HoaFees.Add(new HoaFee { PropertyId = property.Id, Name = name, Amount = amount, Frequency = frequency, Source = FeeSource.OneHome, IsMandatory = true, AsOf = now });
            else
                (row.Amount, row.Frequency, row.AsOf) = (amount, frequency, now);
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task<decimal?> OneHomeMonthlyHoaAsync(int propertyId, CancellationToken ct)
    {
        var fees = await db.HoaFees.Where(f => f.PropertyId == propertyId && f.Source == FeeSource.OneHome && f.IsMandatory).ToListAsync(ct);
        return fees.Count == 0 ? null : fees.Sum(MonthlyEquivalent);
    }

    private static decimal MonthlyEquivalent(HoaFee f) => f.Frequency switch
    {
        FeeFrequency.Monthly => f.Amount,
        FeeFrequency.Quarterly => f.Amount / 3m,
        FeeFrequency.Semiannual => f.Amount / 6m,
        FeeFrequency.Annual => f.Amount / 12m,
        _ => 0m,
    };

    private static bool TryMap(C.FeeFrequency f, out FeeFrequency mapped)
    {
        (var ok, mapped) = f switch
        {
            C.FeeFrequency.Monthly => (true, FeeFrequency.Monthly),
            C.FeeFrequency.Quarterly => (true, FeeFrequency.Quarterly),
            C.FeeFrequency.SemiAnnually => (true, FeeFrequency.Semiannual),
            C.FeeFrequency.Annually => (true, FeeFrequency.Annual),
            C.FeeFrequency.OneTime => (true, FeeFrequency.OneTime),
            _ => (false, default),
        };
        return ok;
    }

    private static Availability Map(C.Availability a) => Enum.Parse<Availability>(a.ToString());

    private static string Snake(Availability a) => SnakeEnumConverter<Availability>.ToSnake(a.ToString());

    private static string Money(decimal d) => d.ToString("F2", CultureInfo.InvariantCulture);

    private static async Task<bool> TryLockAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("select pg_try_advisory_lock(@k)", connection);
        cmd.Parameters.AddWithValue("k", AdvisoryLockKey);
        return (bool)(await cmd.ExecuteScalarAsync(ct))!;
    }

    private static async Task UnlockAsync(NpgsqlConnection connection)
    {
        await using var cmd = new NpgsqlCommand("select pg_advisory_unlock(@k)", connection);
        cmd.Parameters.AddWithValue("k", AdvisoryLockKey);
        await cmd.ExecuteScalarAsync();
    }
}
