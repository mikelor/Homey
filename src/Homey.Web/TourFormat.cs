using System.Globalization;

namespace Homey.Web;

/// <summary>Plain-words formatting and time handling for tours. Pure apart from the one setting, <see cref="Zone"/>.</summary>
public static class TourFormat
{
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");
    private static readonly string[] InputFormats = ["yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss"];

    /// <summary>The time zone the buyers live in. Tours are stored in UTC and shown and typed in this zone. Set once at start-up (Web:TimeZone).</summary>
    public static TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Utc;

    public static TimeZoneInfo ZoneFrom(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return TimeZoneInfo.Utc;
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { return TimeZoneInfo.Utc; }
    }

    /// <summary>"Sat, Dec 12 at 10:30 AM", in the buyers' zone.</summary>
    public static string When(DateTimeOffset at, TimeZoneInfo? zone = null) => TimeZoneInfo.ConvertTime(at, zone ?? Zone).ToString("ddd, MMM d 'at' h:mm tt", Us);

    /// <summary>The value for an HTML datetime-local box, in the buyers' zone.</summary>
    public static string InputValue(DateTimeOffset? at, TimeZoneInfo? zone = null) =>
        at is null ? "" : TimeZoneInfo.ConvertTime(at.Value, zone ?? Zone).ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture);

    /// <summary>What a datetime-local box sends ("2026-12-12T10:30"), read as a time in the buyers' zone. Null when blank, unreadable, or a time that does not exist (the spring clock change).</summary>
    public static DateTimeOffset? ParseLocal(string? text, TimeZoneInfo? zone = null)
    {
        zone ??= Zone;
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (!DateTime.TryParseExact(text.Trim(), InputFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)) return null;
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local)) return null;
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
