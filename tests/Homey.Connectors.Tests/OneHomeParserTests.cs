using System.Text.Json;
using Homey.Connectors.OneHome;

namespace Homey.Connectors.Tests;

public class FavoritesPageTests
{
    private static IReadOnlyList<ListingSnapshot> Page() =>
        OneHomeParser.ParseFavoritesPage(Fixtures.Read("favorites-page.json")).Listings;

    [Fact]
    public void Parses_all_cards_and_page_info()
    {
        var page = OneHomeParser.ParseFavoritesPage(Fixtures.Read("favorites-page.json"));
        Assert.Equal(5, page.Listings.Count);
        Assert.Equal(5, page.TotalElements);
        Assert.Equal(1, page.TotalPages);
    }

    [Fact]
    public void Maps_pending_home()
    {
        var home = Page().Single(l => l.MlsNumber == "FIX1001");
        Assert.Equal(Availability.Pending, home.Availability);
        Assert.Equal(ChangeEvent.Pending, home.LastChange);
        Assert.Equal(490000m, home.ListPrice);
        Assert.Null(home.PreviousListPrice);
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 11, 44, 14, TimeSpan.Zero), home.LastChangeAt);
    }

    [Fact]
    public void Maps_every_availability_and_event_in_the_sample()
    {
        var page = Page();
        Assert.Contains(page, l => l.Availability == Availability.ComingSoon && l.LastChange == ChangeEvent.ComingSoon);
        Assert.Contains(page, l => l.Availability == Availability.Active && l.LastChange == ChangeEvent.BackOnMarket);
        Assert.Contains(page, l => l.Availability == Availability.Active && l.LastChange == ChangeEvent.NewListing);
        Assert.Contains(page, l => l.Availability == Availability.Active && l.LastChange == ChangeEvent.PriceChange);
    }

    [Fact]
    public void Price_change_keeps_previous_price()
    {
        var cut = Page().First(l => l.LastChange == ChangeEvent.PriceChange);
        Assert.NotNull(cut.PreviousListPrice);
        Assert.True(cut.PreviousListPrice > cut.ListPrice);
    }

    [Fact]
    public void Keeps_the_street_parts_and_city()
    {
        var home = Page().First();
        Assert.Equal("101", home.StreetNumber);
        Assert.Equal("Fixture", home.StreetName);
        Assert.Equal("Las Vegas", home.City);
    }

    [Theory]
    [InlineData("Active", Availability.Active)]
    [InlineData("ActiveUnderContract", Availability.ActiveUnderContract)]
    [InlineData("Pending", Availability.Pending)]
    [InlineData("ComingSoon", Availability.ComingSoon)]
    [InlineData("Hold", Availability.Hold)]
    [InlineData("Closed", Availability.Closed)]
    [InlineData("Canceled", Availability.Canceled)]
    [InlineData("Expired", Availability.Expired)]
    [InlineData("Withdrawn", Availability.Withdrawn)]
    [InlineData("Deleted", Availability.Deleted)]
    public void Maps_every_known_status(string raw, Availability expected) =>
        Assert.Equal(expected, OneHomeParser.MapAvailability(raw));

    [Fact]
    public void Unknown_status_is_Unknown_not_an_exception() =>
        Assert.Equal(Availability.Unknown, OneHomeParser.MapAvailability("SomethingNew"));
}

public class ListingDetailTests
{
    [Fact]
    public void Multi_hoa_home_has_three_fees_with_their_frequencies()
    {
        var d = OneHomeParser.ParseListingDetail(Fixtures.Read("listing-detail-multi-hoa.json"));
        Assert.Equal(3, d.HoaFees.Count);
        Assert.Equal((76m, FeeFrequency.Monthly), (d.HoaFees[0].Amount, d.HoaFees[0].Frequency));
        Assert.Equal((118m, FeeFrequency.Quarterly), (d.HoaFees[1].Amount, d.HoaFees[1].Frequency));
        Assert.Equal((160m, FeeFrequency.Quarterly), (d.HoaFees[2].Amount, d.HoaFees[2].Frequency));
    }

    [Fact]
    public void Our_monthly_equivalent_matches_the_OneHome_total()
    {
        var d = OneHomeParser.ParseListingDetail(Fixtures.Read("listing-detail-multi-hoa.json"));
        Assert.Equal(168.67m, d.OneHomeMonthlyHoaTotal);
        Assert.Equal(168.67m, Math.Round(d.HoaMonthlyEquivalent, 2));
    }

    [Fact]
    public void Single_hoa_home_has_one_fee()
    {
        var d = OneHomeParser.ParseListingDetail(Fixtures.Read("listing-detail-single-hoa.json"));
        Assert.Single(d.HoaFees);
        Assert.Equal(Math.Round(d.HoaMonthlyEquivalent, 2), d.OneHomeMonthlyHoaTotal);
    }

    [Fact]
    public void Tax_amount_is_read_and_missing_tax_year_is_null()
    {
        var d = OneHomeParser.ParseListingDetail(Fixtures.Read("listing-detail-multi-hoa.json"));
        Assert.Equal(3092m, d.TaxAnnualAmount);
        Assert.Null(d.TaxYear);
    }

    [Fact]
    public void Year_built_comes_back_as_a_whole_number()
    {
        var d = OneHomeParser.ParseListingDetail(Fixtures.Read("listing-detail-multi-hoa.json"));
        Assert.Equal(2013, d.YearBuilt);
    }

    [Theory]
    [InlineData(FeeFrequency.Monthly, 120, 120)]
    [InlineData(FeeFrequency.Quarterly, 120, 40)]
    [InlineData(FeeFrequency.SemiAnnually, 120, 20)]
    [InlineData(FeeFrequency.Annually, 120, 10)]
    public void Monthly_equivalent_by_frequency(FeeFrequency f, double amount, double expected) =>
        Assert.Equal((decimal)expected, new HoaFee(null, (decimal)amount, f).MonthlyEquivalent);

    [Fact]
    public void One_time_fees_have_no_monthly_equivalent() =>
        Assert.Equal(0m, new HoaFee(null, 500m, FeeFrequency.OneTime).MonthlyEquivalent);

    [Theory]
    [InlineData("Monthly", FeeFrequency.Monthly)]
    [InlineData("Quarterly", FeeFrequency.Quarterly)]
    [InlineData("Annually", FeeFrequency.Annually)]
    [InlineData("Annual", FeeFrequency.Annually)]
    [InlineData("SemiAnnually", FeeFrequency.SemiAnnually)]
    [InlineData("One Time", FeeFrequency.OneTime)]
    [InlineData("Weird", FeeFrequency.Unknown)]
    [InlineData(null, FeeFrequency.Unknown)]
    public void Parses_fee_frequency_spellings(string? raw, FeeFrequency expected) =>
        Assert.Equal(expected, OneHomeParser.ParseFrequency(raw));
}

public class ErrorShapeTests
{
    [Fact]
    public void Schema_drift_is_detected_and_names_the_field()
    {
        var r = GraphQlErrors.Classify(Fixtures.Read("error-schema-drift.json"));
        Assert.Equal(GraphQlErrorKind.SchemaDrift, r.Kind);
        Assert.Contains("UnparsedAddress", r.Message);
    }

    [Fact]
    public void Partial_data_error_is_detected()
    {
        var r = GraphQlErrors.Classify(Fixtures.Read("error-partial-data.json"));
        Assert.Equal(GraphQlErrorKind.PartialData, r.Kind);
    }

    [Fact]
    public void A_clean_response_has_no_error()
    {
        var r = GraphQlErrors.Classify(Fixtures.Read("favorites-page.json"));
        Assert.Equal(GraphQlErrorKind.None, r.Kind);
    }

    [Fact]
    public void Parsing_a_schema_drift_response_throws_a_clear_exception()
    {
        var ex = Assert.Throws<OneHomeSchemaException>(() =>
            OneHomeParser.ParseFavoritesPage(Fixtures.Read("error-schema-drift.json")));
        Assert.Contains("UnparsedAddress", ex.Message);
    }
}

public class SuggestionTests
{
    [Fact]
    public void Parses_candidates_and_drops_rows_with_no_id_or_mls_number()
    {
        var hits = OneHomeParser.ParseSuggestions(Fixtures.Read("listing-suggestions.json"));
        Assert.Equal(["FIX2001", "FIX2002", "FIX2003"], hits.Select(h => h.MlsNumber));
        Assert.Equal(("FIXTURE-S1", "200", "Fixture", "Las Vegas", 505000m), (hits[0].Id, hits[0].StreetNumber, hits[0].StreetName, hits[0].City, hits[0].ListPrice));
        Assert.Null(hits[2].ListPrice);
    }

    [Fact]
    public void No_results_is_an_empty_list_not_an_error() =>
        Assert.Empty(OneHomeParser.ParseSuggestions("{\"data\":{\"listingSuggestionsSearch\":[]}}"));

    [Fact]
    public void Null_result_is_an_empty_list() =>
        Assert.Empty(OneHomeParser.ParseSuggestions("{\"data\":{\"listingSuggestionsSearch\":null}}"));

    [Fact]
    public void Schema_drift_still_throws() =>
        Assert.Throws<OneHomeSchemaException>(() => OneHomeParser.ParseSuggestions(Fixtures.Read("error-schema-drift.json")));

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    [Fact]
    public void The_first_photo_is_the_one_with_the_lowest_order_at_medium_size()
    {
        var photo = OneHomeParser.FirstPhoto(Json("""
            {"media":[
              {"Order":"11","MediaKey":"k11","Image":{"Medium":{"mediaUrl":"https://api.cotality.com/eleven"}}},
              {"Order":"1","MediaKey":"k1","Image":{"Medium":{"mediaUrl":"https://api.cotality.com/one"}}},
              {"Order":"2","MediaKey":"k2","Image":{"Medium":{"mediaUrl":"https://api.cotality.com/two"}}}]}
            """));
        Assert.Equal(new ListingPhoto("k1", "https://api.cotality.com/one"), photo);
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"media":null}""")]
    [InlineData("""{"media":[]}""")]
    [InlineData("""{"media":[{"Order":"1","Image":null}]}""")]
    [InlineData("""{"media":[{"Order":"1","Image":{"Medium":{"mediaUrl":""}}}]}""")]
    public void A_listing_without_a_usable_photo_gives_none(string json) => Assert.Null(OneHomeParser.FirstPhoto(Json(json)));

    [Fact]
    public void A_photo_entry_without_a_link_is_skipped_for_the_next_one()
    {
        var photo = OneHomeParser.FirstPhoto(Json("""
            {"media":[{"Order":"1","MediaKey":"k1","Image":{"Medium":{}}},
                      {"Order":"3","MediaKey":"k3","Image":{"Medium":{"mediaUrl":"https://api.cotality.com/three"}}}]}
            """));
        Assert.Equal("k3", photo!.Key);
    }

    [Theory]
    [InlineData("https://api.cotality.com/abc", true)]
    [InlineData("https://cotality.com/abc", true)]
    [InlineData("https://photos.onehome.com/abc", true)]
    [InlineData("http://api.cotality.com/abc", false)]                 // not https
    [InlineData("https://evil.example.com/abc", false)]
    [InlineData("https://cotality.com.evil.example/abc", false)]       // looks like it, is not
    [InlineData("https://notcotality.com/abc", false)]
    [InlineData("https://user:pw@api.cotality.com/abc", false)]
    [InlineData("https://169.254.169.254/latest", false)]
    [InlineData("file:///c:/windows/win.ini", false)]
    [InlineData("not a url", false)]
    public void Only_https_links_on_the_providers_own_hosts_are_fetched(string url, bool allowed) =>
        Assert.Equal(allowed, OneHomeClient.IsPhotoHost(url, out _));

    [Theory]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0 }, "image/jpeg")]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, "image/png")]
    [InlineData(new byte[] { 0x3C, 0x68, 0x74, 0x6D, 0x6C, 0x3E }, null)]    // an HTML page is not a photo
    [InlineData(new byte[] { }, null)]
    public void An_image_is_recognised_by_its_first_bytes_not_by_what_the_server_claims(byte[] bytes, string? type) =>
        Assert.Equal(type, OneHomeClient.SniffImage(bytes));

    [Fact]
    public void A_webp_file_is_recognised()
    {
        byte[] webp = [(byte)'R', (byte)'I', (byte)'F', (byte)'F', 1, 2, 3, 4, (byte)'W', (byte)'E', (byte)'B', (byte)'P'];
        Assert.Equal("image/webp", OneHomeClient.SniffImage(webp));
    }

    private static string CardJson(string extraProperty) =>
        "{\"data\":{\"listingSentimentsSorted\":{\"pageInfo\":{\"totalElements\":1,\"totalPages\":1},\"listings\":[{\"id\":\"id-1\",\"property\":{\"ListingId\":\"1\",\"StandardStatus\":\"Active\"" + extraProperty + "}}]}}}";

    [Fact]
    public void A_card_with_a_latitude_and_longitude_gives_the_homes_location()
    {
        var home = OneHomeParser.ParseFavoritesPage(CardJson(",\"Latitude\":36.19876,\"Longitude\":-115.31234")).Listings.Single();
        Assert.Equal(new GeoPoint(36.19876, -115.31234), home.Location);
    }

    [Theory]
    [InlineData("")]                                                       // not asked for or not given
    [InlineData(",\"Latitude\":null,\"Longitude\":null")]
    [InlineData(",\"Latitude\":36.19")]                                      // one without the other
    [InlineData(",\"Latitude\":0,\"Longitude\":0")]                          // the "null island" placeholder
    [InlineData(",\"Latitude\":95.0,\"Longitude\":-115.3")]                 // outside the world
    [InlineData(",\"Latitude\":36.19,\"Longitude\":-190.0")]
    [InlineData(",\"Latitude\":\"36.19\",\"Longitude\":\"-115.3\"")]         // text, not numbers
    public void A_missing_or_impossible_position_gives_no_location(string extra) =>
        Assert.Null(OneHomeParser.ParseFavoritesPage(CardJson(extra)).Listings.Single().Location);

    [Theory]
    [InlineData(36.2, -115.3, true)]
    [InlineData(-33.9, 151.2, true)]
    [InlineData(0, 0, false)]
    [InlineData(91, 0, false)]
    [InlineData(0, 181, false)]
    [InlineData(double.NaN, 1, false)]
    [InlineData(double.PositiveInfinity, 1, false)]
    public void Only_a_real_position_makes_a_location(double lat, double lon, bool ok) =>
        Assert.Equal(ok, GeoPoint.TryCreate(lat, lon) is not null);

    [Theory]
    [InlineData(",\"LivingArea\":2262,\"BedroomsTotal\":4,\"BathroomsFull\":2,\"BathroomsHalf\":1", 4, 2.5, 2262)]   // a half bath counts as 0.5
    [InlineData(",\"BuildingAreaTotal\":1500.4,\"BathroomsTotalInteger\":3", null, 3.0, 1500)]                         // fallbacks
    [InlineData(",\"LivingArea\":1800,\"BuildingAreaTotal\":2400", null, null, 1800)]                                 // living area wins
    [InlineData(",\"LivingArea\":0,\"BedroomsTotal\":900,\"BathroomsFull\":0", null, null, null)]                   // implausible values are dropped
    [InlineData(",\"LivingArea\":\"2262\",\"BedroomsTotal\":3.5", null, null, null)]                                 // text / fractional bedrooms
    public void A_card_gives_its_size_when_the_numbers_are_believable(string extra, int? beds, double? baths, int? sqft)
    {
        var facts = OneHomeParser.ParseFavoritesPage(CardJson(extra)).Listings.Single().Facts;
        if (beds is null && baths is null && sqft is null) { Assert.Null(facts); return; }
        Assert.Equal((beds is { } b ? (decimal)b : (decimal?)null, baths is { } ba ? (decimal)ba : (decimal?)null, sqft), (facts!.Beds, facts.Baths, facts.SquareFeet));
    }

    [Theory]
    [InlineData(",\"SubdivisionName\":\"Mesa Park\",\"ListingContractDate\":\"2026-12-09\"", "Mesa Park", 2026, 12, 9)]
    [InlineData(",\"SubdivisionName\":\"  Jade Ridge \"", "Jade Ridge", 0, 0, 0)]
    [InlineData(",\"SubdivisionName\":\"   \",\"ListingContractDate\":\"not a date\"", null, 0, 0, 0)]
    [InlineData(",\"ListingContractDate\":\"1850-01-01\"", null, 0, 0, 0)]                // not plausible
    [InlineData(",\"ListingContractDate\":\"2999-01-01\"", null, 0, 0, 0)]                // in the future
    [InlineData(",\"SubdivisionName\":7", null, 0, 0, 0)]                                    // a number, not a name
    public void A_card_gives_its_subdivision_and_list_day_only_when_they_make_sense(string extra, string? area, int y, int m, int d)
    {
        var home = OneHomeParser.ParseFavoritesPage(CardJson(extra)).Listings.Single();
        Assert.Equal(area, home.Subdivision);
        Assert.Equal(y == 0 ? null : new DateOnly(y, m, d), home.ListedOn);
    }

    [Theory]
    [InlineData("Residential", true)]
    [InlineData("ResidentialLease", false)]
    [InlineData("Residential Lease", false)]
    [InlineData("Rental", false)]
    [InlineData("Land", true)]
    [InlineData(null, true)]               // unknown is never taken for a rental
    public void The_listing_detail_says_whether_it_is_for_sale_or_for_rent(string? type, bool forSale)
    {
        var typeJson = type is null ? "" : ",\"PropertyType\":\"" + type + "\"";
        var json = "{\"data\":{\"listingDetail\":{\"id\":\"id-1\",\"property\":{\"ListingId\":\"1\",\"StandardStatus\":\"Active\"" + typeJson + "}}}}";

        var d = OneHomeParser.ParseListingDetail(json);

        Assert.Equal(forSale, d.IsForSale);
        Assert.Equal(type, d.PropertyType);
    }

    [Fact]
    public void The_listing_detail_also_gives_the_subdivision_and_list_day()
    {
        var json = "{\"data\":{\"listingDetail\":{\"id\":\"id-1\",\"property\":{\"ListingId\":\"1\",\"StandardStatus\":\"Active\",\"SubdivisionName\":\"Estrella\",\"ListingContractDate\":\"2026-05-05\"}}}}";
        var d = OneHomeParser.ParseListingDetail(json);
        Assert.Equal(("Estrella", new DateOnly(2026, 5, 5)), (d.Subdivision, d.ListedOn));
    }

    [Fact]
    public void The_listing_detail_also_gives_the_size()
    {
        var json = "{\"data\":{\"listingDetail\":{\"id\":\"id-1\",\"property\":{\"ListingId\":\"1\",\"StandardStatus\":\"Active\",\"LivingArea\":2556,\"BedroomsTotal\":6,\"BathroomsTotalInteger\":4}}}}";
        var facts = OneHomeParser.ParseListingDetail(json).Facts;
        Assert.Equal((6m, 4m, 2556), (facts!.Beds, facts.Baths, facts.SquareFeet));
    }

    [Fact]
    public void The_listing_detail_also_gives_the_location()
    {
        var json = "{\"data\":{\"listingDetail\":{\"id\":\"id-1\",\"property\":{\"ListingId\":\"1\",\"StandardStatus\":\"Active\",\"Latitude\":36.5,\"Longitude\":-115.5}}}}";
        Assert.Equal(new GeoPoint(36.5, -115.5), OneHomeParser.ParseListingDetail(json).Location);
    }
}
