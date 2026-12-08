using Homey.Data;
using Microsoft.EntityFrameworkCore;

namespace Homey.Digest;

public enum DigestOutcome { Sent, NothingToSend, Failed, Disabled, Preview }

public sealed record DigestResult(DigestOutcome Outcome, DigestReport? Report, int? DigestRunId, string? Message);

/// <summary>Reads what changed, builds the digest, delivers it, and only then marks the events as reported.</summary>
public sealed class DigestService(HomeyDbContext db, IEnumerable<IDigestSender> senders, DigestOptions options, TimeProvider clock)
{
    private static readonly Stage[] Discarded = [Stage.Passed, Stage.TouredDiscarded, Stage.Closed, Stage.Lost];

    public async Task<DigestResult> RunAsync(bool preview = false, CancellationToken ct = default)
    {
        if (!options.Enabled) return new DigestResult(DigestOutcome.Disabled, null, null, "The digest is turned off (Digest:Enabled is false).");

        var now = clock.GetUtcNow();
        var report = DigestBuilder.Build(await LoadAsync(now, ct));
        if (report.IsEmpty) return new DigestResult(DigestOutcome.NothingToSend, report, null, null);
        if (preview) return new DigestResult(DigestOutcome.Preview, report, null, null);

        var message = new DigestMessage(report.Subject, DigestRenderer.Text(report), DigestRenderer.Html(report));
        var channels = string.Join(",", options.EffectiveChannels);
        try
        {
            foreach (var name in options.EffectiveChannels)
            {
                var sender = senders.FirstOrDefault(s => s.Channel == name)
                             ?? throw new InvalidOperationException($"Digest channel '{name}' is not available.");
                await sender.SendAsync(message, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var error = $"{ex.GetType().Name}: {ex.Message}";
            db.DigestRuns.Add(new DigestRun
            {
                CreatedAt = now, Channel = channels, Status = DigestStatus.Failed, ItemCount = report.Urgent.Count + report.Daily.Count + report.Weekly.Count,
                UrgentCount = report.Urgent.Count, Error = error[..Math.Min(500, error.Length)],
            });
            await db.SaveChangesAsync(ct);
            return new DigestResult(DigestOutcome.Failed, report, null, error);
        }

        var run = new DigestRun
        {
            CreatedAt = now, Channel = channels, Status = DigestStatus.Sent,
            ItemCount = report.Urgent.Count + report.Daily.Count + report.Weekly.Count, UrgentCount = report.Urgent.Count,
        };
        db.DigestRuns.Add(run);
        await db.SaveChangesAsync(ct);

        var included = report.IncludedEventIds.ToList();
        if (included.Count > 0)
            await db.ChangeEvents.Where(e => included.Contains(e.Id)).ExecuteUpdateAsync(s => s.SetProperty(e => e.DigestRunId, run.Id), ct);
        return new DigestResult(DigestOutcome.Sent, report, run.Id, null);
    }

    private async Task<DigestInput> LoadAsync(DateTimeOffset now, CancellationToken ct)
    {
        var since = now - TimeSpan.FromDays(options.MaxEventAgeDays);
        var events = await db.ChangeEvents
            .Where(e => e.DigestRunId == null && e.DetectedAt >= since && e.DetectedAt <= now)
            .OrderBy(e => e.DetectedAt).ThenBy(e => e.Id).ToListAsync(ct);
        var ids = events.Select(e => e.PropertyId).Distinct().ToList();

        var properties = await db.Properties.Where(p => ids.Contains(p.Id)).ToListAsync(ct);
        var households = (await db.HouseholdProperties.Where(h => ids.Contains(h.PropertyId)).ToListAsync(ct)).GroupBy(h => h.PropertyId).ToDictionary(g => g.Key, g => g.First());
        var ranks = (await db.Assessments.Where(a => ids.Contains(a.PropertyId) && a.Rank != null)
            .GroupBy(a => a.PropertyId).Select(g => new { Id = g.Key, Rank = g.Min(a => a.Rank) }).ToListAsync(ct))
            .ToDictionary(r => r.Id, r => r.Rank);
        var prices = (await db.SourceListings.Where(l => ids.Contains(l.PropertyId) && l.ListPrice != null).ToListAsync(ct))
            .GroupBy(l => l.PropertyId).ToDictionary(g => g.Key, g => g.OrderByDescending(l => l.Source == ListingSource.OneHome).First().ListPrice);

        var homes = properties.Select(p =>
        {
            households.TryGetValue(p.Id, out var household);
            var address = Address(p);
            var nickname = string.IsNullOrWhiteSpace(household?.Nickname) ? null : household!.Nickname!.Trim();
            return new HomeContext(p.Id, p.MlsNumber, nickname ?? address ?? p.MlsNumber, address, household?.Stage, ranks.GetValueOrDefault(p.Id), prices.GetValueOrDefault(p.Id));
        }).ToList();

        var waiting = await db.Properties.CountAsync(p =>
            db.SourceListings.Any(l => l.PropertyId == p.Id && l.Source == ListingSource.OneHome && l.IsFavorite)
            && !db.HouseholdProperties.Any(h => h.PropertyId == p.Id), ct);
        var tracked = await db.HouseholdProperties.CountAsync(h => h.Stage != Stage.Passed && h.Stage != Stage.TouredDiscarded && h.Stage != Stage.Closed && h.Stage != Stage.Lost, ct) + waiting;

        var last = await db.SyncRuns.Where(r => r.Status != SyncStatus.Running).OrderByDescending(r => r.StartedAt).FirstOrDefaultAsync(ct);
        var lastOk = await db.SyncRuns.Where(r => r.Status == SyncStatus.Succeeded).MaxAsync(r => (DateTimeOffset?)r.StartedAt, ct);
        var health = new SyncHealthInput(last?.Status, last?.Error, last?.StartedAt, lastOk);

        var zone = TimeZoneInfo.FindSystemTimeZoneById(options.TimeZone);
        var weekly = TimeZoneInfo.ConvertTime(now, zone).DayOfWeek == options.WeeklyOn;

        BackupHealthInput? backup = null;
        if (options.BackupRequired)
        {
            var lastBackup = await db.BackupRuns.OrderByDescending(r => r.StartedAt).FirstOrDefaultAsync(ct);
            var lastGood = await db.BackupRuns.Where(r => r.Status == BackupStatus.Succeeded).MaxAsync(r => (DateTimeOffset?)r.StartedAt, ct);
            backup = new BackupHealthInput(lastGood, lastBackup?.Status == BackupStatus.Failed, lastBackup?.Status == BackupStatus.Failed ? lastBackup.Error : null, lastBackup is not null);
        }

        return new DigestInput(now, weekly, homes, events.Select(e => new EventInput(e.Id, e.PropertyId, e.Kind, e.OldValue, e.NewValue, e.DetectedAt)).ToList(),
            health, tracked, waiting, options, backup);
    }

    private static string? Address(Property p)
    {
        var street = $"{p.StreetNumber} {p.StreetName}".Trim();
        if (street.Length == 0) return null;
        return string.IsNullOrWhiteSpace(p.City) ? street : $"{street}, {p.City}";
    }
}
