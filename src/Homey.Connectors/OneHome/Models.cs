namespace Homey.Connectors.OneHome;

/// <summary>What the market says about a listing. Set only by sync, never by a person.</summary>
public enum Availability
{
    Unknown, ComingSoon, Active, ActiveUnderContract, Pending, Hold, Closed, Canceled, Expired, Withdrawn, Deleted
}

/// <summary>The latest change event OneHome reports (MajorChangeType). Events, not states.</summary>
public enum ChangeEvent
{
    Unknown, NewListing, PriceChange, BackOnMarket, ComingSoon, Active, ActiveUnderContract, Pending, Hold, Closed, Canceled, Expired, Withdrawn, Deleted
}

public enum FeeFrequency { Unknown, Monthly, Quarterly, SemiAnnually, Annually, OneTime }

public sealed record HoaFee(string? Name, decimal Amount, FeeFrequency Frequency)
{
    /// <summary>Recurring fees converted to a monthly amount. One-time and unknown fees contribute 0.</summary>
    public decimal MonthlyEquivalent => Frequency switch
    {
        FeeFrequency.Monthly => Amount,
        FeeFrequency.Quarterly => Amount / 3m,
        FeeFrequency.SemiAnnually => Amount / 6m,
        FeeFrequency.Annually => Amount / 12m,
        _ => 0m,
    };
}

public sealed record ListingSnapshot(
    string Id,
    string MlsNumber,
    Availability Availability,
    ChangeEvent LastChange,
    DateTimeOffset? LastChangeAt,
    decimal? ListPrice,
    decimal? PreviousListPrice,
    string? StreetNumber,
    string? StreetName,
    string? City,
    ListingPhoto? Photo = null,
    GeoPoint? Location = null,
    HomeFacts? Facts = null,
    string? Subdivision = null,
    DateOnly? ListedOn = null);

/// <summary>
/// How big a home is: bedrooms, bathrooms (a half bath counts as 0.5) and living area in square feet. Each part is kept only if it is a
/// believable number, so a typo at the source (0 sq ft, 900 bedrooms) is dropped instead of shown; there is no record at all when
/// nothing usable is given.
/// </summary>
public sealed record HomeFacts(decimal? Beds, decimal? Baths, int? SquareFeet)
{
    public static HomeFacts? TryCreate(double? beds, double? baths, double? squareFeet)
    {
        decimal? b = beds is { } bd && double.IsFinite(bd) && bd is >= 0 and <= 30 && bd == Math.Floor(bd) ? (decimal)bd : null;
        decimal? ba = baths is { } bh && double.IsFinite(bh) && bh is > 0 and <= 30 && bh * 2 == Math.Floor(bh * 2) ? (decimal)bh : null;     // whole or half baths
        int? sq = squareFeet is { } s && double.IsFinite(s) && s is >= 100 and <= 100_000 ? (int)Math.Round(s) : null;
        return b is null && ba is null && sq is null ? null : new HomeFacts(b, ba, sq);
    }
}

/// <summary>Where a home is. Only ever built from a real latitude and longitude that are inside the world and not (0, 0).</summary>
public sealed record GeoPoint(double Latitude, double Longitude)
{
    public static GeoPoint? TryCreate(double? latitude, double? longitude) =>
        latitude is { } la && longitude is { } lo
        && double.IsFinite(la) && double.IsFinite(lo) && la is >= -90 and <= 90 && lo is >= -180 and <= 180 && !(la == 0 && lo == 0)
            ? new GeoPoint(la, lo) : null;
}

/// <summary>
/// A listing's first photo as OneHome describes it. <see cref="Key"/> is the photo's own id and stays the same; <see cref="Url"/> is a
/// short-lived link that changes on every request, so it is used once, right away, and never stored.
/// </summary>
public sealed record ListingPhoto(string? Key, string Url);

/// <summary>One photo of a listing: its own id, a short-lived link (use it right away), and the caption the agent gave it, if any.</summary>
public sealed record ListingPhotoRef(string? Key, string Url, string? Caption);

/// <summary>All of a listing's photos in their order, and the agent's description of the home.</summary>
public sealed record ListingPhotoSet(string? Description, IReadOnlyList<ListingPhotoRef> Photos);

/// <summary>A downloaded photo, checked to be a real image and small enough to keep.</summary>
public sealed record PhotoData(byte[] Bytes, string ContentType);

public sealed record FavoritesPage(IReadOnlyList<ListingSnapshot> Listings, int TotalElements, int TotalPages);

public sealed record ListingDetailInfo(
    string Id,
    string MlsNumber,
    Availability Availability,
    decimal? ListPrice,
    decimal? PreviousListPrice,
    ChangeEvent LastChange,
    DateTimeOffset? LastChangeAt,
    int? YearBuilt,
    decimal? TaxAnnualAmount,
    int? TaxYear,
    IReadOnlyList<HoaFee> HoaFees,
    decimal? OneHomeMonthlyHoaTotal,
    ListingPhoto? Photo = null,
    GeoPoint? Location = null,
    HomeFacts? Facts = null,
    string? Subdivision = null,
    DateOnly? ListedOn = null,
    string? PropertyType = null)
{
    /// <summary>
    /// False for a rental (OneHome's property type "ResidentialLease" and the like): the same house listed to rent is not the house listed again for sale,
    /// and its price is a monthly rent. Unknown counts as for sale, so a missing field never hides a real listing.
    /// </summary>
    public bool IsForSale => PropertyType is null || (!PropertyType.Contains("Lease", StringComparison.OrdinalIgnoreCase) && !PropertyType.Contains("Rental", StringComparison.OrdinalIgnoreCase));

    public decimal HoaMonthlyEquivalent => HoaFees.Sum(f => f.MonthlyEquivalent);
}

/// <summary>One result of an address search. Search results carry no status, so a hit is only a way to find the listing id.</summary>
public sealed record ListingSuggestion(
    string Id,
    string MlsNumber,
    string? StreetNumber,
    string? StreetName,
    string? City,
    decimal? ListPrice);
