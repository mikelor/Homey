using Homey.Connectors.OneHome;

namespace Homey.Sync.Tests;

/// <summary>A clock the test moves by hand.</summary>
sealed class TestClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;
    public override DateTimeOffset GetUtcNow() => Now;
    public void Advance(TimeSpan by) => Now += by;
}

/// <summary>Scripted OneHome: favorites and details are set by the test, calls are counted. No network.</summary>
sealed class FakeOneHome : IOneHomeClient
{
    public List<ListingSnapshot> Favorites { get; set; } = [];
    public Dictionary<string, ListingDetailInfo> Details { get; } = [];
    public List<string> DetailCalls { get; } = [];
    public Exception? ThrowOnFavorites { get; set; }
    public Dictionary<string, List<ListingSuggestion>> SearchResults { get; } = [];
    public List<string> SearchCalls { get; } = [];
    public Exception? ThrowOnSearch { get; set; }

    public Task<IReadOnlyList<ListingSuggestion>> SearchByAddressAsync(string address, CancellationToken ct = default)
    {
        SearchCalls.Add(address);
        if (ThrowOnSearch is not null) throw ThrowOnSearch;
        return Task.FromResult<IReadOnlyList<ListingSuggestion>>(SearchResults.TryGetValue(address, out var r) ? r : []);
    }

    public Task<IReadOnlyList<ListingSnapshot>> GetFavoritesAsync(CancellationToken ct = default)
    {
        if (ThrowOnFavorites is not null) throw ThrowOnFavorites;
        return Task.FromResult<IReadOnlyList<ListingSnapshot>>(Favorites.ToList());
    }

    public Task<ListingDetailInfo> GetListingDetailAsync(string listingId, CancellationToken ct = default)
    {
        DetailCalls.Add(listingId);
        return Task.FromResult(Details[listingId]);
    }
}

static class Make
{
    public static readonly DateTimeOffset T0 = new(2026, 12, 8, 7, 0, 0, TimeSpan.Zero);

    public static ListingSnapshot Card(string mls, decimal price = 500000m, Availability avail = Availability.Active,
        ChangeEvent change = ChangeEvent.NewListing, DateTimeOffset? at = null, decimal? previous = null) =>
        new($"id-{mls}", mls, avail, change, at ?? T0.AddDays(-30), price, previous, "100", "Fixture", "Las Vegas");

    public static ListingDetailInfo Detail(string mls, decimal price = 500000m, Availability avail = Availability.Active,
        ChangeEvent change = ChangeEvent.NewListing, DateTimeOffset? at = null, decimal? previous = null,
        decimal? tax = 3000m, params HoaFee[] fees) =>
        new($"id-{mls}", mls, avail, price, previous, change, at ?? T0.AddDays(-30), 2010, tax, null, fees, null);

    public static ListingSuggestion Hit(string mls, string number = "100", string street = "Fixture") =>
        new($"sid-{mls}", mls, number, street, "Las Vegas", 500000m);

    public static HoaFee Fee(string? name, decimal amount, FeeFrequency f) => new(name, amount, f);
}
