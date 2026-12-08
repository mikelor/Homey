using Homey.Data;

namespace Homey.Digest;

public enum DigestTier { Weekly, Daily, Urgent }

public sealed class DigestOptions
{
    public bool Enabled { get; set; } = true;
    /// <summary>Homes ranked 1 to this number get urgent alerts for the events that matter.</summary>
    public int TopN { get; set; } = 5;
    /// <summary>Homes ranked below this number only have price changes reported in the weekly summary.</summary>
    public int LowRankFrom { get; set; } = 15;
    public DayOfWeek WeeklyOn { get; set; } = DayOfWeek.Monday;
    public string TimeZone { get; set; } = "America/Los_Angeles";
    /// <summary>
    /// Where to deliver: "file", "email", or both. Empty means file. The default is deliberately empty: the configuration binder
    /// appends to a list's default instead of replacing it, so a default of ["file"] would become ["file", "file"].
    /// </summary>
    public List<string> Channels { get; set; } = [];

    /// <summary>The channels to use: trimmed, lower-case, no duplicates, and "file" when none are set.</summary>
    public IReadOnlyList<string> EffectiveChannels =>
        (Channels.Count == 0 ? ["file"] : Channels).Select(c => c.Trim().ToLowerInvariant()).Where(c => c.Length > 0).Distinct().ToList();
    /// <summary>Folder for the file channel.</summary>
    public string OutputFolder { get; set; } = "digests";
    public SmtpOptions Smtp { get; set; } = new();
    /// <summary>A sync that has not succeeded for this many hours is reported in the digest.</summary>
    public int StaleSyncHours { get; set; } = 36;
    /// <summary>
    /// True in production. When set, the digest warns if no backup has been saved recently, so a missing or broken backup can never
    /// go unnoticed. Left false on a development machine, where there is nothing to lose.
    /// </summary>
    public bool BackupRequired { get; set; }
    public int BackupStaleHours { get; set; } = 36;
    /// <summary>Events older than this are never reported, so reconsidering a home does not replay old news.</summary>
    public int MaxEventAgeDays { get; set; } = 14;
}

public sealed class SmtpOptions
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;
    public bool UseSsl { get; set; } = true;
    public string? User { get; set; }
    /// <summary>A credential: user secrets, an environment variable or a Fly secret. Never appsettings.json.</summary>
    public string? Password { get; set; }
    public string From { get; set; } = "";
    public string To { get; set; } = "";

    /// <summary>
    /// The configuration keys still needed before an email can be sent. Names only, never values, so it is safe to print.
    /// A server that needs no login (no User) needs no password.
    /// </summary>
    public IReadOnlyList<string> MissingSettings()
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(Host)) missing.Add("Digest:Smtp:Host");
        if (string.IsNullOrWhiteSpace(From)) missing.Add("Digest:Smtp:From");
        if (string.IsNullOrWhiteSpace(To)) missing.Add("Digest:Smtp:To");
        if (!string.IsNullOrWhiteSpace(User) && string.IsNullOrWhiteSpace(Password)) missing.Add("Digest:Smtp:Password");
        return missing;
    }

    /// <summary>"mike@example.com" becomes "m***@example.com" for screens and logs.</summary>
    public static string Mask(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return "***";
        var at = address.IndexOf('@');
        return at < 1 ? "***" : address[0] + "***" + address[at..];
    }
}

/// <summary>A tracked home as the digest needs to describe it.</summary>
public sealed record HomeContext(
    int PropertyId, string MlsNumber, string DisplayName, string? Address, Stage? Stage, int? Rank, decimal? CurrentPrice);

public sealed record EventInput(
    long Id, int PropertyId, ChangeEventKind Kind, string? OldValue, string? NewValue, DateTimeOffset At);

public sealed record SyncHealthInput(SyncStatus? LastStatus, string? LastError, DateTimeOffset? LastStartedAt, DateTimeOffset? LastSucceededAt = null)
{
    /// <summary>A healthy history: the last run succeeded at <paramref name="at"/>.</summary>
    public static SyncHealthInput Ok(DateTimeOffset at) => new(SyncStatus.Succeeded, null, at, at);
}

/// <summary>How the backups are doing. Null when backups are not required, so a development machine is never nagged.</summary>
public sealed record BackupHealthInput(DateTimeOffset? LastSucceededAt, bool LastAttemptFailed, string? LastError, bool EverAttempted);

public sealed record DigestInput(
    DateTimeOffset Now,
    bool IsWeeklyDay,
    IReadOnlyList<HomeContext> Homes,
    IReadOnlyList<EventInput> Events,
    SyncHealthInput Health,
    int TrackedCount,
    int NewFavoritesWaiting,
    DigestOptions Options,
    BackupHealthInput? Backup = null);

public sealed record DigestEntry(HomeContext Home, DigestTier Tier, IReadOnlyList<string> Lines, IReadOnlyList<long> EventIds);

public sealed record DigestReport(
    DateTimeOffset GeneratedAt,
    IReadOnlyList<string> HealthProblems,
    IReadOnlyList<DigestEntry> Urgent,
    IReadOnlyList<DigestEntry> Daily,
    IReadOnlyList<DigestEntry> Weekly,
    int TrackedCount,
    int NewFavoritesWaiting,
    IReadOnlyList<long> IncludedEventIds,
    string Subject)
{
    /// <summary>Nothing to say: no changes and nothing wrong. An empty digest is never sent.</summary>
    public bool IsEmpty => HealthProblems.Count == 0 && Urgent.Count == 0 && Daily.Count == 0 && Weekly.Count == 0;
    public int UrgentCount => Urgent.Count;
    public int UpdateCount => Daily.Count + Weekly.Count;
}
