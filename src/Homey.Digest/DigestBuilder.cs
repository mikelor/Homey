using System.Globalization;
using Homey.Data;

namespace Homey.Digest;

/// <summary>
/// Turns what changed into a short digest. Pure: no database, no clock, no network, so every rule is tested directly.
/// Tiers follow docs/data-model.md 3.4: urgent for the homes that matter most, daily for the rest, weekly for low-ranked price moves.
/// Homes the household discarded never alert.
/// </summary>
public static class DigestBuilder
{
    private static readonly Stage[] Discarded = [Stage.Passed, Stage.TouredDiscarded, Stage.Closed, Stage.Lost];
    private static readonly string[] OffMarket = ["pending", "active_under_contract", "closed", "canceled", "expired", "withdrawn", "deleted", "hold"];

    public static DigestReport Build(DigestInput input)
    {
        var homes = input.Homes.ToDictionary(h => h.PropertyId);
        var entries = new List<DigestEntry>();

        foreach (var group in input.Events.GroupBy(e => e.PropertyId))
        {
            if (!homes.TryGetValue(group.Key, out var home)) continue;
            if (home.Stage is { } stage && Discarded.Contains(stage)) continue;

            var shown = new List<(EventInput Event, DigestTier Tier)>();
            foreach (var e in group.OrderBy(e => e.At).ThenBy(e => e.Id))
            {
                var tier = TierOf(e, home, input.Options);
                if (tier == DigestTier.Weekly && !input.IsWeeklyDay) continue; // held for the weekly day, not lost
                shown.Add((e, tier));
            }
            if (shown.Count == 0) continue;

            entries.Add(new DigestEntry(home, shown.Max(s => s.Tier), shown.Select(s => Describe(s.Event)).ToList(), shown.Select(s => s.Event.Id).ToList()));
        }

        static IReadOnlyList<DigestEntry> Section(List<DigestEntry> all, DigestTier tier) =>
            all.Where(e => e.Tier == tier)
               .OrderBy(e => e.Home.Rank ?? int.MaxValue).ThenBy(e => e.Home.DisplayName, StringComparer.OrdinalIgnoreCase)
               .ToList();

        var urgent = Section(entries, DigestTier.Urgent);
        var daily = Section(entries, DigestTier.Daily);
        var weekly = Section(entries, DigestTier.Weekly);
        var problems = HealthProblems(input);
        var included = entries.SelectMany(e => e.EventIds).Distinct().OrderBy(i => i).ToList();

        return new DigestReport(input.Now, problems, urgent, daily, weekly, input.TrackedCount, input.NewFavoritesWaiting, included,
            Subject(problems.Count > 0, urgent.Count, daily.Count + weekly.Count));
    }

    private static DigestTier TierOf(EventInput e, HomeContext home, DigestOptions o)
    {
        var top = home.Rank is { } r && r <= o.TopN;
        var low = home.Rank is { } rank && rank > o.LowRankFrom;

        switch (e.Kind)
        {
            case ChangeEventKind.BackOnMarket:
                return top ? DigestTier.Urgent : DigestTier.Daily;
            case ChangeEventKind.AvailabilityChange:
                return top && e.NewValue is { } status && OffMarket.Contains(status) ? DigestTier.Urgent : DigestTier.Daily;
            case ChangeEventKind.PriceChange:
                var drop = EventText.TryPrices(e.OldValue, e.NewValue, out var before, out var after) && after < before;
                if (top && drop) return DigestTier.Urgent;
                return low ? DigestTier.Weekly : DigestTier.Daily;
            default:
                return DigestTier.Daily;
        }
    }

    private static string Describe(EventInput e) => EventText.Describe(e.Kind, e.OldValue, e.NewValue);

    private static List<string> HealthProblems(DigestInput input)
    {
        var h = input.Health;
        var problems = new List<string>();
        switch (h.LastStatus)
        {
            case null:
                problems.Add("Homey has never completed a sync with OneHome.");
                break;
            case SyncStatus.NeedsNewLink:
                problems.Add("OneHome rejected the saved link. Ask your agent for a new link and update it; nothing will refresh until then.");
                break;
            case SyncStatus.Blocked:
                problems.Add("OneHome blocked or rate-limited the last sync. Syncing should stay paused until you have checked why.");
                break;
            case SyncStatus.SchemaDrift:
                problems.Add("OneHome changed something Homey relies on, so the last sync could not read it. A fix is needed.");
                break;
            case SyncStatus.Failed:
                problems.Add($"The last sync failed{(string.IsNullOrWhiteSpace(h.LastError) ? "." : ": " + h.LastError)}");
                break;
        }

        if (h.LastStatus is not null)
        {
            var reference = h.LastSucceededAt ?? (h.LastStatus == SyncStatus.Succeeded ? h.LastStartedAt : null);
            if (reference is { } at && input.Now - at > TimeSpan.FromHours(input.Options.StaleSyncHours))
                problems.Add($"No successful sync for {(int)(input.Now - at).TotalHours} hours.");
        }
        problems.AddRange(BackupProblems(input));
        return problems;
    }

    private static IEnumerable<string> BackupProblems(DigestInput input)
    {
        var b = input.Backup;
        if (b is null) yield break;

        if (b.LastSucceededAt is null)
        {
            yield return b.EverAttempted
                ? $"No backup has ever been saved: every attempt has failed{Why(b)}. Until one succeeds, a lost database cannot be recovered."
                : "No backup has ever been saved. Until one is, a lost database cannot be recovered.";
            yield break;
        }

        var age = input.Now - b.LastSucceededAt.Value;
        if (age > TimeSpan.FromHours(input.Options.BackupStaleHours))
            yield return $"The last good backup was {(int)age.TotalHours} hours ago{(b.LastAttemptFailed ? $", and the most recent attempt failed{Why(b)}" : "")}.";
    }

    private static string Why(BackupHealthInput b) => string.IsNullOrWhiteSpace(b.LastError) ? "" : $" ({b.LastError})";

    private static string Subject(bool problems, int urgent, int updates)
    {
        var parts = new List<string>();
        if (problems) parts.Add("needs attention");
        if (urgent > 0) parts.Add($"{urgent} urgent");
        if (updates > 0) parts.Add($"{updates} update{(updates == 1 ? "" : "s")}");
        return parts.Count == 0 ? "Homey: all quiet" : "Homey: " + string.Join(", ", parts);
    }

}
