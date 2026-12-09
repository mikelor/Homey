using System.Globalization;

namespace Homey.Web;

/// <summary>Plain-words formatting and time handling for tours. Pure apart from the one setting, <see cref="Zone"/>.</summary>
public static class TourFormat
{
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");
    private static readonly string[] InputFormats = ["yyyy-MM-dd", "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss"];

    /// <summary>The time zone the buyers live in. Tours are stored in UTC and shown and typed in this zone. Set once at start-up (Web:TimeZone).</summary>
    public static TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Utc;

    public static TimeZoneInfo ZoneFrom(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return TimeZoneInfo.Utc;
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { return TimeZoneInfo.Utc; }
    }

    /// <summary>"Sat, Dec 12", in the buyers' zone. Tours are kept by day only; the agent sets the hour with the buyers.</summary>
    public static string When(DateTimeOffset at, TimeZoneInfo? zone = null) => TimeZoneInfo.ConvertTime(at, zone ?? Zone).ToString("ddd, MMM d", Us);

    /// <summary>The calendar day a moment falls on in the buyers' zone (a tour is kept at local noon, so this is the day they picked).</summary>
    public static DateOnly Day(DateTimeOffset at, TimeZoneInfo? zone = null) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone ?? Zone).DateTime);

    /// <summary>"Sat, Dec 12" for a day.</summary>
    public static string DayText(DateOnly day) => day.ToString("ddd, MMM d", Us);

    /// <summary>The value for an HTML date box (yyyy-MM-dd), in the buyers' zone.</summary>
    public static string InputValue(DateTimeOffset? at, TimeZoneInfo? zone = null) =>
        at is null ? "" : TimeZoneInfo.ConvertTime(at.Value, zone ?? Zone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// What a date box sends ("2026-12-12"), read as that day in the buyers' zone and kept at noon so a clock change never moves it to
    /// another day. A date and time ("2026-12-12T10:30") is still understood, but only its day is kept. Null when blank or unreadable.
    /// </summary>
    public static DateTimeOffset? ParseLocal(string? text, TimeZoneInfo? zone = null)
    {
        zone ??= Zone;
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (!DateTime.TryParseExact(text.Trim(), InputFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) return null;
        var local = DateTime.SpecifyKind(parsed.Date.AddHours(12), DateTimeKind.Unspecified);
        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }

    public static string Status(string snake) => snake switch
    {
        "requested" => "Waiting for a date",
        "confirmed" => "Date set",
        "declined" => "Agent could not",
        "rescheduled" => "New time proposed",
        "done" => "Toured",
        "cancelled" => "Cancelled",
        _ => snake.Replace('_', ' '),
    };

    public static string Outcome(string? snake) => snake switch
    {
        "candidate" => "still in the running",
        "discarded" => "not for us",
        "undecided" => "undecided",
        _ => "",
    };
}
