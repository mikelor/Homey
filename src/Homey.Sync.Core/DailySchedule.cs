namespace Homey.Sync;

public sealed class SyncScheduleOptions
{
    /// <summary>When false the daily service does nothing. The local production modes set this to false so two schedulers can never run.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>Local time of day, "HH:mm".</summary>
    public string DailyAt { get; set; } = "07:00";
    /// <summary>IANA zone id, so 07:00 stays 07:00 across daylight saving.</summary>
    public string TimeZone { get; set; } = "America/Los_Angeles";
    /// <summary>On startup, run at once if the most recent scheduled run was missed (the machine was down, or this is the first start).</summary>
    public bool RunMissedOnStartup { get; set; } = true;
}

/// <summary>Works out when the next (and most recent) daily run is, in a given time zone.</summary>
public sealed class DailySchedule(TimeOnly at, TimeZoneInfo zone)
{
    public static DailySchedule From(SyncScheduleOptions options)
    {
        if (!TimeOnly.TryParseExact(options.DailyAt, "HH:mm", out var at))
            throw new InvalidOperationException($"Sync:DailyAt must look like 07:00, not '{options.DailyAt}'.");
        try { return new DailySchedule(at, TimeZoneInfo.FindSystemTimeZoneById(options.TimeZone)); }
        catch (TimeZoneNotFoundException) { throw new InvalidOperationException($"Sync:TimeZone '{options.TimeZone}' is not a known time zone."); }
    }

    /// <summary>The first scheduled instant strictly after <paramref name="now"/>.</summary>
    public DateTimeOffset NextRun(DateTimeOffset now)
    {
        var today = LocalDate(now);
        var candidate = Instant(today);
        return candidate > now ? candidate : Instant(today.AddDays(1));
    }

    /// <summary>The latest scheduled instant at or before <paramref name="now"/>.</summary>
    public DateTimeOffset MostRecentRun(DateTimeOffset now)
    {
        var today = LocalDate(now);
        var candidate = Instant(today);
        return candidate <= now ? candidate : Instant(today.AddDays(-1));
    }

    private DateTime LocalDate(DateTimeOffset now) => TimeZoneInfo.ConvertTime(now, zone).Date;

    /// <summary>The instant a local date's scheduled time falls at. A time skipped by the clock change runs an hour later.</summary>
    private DateTimeOffset Instant(DateTime date)
    {
        var local = DateTime.SpecifyKind(date.Add(at.ToTimeSpan()), DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local)) local = local.AddHours(1);
        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }
}
