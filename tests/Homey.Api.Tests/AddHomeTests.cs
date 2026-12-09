using System.Net;
using System.Net.Http.Json;
using Homey.Api;
using Homey.Connectors.OneHome;
using Homey.Contracts;
using Homey.Data;
using Microsoft.EntityFrameworkCore;

namespace Homey.Api.Tests;

public class ListingInputParserTests
{
    private static ListingInput Ok(string text)
    {
        Assert.True(ListingInputParser.TryParse(text, out var input, out var error), error);
        return input!;
    }

    [Theory]
    [InlineData("2821775")]
    [InlineData("  2821775  ")]
    public void A_bare_number_is_an_mls_number(string text)
    {
        var input = Ok(text);
        Assert.True(input.IsMls);
        Assert.Equal("2821775", input.MlsNumber);
        Assert.Equal("2821775", input.SearchText);
    }

    [Theory]
    [InlineData("3320 Atterberry Ln", "3320", "Atterberry Ln")]
    [InlineData("3320 Atterberry Ln, Las Vegas, NV 89141", "3320", "Atterberry Ln")]
    [InlineData("3320 Atterberry Ln Las Vegas NV 89141", "3320", "Atterberry Ln")]
    [InlineData("9537 Wooden Pier Way Las Vegas NV", "9537", "Wooden Pier Way")]
    [InlineData("1828 Derbyshire Dr.", "1828", "Derbyshire Dr")]
    [InlineData("100 Court Street Las Vegas NV", "100", "Court Street")]
    public void A_street_address_gives_its_number_and_street_without_the_city(string text, string number, string street)
    {
        var input = Ok(text);
        Assert.False(input.IsMls);
        Assert.Equal((number, street), (input.StreetNumber, input.StreetName));
    }

    [Theory]
    [InlineData("https://www.zillow.com/homedetails/3320-Atterberry-Ln-Las-Vegas-NV-89141/12345678_zpid/", "3320", "Atterberry Ln")]
    [InlineData("https://www.redfin.com/NV/Las-Vegas/3320-Atterberry-Ln-89141/home/12345", "3320", "Atterberry Ln 89141")]
    [InlineData("https://www.realtor.com/realestateandhomes-detail/3320-Atterberry-Ln_Las-Vegas_NV_89141_M12345-67890", "3320", "Atterberry Ln")]
    public void A_listing_link_gives_the_address_it_spells_out(string url, string number, string street)
    {
        var input = Ok(url);
        Assert.Equal(number, input.StreetNumber);
        Assert.StartsWith("Atterberry Ln", input.StreetName);
        Assert.Contains(street.Split(' ')[0], input.StreetName);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("a nice house with a pool")]
    [InlineData("Atterberry Ln")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ftp://example.com/3320-Atterberry-Ln")]
    [InlineData("https://example.com/listing/123")]
    [InlineData("https://www.zillow.com/")]
    [InlineData("12")]
    public void Anything_that_is_not_a_link_address_or_mls_number_is_refused_with_help(string? text)
    {
        Assert.False(ListingInputParser.TryParse(text, out var input, out var error));
        Assert.Null(input);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void A_link_to_a_site_it_does_not_know_is_never_followed_and_says_so()
    {
        Assert.False(ListingInputParser.TryParse("http://169.254.169.254/latest/meta-data/", out _, out var error));
        Assert.Contains("Zillow, Redfin and Realtor.com", error);
    }

    [Fact]
    public void A_very_long_paste_is_refused()
    {
        Assert.False(ListingInputParser.TryParse(new string('1', 501), out _, out var error));
        Assert.Contains("too long", error);
    }

    [Theory]
    [InlineData("Atterberry Ln", "Atterberry Lane", true)]
    [InlineData("Atterberry Ln", "ATTERBERRY LN.", true)]
    [InlineData("Atterberry Ln", "Atterberry Way", true)]   // the type word is ignored; the number and name decide
    [InlineData("Atterberry Ln", "Atterbury Ln", false)]
    public void Street_names_compare_without_the_street_type(string a, string b, bool same) =>
        Assert.Equal(same, ListingInputParser.StreetKey(a) == ListingInputParser.StreetKey(b));
}

[Collection("postgres")]
public class AddHomeEndpointTests(PostgresFixture pg)
{
    private sealed class FakeOneHome(params ListingSuggestion[] hits) : IOneHomeClient
    {
        public List<string> Searches { get; } = [];
        public Exception? Throw { get; set; }
        public Task<IReadOnlyList<Connectors.OneHome.ListingSnapshot>> GetFavoritesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Connectors.OneHome.ListingSnapshot>>([]);
        public Task<ListingDetailInfo> GetListingDetailAsync(string listingId, CancellationToken ct = default) => throw new InvalidOperationException("not used");
        public Task<IReadOnlyList<ListingSuggestion>> SearchByAddressAsync(string address, CancellationToken ct = default)
        {
            Searches.Add(address);
            if (Throw is not null) throw Throw;
            return Task.FromResult<IReadOnlyList<ListingSuggestion>>(hits);
        }
    }

    private static ListingSuggestion Hit(string mls, string number, string street, decimal price = 550000m) => new("sid-" + mls, mls, number, street, "Las Vegas", price);

    private async Task<(Seeder Seed, ApiFactory Factory, HttpClient Client, FakeOneHome Fake)> StartAsync(params ListingSuggestion[] hits)
    {
        var cs = await pg.NewDatabaseAsync();
        var seed = await new Seeder(cs).HouseholdAsync();
        var fake = new FakeOneHome(hits);
        var factory = new ApiFactory(cs, oneHome: fake);
        return (seed, factory, factory.CreateClient(), fake);
    }

    [Fact]
    public async Task Adding_by_address_creates_a_new_candidate_with_its_onehome_listing_and_a_history_line()
    {
        var (seed, factory, client, fake) = await StartAsync(Hit("2821775", "3320", "Atterberry Ln"), Hit("2821776", "3322", "Atterberry Ln"));
        using var _ = factory;

        var response = await client.PostAsync("/api/homes/add", new AddHomeDto("3320 Atterberry Ln Las Vegas NV"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<AddHomeResultDto>(Http.Json))!;
        Assert.False(result.AlreadyHad);
        Assert.Equal(["3320 Atterberry Ln"], fake.Searches);

        await using var db = seed.Db();
        var property = await db.Properties.SingleAsync();
        Assert.Equal(("2821775", "3320", "Atterberry Ln"), (property.MlsNumber, property.StreetNumber, property.StreetName));
        Assert.Equal(result.HomeId, property.Id);
        var household = await db.HouseholdProperties.SingleAsync();
        Assert.Equal(Stage.NewCandidate, household.Stage);
        var listing = await db.SourceListings.SingleAsync();
        Assert.Equal((ListingSource.OneHome, "sid-2821775", false, 550000m), (listing.Source, listing.SourceKey, listing.IsFavorite, listing.ListPrice));
        Assert.Contains("Added by", (await db.StageHistories.SingleAsync()).Note);
    }

    [Fact]
    public async Task A_home_already_in_the_database_without_a_onehome_link_gets_the_link_when_added()
    {
        var (seed, factory, client, _) = await StartAsync(Hit("2821775", "3320", "Atterberry Ln"));
        using var _ = factory;
        await using (var setup = seed.Db())
        {
            setup.Properties.Add(new Property { MlsNumber = "2821775", StreetNumber = "3320", StreetName = "Atterberry Ln", City = "Las Vegas", CreatedAt = DateTimeOffset.UtcNow });
            await setup.SaveChangesAsync();
        }

        var response = await client.PostAsync("/api/homes/add", new AddHomeDto("2821775"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var db = seed.Db();
        Assert.Equal(1, await db.Properties.CountAsync());
        Assert.Equal("sid-2821775", (await db.SourceListings.SingleAsync()).SourceKey);
        Assert.Equal(Stage.NewCandidate, (await db.HouseholdProperties.SingleAsync()).Stage);
    }

    [Fact]
    public async Task A_home_already_on_the_list_still_gets_its_missing_onehome_link()
    {
        var (seed, factory, client, _) = await StartAsync(Hit("2821775", "3320", "Atterberry Ln"));
        using var _ = factory;
        await using (var setup = seed.Db())
        {
            var property = new Property { MlsNumber = "2821775", StreetNumber = "3320", StreetName = "Atterberry Ln", City = "Las Vegas", CreatedAt = DateTimeOffset.UtcNow };
            setup.Properties.Add(property);
            await setup.SaveChangesAsync();
            setup.HouseholdProperties.Add(new HouseholdProperty { SearchProfileId = (await setup.SearchProfiles.FirstAsync()).Id, PropertyId = property.Id, Stage = Stage.NewCandidate, StageChangedAt = DateTimeOffset.UtcNow });
            await setup.SaveChangesAsync();
        }

        var result = (await (await client.PostAsync("/api/homes/add", new AddHomeDto("2821775"))).Content.ReadFromJsonAsync<AddHomeResultDto>(Http.Json))!;

        Assert.True(result.AlreadyHad);
        await using var db = seed.Db();
        Assert.Equal("sid-2821775", (await db.SourceListings.SingleAsync()).SourceKey);
        Assert.Equal(1, await db.HouseholdProperties.CountAsync());
    }

    [Fact]
    public async Task Adding_by_mls_number_needs_that_exact_number_in_the_results()
    {
        var (seed, factory, client, _) = await StartAsync(Hit("2821775", "3320", "Atterberry Ln"));
        using var _ = factory;

        var good = await client.PostAsync("/api/homes/add", new AddHomeDto("2821775"));
        Assert.Equal(HttpStatusCode.OK, good.StatusCode);

        var bad = await client.PostAsync("/api/homes/add", new AddHomeDto("9999999"));
        Assert.Equal(HttpStatusCode.NotFound, bad.StatusCode);
        Assert.Contains("9999999", await bad.ErrorAsync());
        await using var db = seed.Db();
        Assert.Equal(1, await db.Properties.CountAsync());
    }

    [Fact]
    public async Task A_neighbouring_address_is_never_taken_for_the_one_asked_for()
    {
        var (seed, factory, client, _) = await StartAsync(Hit("2821776", "3322", "Atterberry Ln"), Hit("2821777", "3320", "Oyster Bay St"));
        using var _ = factory;

        var response = await client.PostAsync("/api/homes/add", new AddHomeDto("3320 Atterberry Ln"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        await using var db = seed.Db();
        Assert.Empty(db.Properties);
    }

    [Fact]
    public async Task Two_homes_that_match_ask_for_the_mls_number_instead_of_guessing()
    {
        var (seed, factory, client, _) = await StartAsync(Hit("111111", "100", "Fixture St"), Hit("222222", "100", "Fixture Ln"));
        using var _ = factory;

        var response = await client.PostAsync("/api/homes/add", new AddHomeDto("100 Fixture"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("MLS number", await response.ErrorAsync());
        await using var db = seed.Db();
        Assert.Empty(db.Properties);
    }

    [Fact]
    public async Task A_home_already_on_the_list_is_not_added_twice()
    {
        var (seed, factory, client, _) = await StartAsync(Hit("A1", "100", "Fixture"));
        using var _ = factory;
        var id = await seed.HomeAsync("A1", stage: Stage.WantToTour);

        var again = await client.PostAsync("/api/homes/add", new AddHomeDto("100 Fixture"));

        var body = (await again.Content.ReadFromJsonAsync<AddHomeResultDto>(Http.Json))!;
        Assert.True(body.AlreadyHad);
        Assert.Equal(id, body.HomeId);
        await using var db = seed.Db();
        Assert.Equal(1, await db.Properties.CountAsync());
        Assert.Equal(Stage.WantToTour, (await db.HouseholdProperties.SingleAsync()).Stage);   // never reset
    }

    [Fact]
    public async Task A_home_that_was_passed_says_so_and_stays_passed()
    {
        var (seed, factory, client, _) = await StartAsync(Hit("A1", "100", "Fixture"));
        using var _ = factory;
        await seed.HomeAsync("A1", stage: Stage.Passed);

        var body = (await (await client.PostAsync("/api/homes/add", new AddHomeDto("100 Fixture"))).Content.ReadFromJsonAsync<AddHomeResultDto>(Http.Json))!;

        Assert.True(body.AlreadyHad);
        Assert.Contains("passed", body.Message);
        await using var db = seed.Db();
        Assert.Equal(Stage.Passed, (await db.HouseholdProperties.SingleAsync()).Stage);
    }

    [Fact]
    public async Task A_home_known_to_the_database_but_not_on_this_list_gets_a_household_row_without_a_duplicate_home()
    {
        var (seed, factory, client, _) = await StartAsync(Hit("A1", "100", "Fixture"));
        using var _ = factory;
        await seed.HomeAsync("A1", stage: null);   // a favorite the household never opened

        var body = (await (await client.PostAsync("/api/homes/add", new AddHomeDto("100 Fixture"))).Content.ReadFromJsonAsync<AddHomeResultDto>(Http.Json))!;

        Assert.False(body.AlreadyHad);
        await using var db = seed.Db();
        Assert.Equal(1, await db.Properties.CountAsync());
        Assert.Equal(Stage.NewCandidate, (await db.HouseholdProperties.SingleAsync()).Stage);
        Assert.Equal(1, await db.SourceListings.CountAsync());
    }

    [Theory]
    [InlineData("not an address")]
    [InlineData("https://example.com/x")]
    public async Task Text_that_cannot_be_read_is_refused_without_calling_onehome(string text)
    {
        var (_, factory, client, fake) = await StartAsync(Hit("2821775", "3320", "Atterberry Ln"));
        using var _ = factory;

        var response = await client.PostAsync("/api/homes/add", new AddHomeDto(text));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(fake.Searches);
    }

    [Theory]
    [InlineData(typeof(OneHomeAuthException), "rejected the saved link")]
    [InlineData(typeof(OneHomeBlockedException), "blocked")]
    [InlineData(typeof(HttpRequestException), "Could not look that up")]
    public async Task OneHome_problems_become_a_plain_message_and_nothing_is_saved(Type exception, string expected)
    {
        var (seed, factory, client, fake) = await StartAsync();
        using var _ = factory;
        fake.Throw = (Exception)Activator.CreateInstance(exception, "boom")!;

        var response = await client.PostAsync("/api/homes/add", new AddHomeDto("3320 Atterberry Ln"));

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Contains(expected, await response.ErrorAsync());
        await using var db = seed.Db();
        Assert.Empty(db.Properties);
    }
}
