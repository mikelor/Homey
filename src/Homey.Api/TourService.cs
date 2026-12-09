using Homey.Contracts;
using Homey.Data;
using Microsoft.EntityFrameworkCore;

namespace Homey.Api;

/// <summary>
/// Tours from the buyers' side: request one, enter the date the agent gave, cancel, and record how it went. The agent's own view
/// (confirm, decline, propose) is a later step; the fields it will write are already here, and a buyer can enter the date for them.
/// Everything that changes a tour and the home's stage is saved together or not at all.
/// </summary>
public sealed class TourService(HomeyDbContext db, HomeCommandService homes, TimeProvider clock)
{
    private static readonly TourStatus[] OpenStatuses = [TourStatus.Requested, TourStatus.Confirmed, TourStatus.Declined, TourStatus.Rescheduled];

    // ---------- reading ----------

    public async Task<TourListDto> ListAsync(Member member, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var recentSince = now - TimeSpan.FromDays(30);
        var tours = await db.Tours
            .Where(t => t.SearchProfileId == member.SearchProfileId && (OpenStatuses.Contains(t.Status) || t.UpdatedAt >= recentSince))
            .ToListAsync(ct);
        var dtos = await ToDtosAsync(member.SearchProfileId, tours, ct);
        var byId = dtos.ToDictionary(d => d.Id);

        var upcoming = tours.Where(t => t.Status == TourStatus.Confirmed).OrderBy(t => t.ScheduledAt).Select(t => byId[t.Id]).ToList();
        var waiting = tours.Where(t => t.Status is TourStatus.Requested or TourStatus.Declined or TourStatus.Rescheduled).OrderBy(t => t.RequestedAt).Select(t => byId[t.Id]).ToList();
        var recent = tours.Where(t => !t.IsOpen).OrderByDescending(t => t.CompletedAt ?? t.UpdatedAt).Take(20).Select(t => byId[t.Id]).ToList();
        return new TourListDto(upcoming, waiting, recent);
    }

    /// <summary>The open tour for a home, or else the most recent finished one.</summary>
    public async Task<TourDto?> ForHomeAsync(int searchProfileId, int propertyId, CancellationToken ct)
    {
        var tours = await db.Tours.Where(t => t.SearchProfileId == searchProfileId && t.PropertyId == propertyId).ToListAsync(ct);
        var pick = tours.FirstOrDefault(t => t.IsOpen) ?? tours.OrderByDescending(t => t.CompletedAt ?? t.UpdatedAt).FirstOrDefault();
        return pick is null ? null : (await ToDtosAsync(searchProfileId, [pick], ct))[0];
    }

    private async Task<List<TourDto>> ToDtosAsync(int searchProfileId, List<Tour> tours, CancellationToken ct)
    {
        var ids = tours.Select(t => t.PropertyId).Distinct().ToList();
        var properties = await db.Properties.Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var households = await db.HouseholdProperties.Where(h => h.SearchProfileId == searchProfileId && ids.Contains(h.PropertyId)).ToDictionaryAsync(h => h.PropertyId, ct);
        return tours.Select(t =>
        {
            var p = properties[t.PropertyId];
            var address = Address(p);
            var nickname = households.GetValueOrDefault(t.PropertyId)?.Nickname;
            return new TourDto(
                t.Id, t.PropertyId, !string.IsNullOrWhiteSpace(nickname) ? nickname! : address ?? p.MlsNumber, address, Snake(t.Status.ToString()),
                t.PreferredTimes, t.NoteToAgent, t.ScheduledAt, t.AgentNote, t.DeclinedReason,
                t.Outcome is { } o ? Snake(o.ToString()) : null, t.RequestedAt, t.CompletedAt,
                households.TryGetValue(t.PropertyId, out var h) ? Snake(h.Stage.ToString()) : "new_candidate", t.StopOrder);
        }).ToList();
    }

    // ---------- buyer actions ----------

    /// <summary>Ask for a tour (or change the details of the open one). Only for a home the buyers want to tour.</summary>
    public async Task<TourDto> RequestAsync(Member member, int propertyId, TourRequestDto dto, CancellationToken ct)
    {
        var household = await RequireHouseholdAsync(member, propertyId, ct);
        if (household.Stage != Stage.WantToTour) throw new HomeyApiException(400, "Mark the home Want to tour first, then ask for a tour.");
        var preferred = Clean(dto.PreferredTimes, 500, "Preferred times");
        var note = Clean(dto.NoteToAgent, 1000, "The note to the agent");

        var now = clock.GetUtcNow();
        var tour = await OpenTourAsync(member.SearchProfileId, propertyId, ct);
        if (tour is null)
        {
            tour = new Tour { SearchProfileId = member.SearchProfileId, PropertyId = propertyId, RequestedByMemberId = member.Id, RequestedAt = now };
            db.Tours.Add(tour);
        }
        tour.PreferredTimes = preferred;
        tour.NoteToAgent = note;
        if (tour.Status == TourStatus.Declined) (tour.Status, tour.DeclinedReason) = (TourStatus.Requested, null);   // asking again re-opens a declined request
        tour.UpdatedAt = now;
        await SaveAsync(ct);
        return (await ForHomeAsync(member.SearchProfileId, propertyId, ct))!;
    }

    /// <summary>The agent gave a date (by phone, text or email): record it. This confirms the tour.</summary>
    public async Task<TourDto> SetDateAsync(Member member, int tourId, TourDateDto dto, CancellationToken ct)
    {
        var tour = await RequireOpenTourAsync(member, tourId, ct);
        var now = clock.GetUtcNow();
        if (dto.ScheduledAt < now - TimeSpan.FromDays(1) || dto.ScheduledAt > now + TimeSpan.FromDays(366))
            throw new HomeyApiException(400, "Pick a date between yesterday and a year from now.");

        if (tour.ScheduledAt != dto.ScheduledAt.ToUniversalTime()) tour.StopOrder = null;   // a new date means a new day's sheet: arrange it again
        tour.ScheduledAt = dto.ScheduledAt.ToUniversalTime();
        tour.AgentNote = Clean(dto.AgentNote, 1000, "The showing note");
        tour.Status = TourStatus.Confirmed;
        tour.DeclinedReason = null;
        tour.UpdatedAt = now;
        await SaveAsync(ct);
        return (await ForHomeAsync(member.SearchProfileId, tour.PropertyId, ct))!;
    }

    /// <summary>The tours that can be on a tour-day sheet: dated, and confirmed or finished, of any age (the Tours page only shows the last 30 days).</summary>
    public async Task<TourSheetDto> SheetAsync(Member member, CancellationToken ct)
    {
        var tours = await db.Tours
            .Where(t => t.SearchProfileId == member.SearchProfileId && t.ScheduledAt != null && (t.Status == TourStatus.Confirmed || t.Status == TourStatus.Done))
            .OrderByDescending(t => t.ScheduledAt).ThenBy(t => t.Id)
            .Take(SheetLimit)
            .ToListAsync(ct);
        return new TourSheetDto(await ToDtosAsync(member.SearchProfileId, tours, ct));
    }

    /// <summary>Most recent dated tours the sheet will list; far more than a household tours in a year.</summary>
    private const int SheetLimit = 500;

    /// <summary>
    /// Saves the order of one day's stops on the tour-day sheet: the first id becomes stop 1, and so on. All the tours must be this
    /// household's, confirmed or finished, and **on the same day**; an id that is not, or two days mixed, stops the whole change
    /// (nothing is half-saved). Tours of that day that were not in the list (the page was out of date) follow, in their old order,
    /// so the day's numbers are always 1 to n with no repeats. Other days are never touched.
    /// </summary>
    public async Task SaveStopOrderAsync(Member member, TourOrderDto dto, CancellationToken ct)
    {
        var ids = dto.TourIds ?? [];
        if (ids.Count == 0 || ids.Count > 50) throw new HomeyApiException(400, "Put between 1 and 50 stops in order.");
        if (ids.Distinct().Count() != ids.Count) throw new HomeyApiException(400, "A stop can be in the order only once.");

        var sheetStatuses = new[] { TourStatus.Confirmed, TourStatus.Done };
        var asked = await db.Tours
            .Where(t => t.SearchProfileId == member.SearchProfileId && ids.Contains(t.Id) && sheetStatuses.Contains(t.Status) && t.ScheduledAt != null)
            .ToDictionaryAsync(t => t.Id, ct);
        if (asked.Count != ids.Count) throw new HomeyApiException(400, "One of those tours is not on your sheet. Reload the page and try again.");

        // A tour is kept at local noon, so every tour of one day is the same instant and the same calendar date in UTC for any time zone.
        var days = asked.Values.Select(t => DateOnly.FromDateTime(t.ScheduledAt!.Value.UtcDateTime)).Distinct().ToList();
        if (days.Count != 1) throw new HomeyApiException(400, "Those tours are not all on the same day. Reload the page and try again.");
        var day = days[0];
        var dayStart = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

        var others = (await db.Tours
                .Where(t => t.SearchProfileId == member.SearchProfileId && sheetStatuses.Contains(t.Status) && t.ScheduledAt >= dayStart && t.ScheduledAt < dayStart.AddDays(1) && !ids.Contains(t.Id))
                .ToListAsync(ct))
            .OrderBy(t => t.StopOrder ?? int.MaxValue).ThenBy(t => t.Id)
            .ToList();

        var now = clock.GetUtcNow();
        var order = ids.Select(id => asked[id]).Concat(others).ToList();
        for (var i = 0; i < order.Count; i++)
        {
            if (order[i].StopOrder == i + 1) continue;
            order[i].StopOrder = i + 1;
            order[i].UpdatedAt = now;
        }
        await SaveAsync(ct);
    }

    public async Task CancelAsync(Member member, int tourId, CancellationToken ct)
    {
        var tour = await RequireOpenTourAsync(member, tourId, ct);
        tour.Status = TourStatus.Cancelled;
        tour.UpdatedAt = clock.GetUtcNow();
        await SaveAsync(ct);
    }

    /// <summary>
    /// Record how the tour went: the outcome, ratings (only the ones filled in) and a note. A "still in the running" or "not for us"
    /// outcome moves the home out of Want to tour, with the same rules and reasons as any other stage change.
    /// </summary>
    public async Task<TourDto> CompleteAsync(Member member, int tourId, TourCompleteDto dto, CancellationToken ct)
    {
        var tour = await RequireOpenTourAsync(member, tourId, ct);
        var outcome = dto.Outcome?.Trim().ToLowerInvariant() switch
        {
            "candidate" => TourOutcome.Candidate,
            "discarded" => TourOutcome.Discarded,
            "undecided" => TourOutcome.Undecided,
            _ => throw new HomeyApiException(400, "Say how it went: still in the running, not for us, or undecided."),
        };
        var note = Clean(dto.Note, 2000, "The note");
        var household = await RequireHouseholdAsync(member, tour.PropertyId, ct);

        // Validate everything before changing anything.
        var moveTo = household.Stage == Stage.WantToTour
            ? outcome switch { TourOutcome.Candidate => Stage.TouredCandidate, TourOutcome.Discarded => Stage.TouredDiscarded, _ => (Stage?)null }
            : null;
        var reasons = (dto.Reasons ?? []).Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim()).Distinct().ToList();
        if (moveTo is { } to)
        {
            var buyers = await db.Members.CountAsync(m => m.SearchProfileId == member.SearchProfileId && m.Role == MemberRole.Buyer, ct);
            var problem = StageRules.Validate(household.Stage, to, to == Stage.TouredDiscarded ? reasons : [], buyers);
            if (problem is not null) throw new HomeyApiException(400, problem);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow();
        tour.Status = TourStatus.Done;
        tour.Outcome = outcome;
        tour.CompletedAt = now;
        tour.UpdatedAt = now;

        var ratings = (dto.Ratings ?? []).Where(r => !string.IsNullOrWhiteSpace(r.Value)).ToDictionary(r => r.Key, r => (string?)r.Value);
        if (ratings.Count > 0 || note is not null) await SaveRatingsAndNoteAsync(member, tour, ratings, note, now, ct);
        await SaveAsync(ct);

        if (moveTo is { } stage)
            await homes.ChangeStageAsync(member, tour.PropertyId,
                new StageChangeDto(SnakeEnumConverterName(stage), stage == Stage.TouredDiscarded ? reasons : [], note), ct);

        await transaction.CommitAsync(ct);
        return (await ForHomeAsync(member.SearchProfileId, tour.PropertyId, ct))!;
    }

    private async Task SaveRatingsAndNoteAsync(Member member, Tour tour, Dictionary<int, string?> ratings, string? note, DateTimeOffset now, CancellationToken ct)
    {
        var assessment = await db.Assessments.FirstOrDefaultAsync(a => a.MemberId == member.Id && a.PropertyId == tour.PropertyId, ct);
        var notes = assessment?.Notes;
        if (note is not null)
        {
            var line = $"Tour {now:yyyy-MM-dd}: {note}";
            notes = string.IsNullOrWhiteSpace(notes) ? line : notes.TrimEnd() + "\n\n" + line;
            if (notes.Length > 4000) notes = notes[^4000..];
        }
        await homes.UpdateAssessmentAsync(member, tour.PropertyId, new AssessmentUpdateDto(assessment?.Rank, notes, ratings, null), ct);
    }

    // ---------- helpers ----------

    private async Task<Tour?> OpenTourAsync(int searchProfileId, int propertyId, CancellationToken ct) =>
        await db.Tours.FirstOrDefaultAsync(t => t.SearchProfileId == searchProfileId && t.PropertyId == propertyId && OpenStatuses.Contains(t.Status), ct);

    private async Task<Tour> RequireOpenTourAsync(Member member, int tourId, CancellationToken ct)
    {
        var tour = await db.Tours.FirstOrDefaultAsync(t => t.Id == tourId && t.SearchProfileId == member.SearchProfileId, ct)
            ?? throw new HomeyApiException(404, "That tour does not exist.");
        if (!tour.IsOpen) throw new HomeyApiException(400, "That tour is already finished or cancelled.");
        return tour;
    }

    private async Task<HouseholdProperty> RequireHouseholdAsync(Member member, int propertyId, CancellationToken ct) =>
        await db.HouseholdProperties.FirstOrDefaultAsync(h => h.SearchProfileId == member.SearchProfileId && h.PropertyId == propertyId, ct)
        ?? throw new HomeyApiException(404, "That home is not on your list.");

    private async Task SaveAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { throw new HomeyApiException(409, "That tour changed while you were editing it. Reload the page and try again."); }
    }

    private static string? Clean(string? text, int max, string what)
    {
        var t = text?.Trim();
        if (string.IsNullOrEmpty(t)) return null;
        if (t.Length > max) throw new HomeyApiException(400, $"{what} can be up to {max:N0} characters.");
        return t;
    }

    private static string SnakeEnumConverterName(Stage stage) => SnakeEnumConverter<Stage>.ToSnake(stage.ToString());
    private static string Snake(string pascal) => SnakeEnumConverter<TourStatus>.ToSnake(pascal);

    private static string? Address(Property p)
    {
        var street = $"{p.StreetNumber} {p.StreetName}{(string.IsNullOrWhiteSpace(p.UnitNumber) ? "" : " #" + p.UnitNumber)}".Trim();
        if (street.Length == 0) return null;
        return string.IsNullOrWhiteSpace(p.City) ? street : $"{street}, {p.City}";
    }
}
