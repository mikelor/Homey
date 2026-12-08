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
}
