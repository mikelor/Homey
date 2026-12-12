namespace Homey.Data;

// Ownership (see docs/data-model.md section 1):
//   Sync and import write: Property, SourceListing, ListingSnapshot, ChangeEvent, HoaFee.
//   People write: Member, Assessment, Rating, HouseholdProperty (stage), StageHistory.
//   The one-time spreadsheet import also writes the people tables, once.

public class SearchProfile
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Interest rate, down payment, tax rate and so on. Owner-supplied; never defaulted to a real-looking number.</summary>
    public string? CostAssumptionsJson { get; set; }
    public List<Member> Members { get; set; } = [];
    public List<RatingCategory> RatingCategories { get; set; } = [];
}

public class Member
{
    public int Id { get; set; }
    public int SearchProfileId { get; set; }
    public string DisplayName { get; set; } = "";
    public MemberRole Role { get; set; }
    /// <summary>
    /// The Google account allowed to sign in as this member. Stored lower-case. A person with no email cannot sign in,
    /// so this column is the allow-list. Never written by sync or import.
    /// </summary>
    public string? Email { get; set; }
}

public class RatingCategory
{
    public int Id { get; set; }
    public int SearchProfileId { get; set; }
    public string Name { get; set; } = "";
    public decimal Weight { get; set; } = 1m;
    public int SortOrder { get; set; }
}

public class Property
{
    public int Id { get; set; }
    /// <summary>The cross-source key (and the join key to the spreadsheet).</summary>
    public string MlsNumber { get; set; } = "";
    public string? StreetNumber { get; set; }
    public string? StreetName { get; set; }
    public string? UnitNumber { get; set; }
    public string? City { get; set; }
    public string? State { get; set; }
    public string? PostalCode { get; set; }
    public decimal? Beds { get; set; }
    public decimal? Baths { get; set; }
    public int? SquareFeet { get; set; }
    public int? YearBuilt { get; set; }
    public decimal? TaxAnnualOverride { get; set; }
    public decimal? InsuranceAnnualOverride { get; set; }
    /// <summary>True once someone or a source confirmed the home has no HOA, so unknown differs from none.</summary>
    public bool HoaNoneConfirmed { get; set; }
    /// <summary>When sync last tried to find this home on OneHome by address (so a miss is not retried every day).</summary>
    public DateTimeOffset? OneHomeLinkCheckedAt { get; set; }
    /// <summary>When sync last searched OneHome for a new listing of this home after its listing ended (a relist nobody favorited), so a miss is not retried every day.</summary>
    public DateTimeOffset? RelistCheckedAt { get; set; }
    /// <summary>Where the home is (from OneHome, set by sync). Null until a sync has seen it. Used by the map and the map links.</summary>
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    /// <summary>The subdivision OneHome puts the home in (for grouping the list by area). Set by sync.</summary>
    public string? Subdivision { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public List<HoaFee> HoaFees { get; set; } = [];
}

public class HoaFee
{
    public int Id { get; set; }
    public int PropertyId { get; set; }
    public string Name { get; set; } = "";
    public decimal Amount { get; set; }
    public FeeFrequency Frequency { get; set; }
    public FeeSource Source { get; set; }
    public bool IsMandatory { get; set; } = true;
    public DateTimeOffset? AsOf { get; set; }
    public string? Note { get; set; }
}

public class HouseholdProperty
{
    public int Id { get; set; }
    public int SearchProfileId { get; set; }
    public int PropertyId { get; set; }
    /// <summary>Short recall phrase the buyers give a home (the spreadsheet Name column). Shared by the household.</summary>
    public string? Nickname { get; set; }
    public Stage Stage { get; set; } = Stage.NewCandidate;
    public DateTimeOffset StageChangedAt { get; set; }
    public List<string> PassReasons { get; set; } = [];
    public string? PassNote { get; set; }
    public Property Property { get; set; } = null!;
}

public class StageHistory
{
    public int Id { get; set; }
    public int SearchProfileId { get; set; }
    public int PropertyId { get; set; }
    public Stage? FromStage { get; set; }
    public Stage ToStage { get; set; }
    public int? MemberId { get; set; }
    public DateTimeOffset At { get; set; }
    public string? Note { get; set; }
    public List<string> Reasons { get; set; } = [];
    public int? ConfirmedByMemberId { get; set; }
}

public class Assessment
{
    public int Id { get; set; }
    public int MemberId { get; set; }
    public int PropertyId { get; set; }
    public string? Notes { get; set; }
    public int? Rank { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public List<Rating> Ratings { get; set; } = [];
}

public class Rating
{
    public int AssessmentId { get; set; }
    public int CategoryId { get; set; }
    public RatingValue Value { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// The first photo of a home, kept as a copy (OneHome's medium size, about 200 KB) so it survives expired links and a delisted home.
/// One row per home; shown only to signed-in buyers and never republished. Set only by sync.
/// </summary>
public class PropertyPhoto
{
    public int PropertyId { get; set; }
    /// <summary>OneHome's own id for this photo. A new key means the listing changed its first photo, so the copy is replaced.</summary>
    public string MediaKey { get; set; } = "";
    public string ContentType { get; set; } = "image/jpeg";
    public byte[] Bytes { get; set; } = [];
    public DateTimeOffset FetchedAt { get; set; }
}

/// <summary>A link to the home on a listing site (Zillow, Redfin, Realtor.com) that a buyer pasted. Kept as text, never fetched.</summary>
public class PropertyLink
{
    public int Id { get; set; }
    public int PropertyId { get; set; }
    /// <summary>Zillow, Redfin or Realtor.com.</summary>
    public string Site { get; set; } = "";
    public string Url { get; set; } = "";
    public DateTimeOffset AddedAt { get; set; }
}

public class SourceListing
{
    public int Id { get; set; }
    public int PropertyId { get; set; }
    public ListingSource Source { get; set; }
    /// <summary>The source's own id for the listing (OneHome listing detail id).</summary>
    public string SourceKey { get; set; } = "";
    public string? Url { get; set; }
    public bool IsFavorite { get; set; }
    public DateTimeOffset FirstSeenAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
    /// <summary>When sync last read the full detail (HOA, tax) for this listing.</summary>
    public DateTimeOffset? DetailRefreshedAt { get; set; }
    public Availability Availability { get; set; }
    public decimal? ListPrice { get; set; }
    public decimal? PreviousListPrice { get; set; }
    public string? LastChange { get; set; }
    public DateTimeOffset? LastChangeAt { get; set; }
    public decimal? TaxAnnualAmount { get; set; }
    public int? TaxYear { get; set; }
    /// <summary>The day this listing went on the market, as OneHome reports it (days on market are counted from here). Set by sync.</summary>
    public DateOnly? ListedOn { get; set; }
    /// <summary>The day sync first saw this listing withdrawn, sold, expired or cancelled (null while it is live). Days on market stop counting here.</summary>
    public DateOnly? EndedOn { get; set; }
}

/// <summary>"These two homes are not the same home": a buyer answered the relist question, so it is not asked again. The pair is stored low id first.</summary>
public class RelistDismissal
{
    public int Id { get; set; }
    public int LowPropertyId { get; set; }
    public int HighPropertyId { get; set; }
    public DateTimeOffset At { get; set; }
}

public class ListingSnapshot
{
    public long Id { get; set; }
    public int SourceListingId { get; set; }
    public DateTimeOffset CapturedAt { get; set; }
    public Availability Availability { get; set; }
    public decimal? ListPrice { get; set; }
    public decimal? PreviousListPrice { get; set; }
    public string? LastChange { get; set; }
    public DateTimeOffset? LastChangeAt { get; set; }
    public decimal? HoaMonthlyEquivalent { get; set; }
    public decimal? TaxAnnualAmount { get; set; }
}

public class ChangeEvent
{
    public long Id { get; set; }
    public int PropertyId { get; set; }
    public int? SourceListingId { get; set; }
    public ChangeEventKind Kind { get; set; }
    public DateTimeOffset DetectedAt { get; set; }
    public string? OldValue { get; set; }
    public string? NewValue { get; set; }
    /// <summary>The digest that reported this event. Null means not yet reported (or deliberately held for the weekly summary).</summary>
    public int? DigestRunId { get; set; }
}

/// <summary>One sync attempt: how it started, what it did, and how it ended.</summary>
public class SyncRun
{
    public int Id { get; set; }
    public SyncTrigger Trigger { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public SyncStatus Status { get; set; }
    public int HomesChecked { get; set; }
    public int HomesChanged { get; set; }
    /// <summary>Homes newly linked to OneHome by address search in this run.</summary>
    public int HomesLinked { get; set; }
    public int EventsWritten { get; set; }
    public int Warnings { get; set; }
    /// <summary>A short, safe message. Never contains tokens or links.</summary>
    public string? Error { get; set; }
}

/// <summary>One digest that was delivered (or failed to be). Events it included point back here.</summary>
public class DigestRun
{
    public int Id { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>Where it went: file, email.</summary>
    public string Channel { get; set; } = "";
    public DigestStatus Status { get; set; }
    public int ItemCount { get; set; }
    public int UrgentCount { get; set; }
    public string? Error { get; set; }
}

/// <summary>One attempt to save an encrypted copy of the database somewhere safe. The digest warns when these stop succeeding.</summary>
/// <summary>
/// A visit to a home. At most one is open per household and home. Buyers request it and record the outcome; the agent role (R2, later)
/// may write only the agent fields: ScheduledAt, AgentNote, DeclinedReason and the status moves among requested, confirmed,
/// declined and rescheduled. Until the agent has a view, a buyer can enter the date the agent gave them.
/// </summary>
public class Tour
{
    public int Id { get; set; }
    public int SearchProfileId { get; set; }
    public int PropertyId { get; set; }
    public TourStatus Status { get; set; } = TourStatus.Requested;
    public int? RequestedByMemberId { get; set; }
    public DateTimeOffset RequestedAt { get; set; }
    /// <summary>Free text from the buyers ("weekday evenings, Saturday morning").</summary>
    public string? PreferredTimes { get; set; }
    /// <summary>The only free text written for the agent to read.</summary>
    public string? NoteToAgent { get; set; }
    public DateTimeOffset? ScheduledAt { get; set; }
    /// <summary>Written by the agent (or the buyer, for them): lockbox, showing window, "call first".</summary>
    public string? AgentNote { get; set; }
    public string? DeclinedReason { get; set; }
    /// <summary>The agent who confirmed it, when the agent confirmed in Homey. Null when a buyer entered the date.</summary>
    public int? ConfirmedByMemberId { get; set; }
    public TourOutcome? Outcome { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    /// <summary>
    /// Where this stop comes in the tour-day sheet for its date (1, 2, 3...), set when the buyers move it with the arrows. Null means
    /// "not arranged yet": the sheet puts it where the shortest drive says. Cleared when the tour's date changes.
    /// </summary>
    public int? StopOrder { get; set; }

    public bool IsOpen => Status is TourStatus.Requested or TourStatus.Confirmed or TourStatus.Declined or TourStatus.Rescheduled;
}

public class BackupRun
{
    public int Id { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public BackupStatus Status { get; set; }
    /// <summary>The file name that was stored (it carries the date).</summary>
    public string? Name { get; set; }
    public long Bytes { get; set; }
    public int Pruned { get; set; }
    /// <summary>A short, safe message. Never contains the passphrase or a token.</summary>
    public string? Error { get; set; }
}

