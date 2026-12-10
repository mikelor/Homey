using Homey.Contracts;
using Homey.Data;
using Homey.Domain;
using Microsoft.EntityFrameworkCore;

namespace Homey.Api;

/// <summary>Everything a person can change from the web pages. Each change is validated, saved, and (for stage) recorded in the history.</summary>
public sealed class HomeCommandService(HomeyDbContext db, TimeProvider clock)
{
    public async Task UpdateAssessmentAsync(Member member, int propertyId, AssessmentUpdateDto dto, CancellationToken ct)
    {
        var profile = await ProfileAsync(member, ct);
        await RequirePropertyAsync(profile, propertyId, ct);
        if (dto.Rank is { } rank && (rank < 1 || rank > 999)) throw new HomeyApiException(400, "Rank must be a whole number from 1 to 999, or blank.");
        var notes = dto.Notes?.Trim();
        if (notes is { Length: > 4000 }) throw new HomeyApiException(400, "Notes can be up to 4,000 characters.");

        var categories = await db.RatingCategories.Where(c => c.SearchProfileId == profile.Id).ToDictionaryAsync(c => c.Id, ct);
        var parsed = new Dictionary<int, RatingValue?>();
        foreach (var (categoryId, text) in dto.Ratings)
        {
            if (!categories.ContainsKey(categoryId)) throw new HomeyApiException(400, "That rating category does not exist.");
            parsed[categoryId] = ParseRating(text);
        }

        await EnsureHouseholdAsync(profile, member, propertyId, ct);
        var assessment = await db.Assessments.Include(a => a.Ratings).FirstOrDefaultAsync(a => a.MemberId == member.Id && a.PropertyId == propertyId, ct);
        var now = clock.GetUtcNow();
        if (assessment is null)
        {
            assessment = new Assessment { MemberId = member.Id, PropertyId = propertyId };
            db.Assessments.Add(assessment);
        }
        else if (dto.Version is { } version)
        {
            db.Entry(assessment).Property<uint>("xmin").OriginalValue = version; // reject if someone saved in between
        }

        assessment.Rank = dto.Rank;
        assessment.Notes = string.IsNullOrWhiteSpace(notes) ? null : notes;
        assessment.UpdatedAt = now;

        foreach (var (categoryId, value) in parsed)
        {
            var existing = assessment.Ratings.FirstOrDefault(r => r.CategoryId == categoryId);
            if (value is null) { if (existing is not null) assessment.Ratings.Remove(existing); continue; }
            if (existing is null) assessment.Ratings.Add(new Rating { CategoryId = categoryId, Value = value.Value, UpdatedAt = now });
            else (existing.Value, existing.UpdatedAt) = (value.Value, now);
        }
        await SaveAsync(ct);
    }

    private static readonly Stage[] RankedStages = [Stage.NewCandidate, Stage.NeedsReview, Stage.WantToTour, Stage.TouredCandidate, Stage.WantToOffer, Stage.Offered, Stage.UnderContract];

    /// <summary>
    /// Saves the buyer's whole ranking at once: the homes listed get rank 1, 2, 3 in that order, and any other active home that had
    /// a rank loses it. Homes the household passed on keep whatever rank they had. All or nothing.
    /// </summary>
    public async Task SaveRankingAsync(Member member, RankingDto dto, CancellationToken ct)
    {
        var profile = await ProfileAsync(member, ct);
        var ids = dto.PropertyIds ?? [];
        if (ids.Count > 500) throw new HomeyApiException(400, "That is too many homes to rank at once.");
        if (ids.Distinct().Count() != ids.Count) throw new HomeyApiException(400, "A home can be in the ranking only once.");

        var active = await db.HouseholdProperties
            .Where(h => h.SearchProfileId == profile.Id && RankedStages.Contains(h.Stage))
            .Select(h => h.PropertyId).ToListAsync(ct);
        var activeSet = active.ToHashSet();
        if (ids.Any(id => !activeSet.Contains(id))) throw new HomeyApiException(400, "One of those homes is not on your active list. Reload the page and try again.");

        var assessments = await db.Assessments.Where(a => a.MemberId == member.Id && activeSet.Contains(a.PropertyId)).ToDictionaryAsync(a => a.PropertyId, ct);
        var now = clock.GetUtcNow();
        for (var i = 0; i < ids.Count; i++)
        {
            if (!assessments.TryGetValue(ids[i], out var assessment))
            {
                assessment = new Assessment { MemberId = member.Id, PropertyId = ids[i] };
                db.Assessments.Add(assessment);
            }
            if (assessment.Rank == i + 1) continue;
            assessment.Rank = i + 1;
            assessment.UpdatedAt = now;
        }
        var listed = ids.ToHashSet();
        foreach (var (propertyId, assessment) in assessments)
        {
            if (listed.Contains(propertyId) || assessment.Rank is null) continue;
            assessment.Rank = null;
            assessment.UpdatedAt = now;
        }
        await SaveAsync(ct);
    }

    /// <summary>
    /// The buyers' answer "yes, the same home" to the relist question. Only a pair Homey itself finds as a possible relist can be merged (never two
    /// homes picked by hand), and the home that holds decisions is the one kept. Returns the home that remains.
    /// </summary>
    public async Task<RelistResultDto> MergeRelistAsync(Member member, int propertyId, int otherId, CancellationToken ct)
    {
        var profile = await ProfileAsync(member, ct);
        await RequirePropertyAsync(profile, propertyId, ct);
        await RequirePropertyAsync(profile, otherId, ct);
        var merger = new Homey.Data.Relists.RelistMerger(db);
        var pair = (await merger.FindAsync(ct)).FirstOrDefault(c => (c.KeepId == propertyId && c.DropId == otherId) || (c.KeepId == otherId && c.DropId == propertyId))
                   ?? throw new HomeyApiException(400, "Homey does not think those two homes are the same one.");
        var done = await merger.MergeAsync(pair.KeepId, pair.DropId, clock.GetUtcNow(), ct)
                   ?? throw new HomeyApiException(400, "Those two homes cannot be merged.");
        return new RelistResultDto(done.KeepId, $"Merged: this home is now MLS {done.NewMls}, and the old listing (MLS {done.OldMls}) is in its history.");
    }

    /// <summary>The answer "no, a different home": remembered, so Homey does not ask again.</summary>
    public async Task DismissRelistAsync(Member member, int propertyId, int otherId, CancellationToken ct)
    {
        var profile = await ProfileAsync(member, ct);
        await RequirePropertyAsync(profile, propertyId, ct);
        await RequirePropertyAsync(profile, otherId, ct);
        await new Homey.Data.Relists.RelistMerger(db).DismissAsync(propertyId, otherId, clock.GetUtcNow(), ct);
    }

    public async Task UpdateNicknameAsync(Member member, int propertyId, NicknameUpdateDto dto, CancellationToken ct)
    {
        var profile = await ProfileAsync(member, ct);
        await RequirePropertyAsync(profile, propertyId, ct);
        var nickname = dto.Nickname?.Trim();
        if (nickname is { Length: > 40 }) throw new HomeyApiException(400, "A nickname can be up to 40 characters.");

        var household = await EnsureHouseholdAsync(profile, member, propertyId, ct);
        household.Nickname = string.IsNullOrWhiteSpace(nickname) ? null : nickname;
        await SaveAsync(ct);
    }

    public async Task ChangeStageAsync(Member member, int propertyId, StageChangeDto dto, CancellationToken ct)
    {
        var profile = await ProfileAsync(member, ct);
        await RequirePropertyAsync(profile, propertyId, ct);
        var to = ParseStage(dto.To);
        var reasons = CleanReasons(dto.Reasons);
        var note = CleanNote(dto.Note);

        var household = await EnsureHouseholdAsync(profile, member, propertyId, ct);
        var buyers = await BuyerCountAsync(profile, ct);
        var problem = StageRules.Validate(household.Stage, to, reasons, buyers);
        if (problem is not null) throw new HomeyApiException(400, problem);

        await ApplyStageAsync(profile, member, household, propertyId, to, reasons, note, clock.GetUtcNow(), ct);
        await SaveAsync(ct);
    }

    /// <summary>
    /// Moves several homes to one stage in one save (the list's "select several"). Each home is checked by the same rules as a single
    /// change; a home that cannot make the move (the page was stale) is skipped and counted, and the rest are moved together.
    /// If none can move, the first reason is returned as an error.
    /// </summary>
    public async Task<BulkStageResultDto> BulkChangeStageAsync(Member member, BulkStageDto dto, CancellationToken ct)
    {
        var profile = await ProfileAsync(member, ct);
        var ids = (dto.Ids ?? []).Where(i => i > 0).Distinct().ToList();
        if (ids.Count == 0) throw new HomeyApiException(400, "Pick at least one home first.");
        if (ids.Count > 100) throw new HomeyApiException(400, "Pick up to 100 homes at a time.");
        var to = ParseStage(dto.To);
        var reasons = CleanReasons(dto.Reasons);
        var note = CleanNote(dto.Note);
        var buyers = await BuyerCountAsync(profile, ct);

        var existing = await VisibleToAsync(profile, ids, ct);   // only this household's homes and OneHome favorites; any other id is skipped
        var households = (await db.HouseholdProperties.Where(h => h.SearchProfileId == profile.Id && ids.Contains(h.PropertyId)).ToListAsync(ct)).ToDictionary(h => h.PropertyId);
        var now = clock.GetUtcNow();
        int changed = 0, skipped = 0;
        string? firstProblem = null;
        foreach (var id in ids)
        {
            if (!existing.Contains(id)) { skipped++; continue; }
            var current = households.TryGetValue(id, out var h) ? h.Stage : Stage.NewCandidate;   // a new favorite with no row yet is a New candidate
            var problem = StageRules.Validate(current, to, reasons, buyers);
            if (problem is not null) { skipped++; firstProblem ??= problem; continue; }

            var household = await EnsureHouseholdAsync(profile, member, id, ct);
            await ApplyStageAsync(profile, member, household, id, to, reasons, note, now, ct);
            changed++;
        }
        if (changed == 0) throw new HomeyApiException(400, firstProblem ?? "None of those homes can be moved there.");

        await SaveAsync(ct);
        var homes = changed == 1 ? "1 home" : $"{changed} homes";
        var message = to switch
        {
            Stage.NeedsReview => $"Sent {homes} to review.",
            Stage.WantToTour => $"Marked {homes} Want to tour.",
            Stage.Passed => $"Passed {homes}.",
            Stage.NewCandidate => $"Sent {homes} back to the inbox.",
            _ => $"Moved {homes}.",
        };
        if (skipped > 0) message += $" {skipped} could not move (they had changed since the page loaded).";
        return new BulkStageResultDto(changed, skipped, message);
    }

    /// <summary>The stage change itself, without saving: the new stage, the history line, and the tour that follows the stage.</summary>
    private async Task ApplyStageAsync(SearchProfile profile, Member member, HouseholdProperty household, int propertyId, Stage to,
        List<string> reasons, string? note, DateTimeOffset now, CancellationToken ct)
    {
        var from = household.Stage;
        household.Stage = to;
        household.StageChangedAt = now;
        if (to is Stage.Passed or Stage.TouredDiscarded)
        {
            household.PassReasons = reasons;
            household.PassNote = note;
        }
        else if (from is Stage.Passed or Stage.TouredDiscarded)
        {
            // Reconsidered: the home is no longer passed, so it no longer carries a pass reason. The reasons stay in the stage history.
            household.PassReasons = [];
            household.PassNote = null;
        }
        db.StageHistories.Add(new StageHistory
        {
            SearchProfileId = profile.Id, PropertyId = propertyId, FromStage = from, ToStage = to, MemberId = member.Id, At = now, Note = note, Reasons = reasons,
        });

        // Tours follow the stage: wanting to tour asks for one; passing on a home, losing it, or sending it back to review cancels any open tour.
        var openTour = await db.Tours.FirstOrDefaultAsync(t => t.SearchProfileId == profile.Id && t.PropertyId == propertyId
            && (t.Status == TourStatus.Requested || t.Status == TourStatus.Confirmed || t.Status == TourStatus.Declined || t.Status == TourStatus.Rescheduled), ct);
        if (to == Stage.WantToTour && openTour is null)
            db.Tours.Add(new Tour { SearchProfileId = profile.Id, PropertyId = propertyId, RequestedByMemberId = member.Id, RequestedAt = now, UpdatedAt = now });
        else if (to is Stage.Passed or Stage.Lost or Stage.NeedsReview && openTour is not null)
            (openTour.Status, openTour.UpdatedAt) = (TourStatus.Cancelled, now);
    }

    private static List<string> CleanReasons(IReadOnlyList<string>? reasons) =>
        (reasons ?? []).Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim()).Distinct().ToList();

    private static string? CleanNote(string? text)
    {
        var note = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        if (note is { Length: > 2000 }) throw new HomeyApiException(400, "A note can be up to 2,000 characters.");
        return note;
    }

    private Task<int> BuyerCountAsync(SearchProfile profile, CancellationToken ct) =>
        db.Members.CountAsync(m => m.SearchProfileId == profile.Id && m.Role == MemberRole.Buyer, ct);

    public async Task SaveAssumptionsAsync(Member member, CostAssumptionsDto dto, CancellationToken ct)
    {
        var profile = await ProfileAsync(member, ct);
        Range(dto.InterestRate, 0m, 0.30m, "Interest rate");
        Range(dto.DownPaymentPct, 0m, 1m, "Down payment");
        Range(dto.PropertyTaxRate, 0m, 0.10m, "Property tax rate");
        Range(dto.InsuranceAnnual, 0m, 100_000m, "Insurance");
        Range(dto.PmiAnnualRate, 0m, 0.05m, "PMI rate");
        if (dto.TermYears is < 5 or > 50) throw new HomeyApiException(400, "The loan term must be between 5 and 50 years.");

        profile.CostAssumptionsJson = CostAssumptions.ToJson(new CostAssumptions
        {
            InterestRate = dto.InterestRate, TermYears = dto.TermYears, DownPaymentPct = dto.DownPaymentPct,
            PropertyTaxRate = dto.PropertyTaxRate, InsuranceAnnual = dto.InsuranceAnnual, PmiAnnualRate = dto.PmiAnnualRate,
        });
        await SaveAsync(ct);
    }

    // ---------- helpers ----------

    private async Task<SearchProfile> ProfileAsync(Member member, CancellationToken ct) =>
        await db.SearchProfiles.FirstOrDefaultAsync(p => p.Id == member.SearchProfileId, ct)
        ?? throw new HomeyApiException(400, "There is no search profile yet. Run the spreadsheet import first.");

    /// <summary>
    /// A home may be changed only if it is on this household's list or is a OneHome favorite (the same homes the list shows), not merely
    /// because it exists in the database. Anything else is reported as not existing.
    /// </summary>
    private async Task RequirePropertyAsync(SearchProfile profile, int propertyId, CancellationToken ct)
    {
        if (!(await VisibleToAsync(profile, [propertyId], ct)).Contains(propertyId)) throw new HomeyApiException(404, "That home does not exist.");
    }

    /// <summary>Which of these homes this household can see and change: a household row for its profile, or a OneHome favorite.</summary>
    private async Task<HashSet<int>> VisibleToAsync(SearchProfile profile, IReadOnlyCollection<int> ids, CancellationToken ct)
    {
        var withHousehold = await db.HouseholdProperties.Where(h => h.SearchProfileId == profile.Id && ids.Contains(h.PropertyId)).Select(h => h.PropertyId).ToListAsync(ct);
        var favorites = await db.SourceListings.Where(l => ids.Contains(l.PropertyId) && l.Source == ListingSource.OneHome && l.IsFavorite).Select(l => l.PropertyId).ToListAsync(ct);
        return [.. withHousehold, .. favorites];
    }

    /// <summary>The first person action on a new favorite creates its household row as a New candidate.</summary>
    private async Task<HouseholdProperty> EnsureHouseholdAsync(SearchProfile profile, Member member, int propertyId, CancellationToken ct)
    {
        var household = await db.HouseholdProperties.FirstOrDefaultAsync(h => h.SearchProfileId == profile.Id && h.PropertyId == propertyId, ct);
        if (household is not null) return household;

        var now = clock.GetUtcNow();
        household = new HouseholdProperty { SearchProfileId = profile.Id, PropertyId = propertyId, Stage = Stage.NewCandidate, StageChangedAt = now };
        db.HouseholdProperties.Add(household);
        db.StageHistories.Add(new StageHistory
        {
            SearchProfileId = profile.Id, PropertyId = propertyId, FromStage = null, ToStage = Stage.NewCandidate, MemberId = member.Id, At = now, Note = "First opened in Homey.",
        });
        return household;
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new HomeyApiException(409, "Someone changed this home since you opened it. Reload the page and try again."); }
    }

    private static RatingValue? ParseRating(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        null or "" => null,
        "low" => RatingValue.Low,
        "med" => RatingValue.Med,
        "high" => RatingValue.High,
        _ => throw new HomeyApiException(400, "A rating must be low, med, high, or blank."),
    };

    private static Stage ParseStage(string text)
    {
        foreach (var name in Enum.GetNames<Stage>())
            if (SnakeEnumConverter<Stage>.ToSnake(name) == text) return Enum.Parse<Stage>(name);
        throw new HomeyApiException(400, "That is not a known stage.");
    }

    private static void Range(decimal? value, decimal min, decimal max, string what)
    {
        if (value is { } v && (v < min || v > max)) throw new HomeyApiException(400, $"{what} is outside the allowed range.");
    }
}
