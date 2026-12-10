namespace Homey.Data;

public enum MemberRole { Buyer, Agent }

/// <summary>Buyer stage: what the household decided. Written only by people, never by sync.</summary>
public enum Stage
{
    NewCandidate, NeedsReview, Passed, WantToTour, TouredCandidate, TouredDiscarded, WantToOffer, Offered, UnderContract, Closed, Lost
}

/// <summary>Spreadsheet scale: Low, Med, High (1, 2, 3).</summary>
public enum RatingValue { Low = 1, Med = 2, High = 3 }

public enum FeeFrequency { Monthly, Quarterly, Semiannual, Annual, OneTime }

public enum FeeSource { OneHome, Zillow, Manual }

public enum ListingSource { OneHome, Zillow, Manual }

/// <summary>Market availability. Written only by sync.</summary>
public enum Availability
{
    Unknown, ComingSoon, Active, ActiveUnderContract, Pending, Hold, Closed, Canceled, Expired, Withdrawn, Deleted
}

public enum ChangeEventKind
{
    NewListing, PriceChange, BackOnMarket, AvailabilityChange, Favorited, Unfavorited, Relisted
}

public enum SyncTrigger { Daily, Manual, Cli }

public enum DigestStatus { Sent, Failed }

public enum BackupStatus { Succeeded, Failed }

/// <summary>Where a tour stands. Requested, Declined, Rescheduled and Confirmed are "open"; Done and Cancelled end it.</summary>
public enum TourStatus { Requested, Confirmed, Declined, Rescheduled, Done, Cancelled }

/// <summary>What the buyers decided after the tour.</summary>
public enum TourOutcome { Undecided, Candidate, Discarded }

public enum SyncStatus { Running, Succeeded, Failed, NeedsNewLink, Blocked, SchemaDrift }

/// <summary>Allowed values for household_property.pass_reasons (text array).</summary>
public static class PassReasons
{
    public const string Price = "price";
    public const string Location = "location";
    public const string Condition = "condition";
    public const string Layout = "layout";
    public const string HoaFees = "hoa_fees";
    public const string OutsideLot = "outside_lot";
    public const string Neighborhood = "neighborhood";
    public const string Other = "other";
    public const string NoLongerAvailable = "no_longer_available";
    /// <summary>Used only by the one-time spreadsheet import, where the reason was never recorded.</summary>
    public const string ImportedUnspecified = "imported_unspecified";

    public static readonly IReadOnlyList<string> All =
    [
        Price, Location, Condition, Layout, HoaFees, OutsideLot, Neighborhood, Other, NoLongerAvailable, ImportedUnspecified,
    ];
}
