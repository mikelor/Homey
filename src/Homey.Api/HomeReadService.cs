using System.Globalization;
using System.Text;
using Homey.Contracts;
using Homey.Data;
using Homey.Digest;
using Homey.Domain;
using Microsoft.EntityFrameworkCore;

namespace Homey.Api;

/// <summary>Builds the read models the web pages show. Reads only; every write is in <see cref="HomeCommandService"/>.</summary>
public sealed class HomeReadService(HomeyDbContext db, TimeProvider clock)
{
    private static readonly Stage[] Active = [Stage.NewCandidate, Stage.NeedsReview, Stage.WantToTour, Stage.TouredCandidate, Stage.WantToOffer, Stage.Offered, Stage.UnderContract];
    private static readonly Stage[] Discarded = [Stage.Passed, Stage.TouredDiscarded];

    private sealed record Bundle(
        List<Property> Properties,
        Dictionary<int, HouseholdProperty> Households,
        Dictionary<int, Assessment> Assessments,
        Dictionary<int, List<Rating>> Ratings,
        List<RatingCategory> Categories,
        Dictionary<int, List<SourceListing>> Listings,
        Dictionary<int, List<HoaFee>> Fees,
        Dictionary<int, List<ChangeEvent>> Events,
        CostAssumptions Assumptions,
        HashSet<int> Photos);

    public async Task<SyncStatusDto> SyncStatusAsync(CancellationToken ct)
    {
        var last = await db.SyncRuns.Where(r => r.Status != SyncStatus.Running).OrderByDescending(r => r.StartedAt).FirstOrDefaultAsync(ct);
        if (last is null) return new SyncStatusDto(null, null, "Homey has not synced with OneHome yet.", 0, true);
        return new SyncStatusDto(Snake(last.Status.ToString()), last.StartedAt, last.Error, last.HomesLinked, last.Status != SyncStatus.Succeeded);
    }

    public async Task<HomeListDto> ListAsync(int memberId, string view, CancellationToken ct, string? sort = null, string? dir = null)
    {
        view = view is "current" or "review" or "tour" or "toured" or "passed" or "all" ? view : "active";
        var b = await LoadAsync(memberId, propertyIds: null, ct);
        var cards = b.Properties.Select(p => Card(p, b, memberId)).ToList();

        cards = view switch
        {
            "review" => cards.Where(c => c.Stage == "needs_review").ToList(),             // "Needs review" only
            "tour" => cards.Where(c => c.Stage == "want_to_tour").ToList(),               // "Want to tour" only
            "toured" => cards.Where(c => c.Stage == "toured_candidate").ToList(),         // "Toured, in the running" only
            // Every live home. Not a chip: the ranking board and the CSV export use it, because the homes at the top of a ranking are
            // usually the ones being toured.
            "current" => cards.Where(c => c.IsNewFavorite || Active.Select(SnakeStage).Contains(c.Stage)).ToList(),
            "passed" => cards.Where(c => c.Stage is "passed" or "toured_discarded").ToList(),
            "all" => cards,
            // The Active chip: live homes that are not already in the Review, Tour or Toured chips.
            _ => cards.Where(c => c.IsNewFavorite || Active.Where(s => s is not (Stage.NeedsReview or Stage.WantToTour or Stage.TouredCandidate)).Select(SnakeStage).Contains(c.Stage)).ToList(),
        };
        var ordered = cards
            .OrderBy(c => c.Rank ?? int.MaxValue).ThenByDescending(c => c.Score ?? -1m).ThenBy(c => c.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var (sortName, sortDir) = HomeSort.Normalize(sort, dir);
        ordered = HomeSort.Apply(ordered, sortName, sortDir);

        var waiting = b.Properties.Count(p => IsNewFavorite(p.Id, b));
        return new HomeListDto(ordered, waiting, b.Assumptions.IsComplete, await SyncStatusAsync(ct), view, sortName, sortDir);
    }

    public async Task<HomeDetailDto?> DetailAsync(int memberId, int propertyId, CancellationToken ct)
    {
        var b = await LoadAsync(memberId, [propertyId], ct);
        var p = b.Properties.FirstOrDefault();
        if (p is null) return null;

        var card = Card(p, b, memberId);
        var stage = StageOf(p.Id, b);
        b.Households.TryGetValue(p.Id, out var household);
        var listing = Listing(p.Id, b);
        var fees = EffectiveFees(p.Id, b);
        var hoaTuples = fees.Select(f => (f.Amount, ToDomain(f.Frequency))).ToList();
        var hoaMonthly = HoaMath.MonthlyTotal(hoaTuples);
        var cost = MonthlyCost.Calculate(listing?.ListPrice, b.Assumptions, listing?.TaxAnnualAmount, p.TaxAnnualOverride, hoaMonthly);

        var links = await db.PropertyLinks.Where(l => l.PropertyId == p.Id).OrderBy(l => l.AddedAt).ThenBy(l => l.Id).ToListAsync(ct);
        var snapshots = listing is null ? [] : await db.ListingSnapshots.Where(s => s.SourceListingId == listing.Id).OrderBy(s => s.CapturedAt).ToListAsync(ct);
        var history = await db.StageHistories.Where(h => h.PropertyId == p.Id).OrderByDescending(h => h.At).ThenByDescending(h => h.Id).Take(20).ToListAsync(ct);
        var events = (b.Events.GetValueOrDefault(p.Id) ?? []).OrderByDescending(e => e.DetectedAt).ThenByDescending(e => e.Id).Take(30).ToList();

        b.Assessments.TryGetValue(p.Id, out var assessment);
        var ratingRows = assessment is null ? [] : b.Ratings.GetValueOrDefault(assessment.Id) ?? [];
        var ratings = b.Categories.Select(c => new RatingDto(c.Id, c.Name, ratingRows.FirstOrDefault(r => r.CategoryId == c.Id) is { } r ? Snake(r.Value.ToString()) : null)).ToList();
        var version = assessment is null ? 0u : db.Entry(assessment).Property<uint>("xmin").CurrentValue;

        return new HomeDetailDto(
            p.Id, card.DisplayName, card.Nickname, card.Address, p.MlsNumber, p.Beds, p.Baths, p.SquareFeet, p.YearBuilt,
            SnakeStage(stage), household?.StageChangedAt, household?.PassReasons ?? [], household?.PassNote, card.IsNewFavorite,
            card.Availability, listing?.ListPrice, listing?.PreviousListPrice, listing?.TaxAnnualAmount ?? p.TaxAnnualOverride,
            fees.Select(f => new HoaFeeDto(f.Name, f.Amount, Snake(f.Frequency.ToString()), Snake(f.Source.ToString()), HoaMath.MonthlyEquivalent(f.Amount, ToDomain(f.Frequency)))).ToList(),
            hoaMonthly, HoaMath.OneTimeTotal(hoaTuples), p.HoaNoneConfirmed,
            cost is null ? null : new MonthlyCostDto(cost.PrincipalAndInterest, cost.Tax, cost.Insurance, cost.Hoa, cost.Pmi, cost.Total, Snake(cost.TaxSource.ToString()), cost.Warnings),
            b.Assumptions.IsComplete,
            PricePoints(snapshots),
            events.Select(e => new ChangeDto(e.DetectedAt, p.Id, card.DisplayName, EventText.Describe(e.Kind, e.OldValue, e.NewValue), Snake(e.Kind.ToString()))).ToList(),
            new AssessmentDto(assessment?.Rank, assessment?.Notes, ratings, card.Score, version),
            b.Categories.Select(c => new RatingCategoryDto(c.Id, c.Name, c.Weight)).ToList(),
            StageRules.From(stage).Select(t => new StageOptionDto(SnakeStage(t.To), t.Label, t.Kind, t.NeedsReasons, t.ReasonChoices, t.Order)).ToList(),
            history.Select(DescribeHistory).ToList(),
            HasPhoto: card.HasPhoto, Latitude: p.Latitude, Longitude: p.Longitude,
            Links: links.Select(l => new ListingLinkDto(l.Site, l.Url)).Where(l => ListingSites.IsAllowed(l.Url)).ToList(),
            HasOneHomeLink: (b.Listings.GetValueOrDefault(p.Id) ?? []).Any(l => l.Source == ListingSource.OneHome && !string.IsNullOrEmpty(l.SourceKey)),
            IsOneHomeFavorite: card.IsFavorite);
    }

    public async Task<ChangeFeedDto> ChangesAsync(int memberId, int searchProfileId, int days, CancellationToken ct)
    {
        days = Math.Clamp(days, 1, 90);
        var since = clock.GetUtcNow() - TimeSpan.FromDays(days);
        // Homes that THIS household has passed, discarded, closed or lost never show as news, so they are left out here, before the 500
        // cap: a noisy sync on passed homes must not push live homes' news out of the feed. Only this household's decisions count: another
        // household passing on a home must not hide it from this one.
        Stage[] leftOut = [Stage.Passed, Stage.TouredDiscarded, Stage.Closed, Stage.Lost];
        var events = await db.ChangeEvents
            .Where(e => e.DetectedAt >= since && !db.HouseholdProperties.Any(h => h.SearchProfileId == searchProfileId && h.PropertyId == e.PropertyId && leftOut.Contains(h.Stage)))
            .OrderByDescending(e => e.DetectedAt).ThenByDescending(e => e.Id).Take(500).ToListAsync(ct);
        var ids = events.Select(e => e.PropertyId).Distinct().ToList();
        var b = await LoadAsync(memberId, ids, ct);
        var mine = await db.HouseholdProperties.Where(h => h.SearchProfileId == searchProfileId && ids.Contains(h.PropertyId)).ToDictionaryAsync(h => h.PropertyId, h => h.Stage, ct);

        var changes = new List<ChangeDto>();
        foreach (var e in events)
        {
            var p = b.Properties.FirstOrDefault(x => x.Id == e.PropertyId);
            if (p is null) continue;
            var stage = mine.GetValueOrDefault(p.Id, Stage.NewCandidate);      // this household's stage, never another's
            if (Discarded.Contains(stage) || stage is Stage.Closed or Stage.Lost) continue; // discarded homes never show as news
            changes.Add(new ChangeDto(e.DetectedAt, p.Id, DisplayName(p, b), EventText.Describe(e.Kind, e.OldValue, e.NewValue), Snake(e.Kind.ToString())));
        }
        return new ChangeFeedDto(changes, await SyncStatusAsync(ct));
    }

    public async Task<CostAssumptionsDto> AssumptionsAsync(CancellationToken ct)
    {
        var a = CostAssumptions.FromJson((await db.SearchProfiles.OrderBy(p => p.Id).FirstOrDefaultAsync(ct))?.CostAssumptionsJson);
        return new CostAssumptionsDto(a.InterestRate, a.TermYears, a.DownPaymentPct, a.PropertyTaxRate, a.InsuranceAnnual, a.PmiAnnualRate);
    }

    /// <summary>The active homes as CSV, for backup and sharing. Cells that start like a formula are neutralized.</summary>
    public async Task<string> ExportCsvAsync(int memberId, CancellationToken ct)
    {
        var list = await ListAsync(memberId, "current", ct);
        var sb = new StringBuilder("Rank,Nickname,Address,MLS #,Stage,Price,HOA per month,Monthly cost,Score,Availability,Notes\r\n");
        var b = await LoadAsync(memberId, null, ct);
        foreach (var c in list.Homes)
        {
            b.Assessments.TryGetValue(c.Id, out var assessment);
            sb.AppendJoin(',',
                Cell(c.Rank?.ToString(CultureInfo.InvariantCulture)), Cell(c.Nickname), Cell(c.Address), Cell(c.MlsNumber), Cell(c.Stage),
                Cell(Num(c.ListPrice)), Cell(Num(c.HoaMonthly)), Cell(Num(c.MonthlyCost)), Cell(Num(c.Score)), Cell(c.Availability), Cell(assessment?.Notes)).Append("\r\n");
        }
        return sb.ToString();
    }

    // ---------- loading ----------

    private async Task<Bundle> LoadAsync(int memberId, IReadOnlyList<int>? propertyIds, CancellationToken ct)
    {
        IQueryable<Property> props = db.Properties;
        if (propertyIds is not null) props = props.Where(p => propertyIds.Contains(p.Id));
        else props = props.Where(p => db.HouseholdProperties.Any(h => h.PropertyId == p.Id) || db.SourceListings.Any(l => l.PropertyId == p.Id && l.Source == ListingSource.OneHome && l.IsFavorite));
        var properties = await props.OrderBy(p => p.Id).ToListAsync(ct);
        var ids = properties.Select(p => p.Id).ToList();

        var households = (await db.HouseholdProperties.Where(h => ids.Contains(h.PropertyId)).ToListAsync(ct)).GroupBy(h => h.PropertyId).ToDictionary(g => g.Key, g => g.First());
        var assessments = (await db.Assessments.Where(a => a.MemberId == memberId && ids.Contains(a.PropertyId)).ToListAsync(ct)).ToDictionary(a => a.PropertyId);
        var assessmentIds = assessments.Values.Select(a => a.Id).ToList();
        var ratings = (await db.Ratings.Where(r => assessmentIds.Contains(r.AssessmentId)).ToListAsync(ct)).GroupBy(r => r.AssessmentId).ToDictionary(g => g.Key, g => g.ToList());
        var profile = await db.SearchProfiles.OrderBy(p => p.Id).FirstOrDefaultAsync(ct);
        var categories = profile is null ? [] : await db.RatingCategories.Where(c => c.SearchProfileId == profile.Id).OrderBy(c => c.SortOrder).ThenBy(c => c.Id).ToListAsync(ct);
        var listings = (await db.SourceListings.Where(l => ids.Contains(l.PropertyId)).ToListAsync(ct)).GroupBy(l => l.PropertyId).ToDictionary(g => g.Key, g => g.ToList());
        var fees = (await db.HoaFees.Where(f => ids.Contains(f.PropertyId)).ToListAsync(ct)).GroupBy(f => f.PropertyId).ToDictionary(g => g.Key, g => g.ToList());
        var recent = clock.GetUtcNow() - TimeSpan.FromDays(120);
        var events = (await db.ChangeEvents.Where(e => ids.Contains(e.PropertyId) && e.DetectedAt >= recent).ToListAsync(ct)).GroupBy(e => e.PropertyId).ToDictionary(g => g.Key, g => g.ToList());

        var photos = (await db.PropertyPhotos.Where(p => ids.Contains(p.PropertyId)).Select(p => p.PropertyId).ToListAsync(ct)).ToHashSet();

        return new Bundle(properties, households, assessments, ratings, categories, listings, fees, events, CostAssumptions.FromJson(profile?.CostAssumptionsJson), photos);
    }

    // ---------- building ----------

    private HomeCardDto Card(Property p, Bundle b, int memberId)
    {
        var listing = Listing(p.Id, b);
        var stage = StageOf(p.Id, b);
        b.Households.TryGetValue(p.Id, out var household);
        var fees = EffectiveFees(p.Id, b);
        var hoaMonthly = fees.Count == 0 ? (decimal?)null : HoaMath.MonthlyTotal(fees.Select(f => (f.Amount, ToDomain(f.Frequency))));
        var cost = MonthlyCost.Calculate(listing?.ListPrice, b.Assumptions, listing?.TaxAnnualAmount, p.TaxAnnualOverride, hoaMonthly ?? 0m);

        b.Assessments.TryGetValue(p.Id, out var assessment);
        var rows = assessment is null ? [] : b.Ratings.GetValueOrDefault(assessment.Id) ?? [];
        var rated = rows.Select(r => (Weight: b.Categories.FirstOrDefault(c => c.Id == r.CategoryId)?.Weight ?? 1m, Value: (int)r.Value)).ToList();
        var score = ScoreCalculator.Score(rated, b.Categories.Count);

        var latest = (b.Events.GetValueOrDefault(p.Id) ?? []).Where(e => e.DetectedAt >= clock.GetUtcNow() - TimeSpan.FromDays(14)).OrderByDescending(e => e.DetectedAt).ThenByDescending(e => e.Id).FirstOrDefault();
        var isNew = IsNewFavorite(p.Id, b);
        var availability = listing is null || listing.Availability == Data.Availability.Unknown ? null : Snake(listing.Availability.ToString());

        return new HomeCardDto(
            p.Id, DisplayName(p, b), string.IsNullOrWhiteSpace(household?.Nickname) ? null : household!.Nickname, AddressOf(p), p.MlsNumber,
            SnakeStage(stage), availability, listing?.ListPrice, listing?.PreviousListPrice, hoaMonthly, cost?.Total, assessment?.Rank, score,
            rated.Count, b.Categories.Count, listings(b, p.Id).Any(l => l.Source == ListingSource.OneHome && l.IsFavorite), isNew,
            latest is null ? null : EventText.Describe(latest.Kind, latest.OldValue, latest.NewValue), latest?.DetectedAt, b.Photos.Contains(p.Id), QuickActions(stage), p.Latitude, p.Longitude,
            HasOneHomeLink: listings(b, p.Id).Any(l => l.Source == ListingSource.OneHome && !string.IsNullOrEmpty(l.SourceKey)),
            Beds: p.Beds, Baths: p.Baths, SquareFeet: p.SquareFeet, Area: HomeSort.AreaOf(p.Subdivision), DaysOnMarket: DaysOnMarket(listing));

        static IEnumerable<SourceListing> listings(Bundle bundle, int id) => bundle.Listings.GetValueOrDefault(id) ?? [];
    }

    /// <summary>
    /// The one-press moves a home's card offers on the list: send to review, want to tour, pass and the ways back. Straight from the stage
    /// rules, so the list can never offer what the home page would refuse. Tour outcomes, lost and reconsidering stay on the home page.
    /// </summary>
    private static List<StageOptionDto> QuickActions(Stage stage) =>
        StageRules.From(stage)
            .Where(t => t.Kind != "reconsider" && (t.To is Stage.NeedsReview or Stage.WantToTour or Stage.Passed or Stage.NewCandidate || (stage == Stage.TouredCandidate && t.To == Stage.TouredDiscarded)))
            .Select(t => new StageOptionDto(SnakeStage(t.To), t.Label, t.Kind, t.NeedsReasons, t.ReasonChoices, t.Order))
            .ToList();

    private static bool IsNewFavorite(int propertyId, Bundle b) =>
        !b.Households.ContainsKey(propertyId)
        && (b.Listings.GetValueOrDefault(propertyId) ?? []).Any(l => l.Source == ListingSource.OneHome && l.IsFavorite);

    private static Stage StageOf(int propertyId, Bundle b) => b.Households.TryGetValue(propertyId, out var h) ? h.Stage : Stage.NewCandidate;

    /// <summary>
    /// Days the listing has been on the market, from the day OneHome says it was listed. A listing that is still live counts up to today; one
    /// that ended (withdrawn, sold, expired, cancelled) stops at the last day it was seen. Null when the list day is not known.
    /// </summary>
    private int? DaysOnMarket(SourceListing? listing)
    {
        if (listing?.ListedOn is not { } listed) return null;
        var live = listing.Availability is Data.Availability.Active or Data.Availability.ComingSoon or Data.Availability.ActiveUnderContract or Data.Availability.Pending or Data.Availability.Hold or Data.Availability.Unknown;
        var end = live ? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime) : DateOnly.FromDateTime(listing.LastSeenAt.UtcDateTime);
        return Math.Max(0, end.DayNumber - listed.DayNumber);
    }

    private static SourceListing? Listing(int propertyId, Bundle b) =>
        (b.Listings.GetValueOrDefault(propertyId) ?? []).OrderByDescending(l => l.Source == ListingSource.OneHome).ThenByDescending(l => l.LastSeenAt).FirstOrDefault();

    /// <summary>The whole fee set from the best source wins: OneHome, then Zillow, then manual (docs/data-model.md 2.7).</summary>
    private static List<HoaFee> EffectiveFees(int propertyId, Bundle b)
    {
        var all = b.Fees.GetValueOrDefault(propertyId) ?? [];
        foreach (var source in new[] { FeeSource.OneHome, FeeSource.Zillow, FeeSource.Manual })
        {
            var set = all.Where(f => f.Source == source && f.IsMandatory).OrderBy(f => f.Name).ToList();
            if (set.Count > 0) return set;
        }
        return [];
    }

    private static string DisplayName(Property p, Bundle b)
    {
        b.Households.TryGetValue(p.Id, out var h);
        return !string.IsNullOrWhiteSpace(h?.Nickname) ? h!.Nickname! : AddressOf(p) ?? p.MlsNumber;
    }

    private static string? AddressOf(Property p)
    {
        var street = $"{p.StreetNumber} {p.StreetName}{(string.IsNullOrWhiteSpace(p.UnitNumber) ? "" : " #" + p.UnitNumber)}".Trim();
        if (street.Length == 0) return null;
        return string.IsNullOrWhiteSpace(p.City) ? street : $"{street}, {p.City}";
    }

    private static IReadOnlyList<PricePointDto> PricePoints(List<ListingSnapshot> snapshots)
    {
        var points = new List<PricePointDto>();
        foreach (var s in snapshots)
        {
            var availability = s.Availability == Data.Availability.Unknown ? null : Snake(s.Availability.ToString());
            if (points.Count > 0 && points[^1].Price == s.ListPrice && points[^1].Availability == availability) continue;
            points.Add(new PricePointDto(s.CapturedAt, s.ListPrice, availability));
        }
        return points;
    }

    private static string DescribeHistory(StageHistory h)
    {
        var from = h.FromStage is null ? "added" : SnakeStage(h.FromStage.Value).Replace('_', ' ');
        var to = SnakeStage(h.ToStage).Replace('_', ' ');
        var reasons = h.Reasons.Count == 0 ? "" : $" ({string.Join(", ", h.Reasons.Select(r => r.Replace('_', ' ')))})";
        var note = string.IsNullOrWhiteSpace(h.Note) ? "" : $": {h.Note}";
        return $"{h.At:yyyy-MM-dd}: {from} to {to}{reasons}{note}";
    }

    internal static HoaFrequency ToDomain(Data.FeeFrequency f) => f switch
    {
        Data.FeeFrequency.Monthly => HoaFrequency.Monthly,
        Data.FeeFrequency.Quarterly => HoaFrequency.Quarterly,
        Data.FeeFrequency.Semiannual => HoaFrequency.Semiannual,
        Data.FeeFrequency.Annual => HoaFrequency.Annual,
        _ => HoaFrequency.OneTime,
    };

    internal static string SnakeStage(Stage s) => Snake(s.ToString());
    internal static string Snake(string pascal) => SnakeEnumConverter<Stage>.ToSnake(pascal);

    private static string? Num(decimal? d) => d?.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Cell(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if ("=+-@\t\r".Contains(value[0])) value = "'" + value; // spreadsheet formula injection
        return value.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }
}
