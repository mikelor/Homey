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
                var drop = TryPrices(e, out var before, out var after) && after < before;
                if (top && drop) return DigestTier.Urgent;
                return low ? DigestTier.Weekly : DigestTier.Daily;
            default:
                return DigestTier.Daily;
        }
    }

    private static string Describe(EventInput e)
    {
        switch (e.Kind)
        {
            case ChangeEventKind.PriceChange when TryPrices(e, out var before, out var after):
                var change = after - before;
                var pct = before == 0 ? 0 : change / before * 100m;
                var sign = change < 0 ? "-" : "+";
                return $"Price {(change < 0 ? "dropped" : "rose")} from {Money(before)} to {Money(after)} " +
                       $"({sign}{Money(Math.Abs(change))}, {sign}{Math.Abs(pct).ToString("0.0", CultureInfo.InvariantCulture)}%)";
            case ChangeEventKind.PriceChange:
                return "Price changed";
            case ChangeEventKind.AvailabilityChange:
                return e.NewValue switch
                {
                    "pending" => "Now pending",
                    "active_under_contract" => "Now under contract",
                    "closed" => "Sold (closed)",
                    "canceled" => "Listing canceled",
                    "expired" => "Listing expired",
                    "withdrawn" => "Listing withdrawn",
                    "deleted" => "Listing removed",
                    "hold" => "On hold",
                    "active" => "Active again",
                    "coming_soon" => "Coming soon",
                    _ => $"Status changed to {e.NewValue}",
                };
            case ChangeEventKind.BackOnMarket: return "Back on the market";
            case ChangeEventKind.Favorited: return "New favorite on OneHome";
            case ChangeEventKind.Unfavorited: return "No longer a OneHome favorite";
            case ChangeEventKind.NewListing: return "New listing";
            default: return e.Kind.ToString();
        }
    }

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
        return problems;
    }

    private static string Subject(bool problems, int urgent, int updates)
    {
        var parts = new List<string>();
        if (problems) parts.Add("needs attention");
        if (urgent > 0) parts.Add($"{urgent} urgent");
        if (updates > 0) parts.Add($"{updates} update{(updates == 1 ? "" : "s")}");
        return parts.Count == 0 ? "Homey: all quiet" : "Homey: " + string.Join(", ", parts);
    }

    private static bool TryPrices(EventInput e, out decimal before, out decimal after)
    {
        before = after = 0;
        return decimal.TryParse(e.OldValue, NumberStyles.Number, CultureInfo.InvariantCulture, out before)
            && decimal.TryParse(e.NewValue, NumberStyles.Number, CultureInfo.InvariantCulture, out after);
    }

    private static string Money(decimal d) => "$" + decimal.Round(d, 0).ToString("N0", CultureInfo.InvariantCulture);
}
