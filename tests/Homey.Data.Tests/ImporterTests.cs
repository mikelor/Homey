using Homey.Data;
using Homey.Import;
using Microsoft.EntityFrameworkCore;

namespace Homey.Data.Tests;

public class ReaderAndAddressTests
{
    [Fact]
    public void Reads_rows_by_header_name_and_normalizes_numeric_mls_numbers()
    {
        var data = new WorkbookBuilder()
            .Row("Favorites", new() { ["Ranking"] = 3, ["Address"] = "10 Test St", ["Name"] = "Nick", ["Price ($)"] = 500000, ["HOA ($/mo)"] = 76.5, ["Beds"] = 3, ["Baths"] = 2.5, ["Sq Ft"] = 1800, ["MLS #"] = 2801495, ["Kitchen"] = "High", ["Notes"] = "n" })
            .Build();
        var row = Assert.Single(data.Favorites);
        Assert.Equal("2801495", row.MlsNumber);
        Assert.Equal(3, row.Rank);
        Assert.Equal(500000m, row.Price);
        Assert.Equal("76.5", row.HoaRaw);
        Assert.Equal(2.5m, row.Baths);
        Assert.Equal("High", row.Kitchen);
    }

    [Fact]
    public void Reads_the_map_tab_from_its_offset_header_row()
    {
        var data = new WorkbookBuilder().MapRow(2801495, "Map Nick", "Want to tour").Build();
        var m = Assert.Single(data.Map);
        Assert.Equal(("2801495", "Map Nick", "Want to tour"), (m.MlsNumber, m.Name, m.Status));
    }

    [Fact]
    public void Blank_rows_are_ignored_but_rows_without_mls_are_kept_for_reporting()
    {
        var data = new WorkbookBuilder()
            .Row("Favorites", new() { })
            .Row("Favorites", new() { ["Address"] = "No Mls Ave", ["Name"] = "x" })
            .Build();
        var row = Assert.Single(data.Favorites);
        Assert.Null(row.MlsNumber);
    }

    [Theory]
    [InlineData("9537 Wooden Pier Way", "9537", "Wooden Pier Way", null, null, null, null)]
    [InlineData("123 Main St Unit 4, Las Vegas, NV 89101", "123", "Main St", "4", "Las Vegas", "NV", "89101")]
    [InlineData("77 Oak Ave #12B, Henderson, NV 89002-1234", "77", "Oak Ave", "12B", "Henderson", "NV", "89002")]
    public void Parses_addresses(string input, string? number, string? street, string? unit, string? city, string? state, string? zip)
    {
        var a = AddressParser.Parse(input);
        Assert.Equal((number, street, unit, city, state, zip), (a.StreetNumber, a.StreetName, a.Unit, a.City, a.State, a.PostalCode));
    }
}

[Collection("postgres")]
public class ImporterTests(PostgresFixture pg)
{
    private static readonly ImportOptions Options = new() { BuyerName = "Buyer One" };

    private async Task<(HomeyDbContext Db, ImportReport Report)> RunAsync(SpreadsheetData data, ImportOptions? options = null)
    {
        var db = await pg.NewContextAsync();
        var report = await new SpreadsheetImporter(db).ImportAsync(data, options ?? Options);
        return (db, report);
    }

    private static Dictionary<string, object?> Fav(object mls, string name = "Nick", object? rank = null, object? hoa = null, string? kitchen = null, string? notes = null, int? price = 500000) =>
        new() { ["MLS #"] = mls, ["Name"] = name, ["Address"] = $"{mls} Test St", ["Ranking"] = rank, ["HOA ($/mo)"] = hoa, ["Kitchen"] = kitchen, ["Notes"] = notes, ["Price ($)"] = price };

    private static async Task<HouseholdProperty> HouseholdAsync(HomeyDbContext db, string mls) =>
        await db.HouseholdProperties.Include(h => h.Property).SingleAsync(h => h.Property.MlsNumber == mls);

    [Fact]
    public async Task Favorites_row_takes_its_stage_and_nickname_from_the_map_tab()
    {
        var data = new WorkbookBuilder().Row("Favorites", Fav(1001, "Old name")).Row("Favorites", Fav(1002, "Second")).MapRow(1001, "Map name", "Want to Tour").MapRow(1002, "Second", "Interested?").Build();
        var (db, report) = await RunAsync(data);
        var a = await HouseholdAsync(db, "1001");
        Assert.Equal((Stage.WantToTour, "Map name"), (a.Stage, a.Nickname));
        Assert.Equal(Stage.NewCandidate, (await HouseholdAsync(db, "1002")).Stage);
        Assert.Contains(report.Warnings, w => w.Contains("Map tab wins"));
    }

    [Fact]
    public async Task Tab_decides_the_stage_for_toured_removed_and_onehome_only_rows()
    {
        var data = new WorkbookBuilder()
            .Row("Toured", new() { ["MLS #"] = 2001, ["My Status"] = "Toured", ["Name"] = "T" })
            .Row("Removed", new() { ["MLS #"] = 3001, ["My Status"] = "Pass", ["Name"] = "R" })
            .Row("OneHome Only", new() { ["MLS #"] = 4001, ["My Status"] = "Interested?", ["Name"] = "O" })
            .Build();
        var (db, _) = await RunAsync(data);
        Assert.Equal(Stage.TouredCandidate, (await HouseholdAsync(db, "2001")).Stage);
        var passed = await HouseholdAsync(db, "3001");
        Assert.Equal(Stage.Passed, passed.Stage);
        Assert.Equal([PassReasons.ImportedUnspecified], passed.PassReasons);
        Assert.Contains("Removed tab", passed.PassNote);
        Assert.Equal(Stage.NewCandidate, (await HouseholdAsync(db, "4001")).Stage);
    }

    [Fact]
    public async Task Every_imported_home_gets_a_stage_history_row()
    {
        var data = new WorkbookBuilder().Row("Removed", new() { ["MLS #"] = 3001, ["My Status"] = "Pass" }).Build();
        var (db, _) = await RunAsync(data);
        var h = await db.StageHistories.SingleAsync();
        Assert.Null(h.FromStage);
        Assert.Equal(Stage.Passed, h.ToStage);
        Assert.Contains("Imported from the spreadsheet", h.Note);
    }

    [Fact]
    public async Task Ratings_become_rows_for_the_buyer_with_default_weight_one()
    {
        var data = new WorkbookBuilder().Row("Favorites", Fav(1001, rank: 4, notes: "nice yard") ).Build();
        data = new WorkbookBuilder().Row("Favorites", new() { ["MLS #"] = 1001, ["Name"] = "N", ["Ranking"] = 4, ["Kitchen"] = "High", ["Bathrooms"] = "Med", ["Outside"] = "low", ["Notes"] = "nice yard" }).Build();
        var (db, report) = await RunAsync(data);
        var assessment = await db.Assessments.Include(a => a.Ratings).SingleAsync();
        Assert.Equal((4, "nice yard"), (assessment.Rank, assessment.Notes));
        Assert.Equal(3, assessment.Ratings.Count);
        Assert.Equal(3, report.CategoriesCreated);
        Assert.All(await db.RatingCategories.ToListAsync(), c => Assert.Equal(1m, c.Weight));
        var buyer = await db.Members.SingleAsync();
        Assert.Equal((MemberRole.Buyer, assessment.MemberId), (buyer.Role, buyer.Id));
        var kitchen = await db.RatingCategories.SingleAsync(c => c.Name == "Kitchen");
        Assert.Equal(RatingValue.High, assessment.Ratings.Single(r => r.CategoryId == kitchen.Id).Value);
    }

    [Fact]
    public async Task A_home_with_no_rank_notes_or_ratings_gets_no_assessment()
    {
        var (db, report) = await RunAsync(new WorkbookBuilder().Row("OneHome Only", new() { ["MLS #"] = 4001, ["Name"] = "O" }).Build());
        Assert.Empty(db.Assessments);
        Assert.Equal(0, report.AssessmentsCreated);
    }

    [Fact]
    public async Task Unrecognized_rating_is_a_warning_not_a_failure()
    {
        var (db, report) = await RunAsync(new WorkbookBuilder().Row("Favorites", new() { ["MLS #"] = 1001, ["Name"] = "N", ["Kitchen"] = "Awesome", ["Outside"] = "High" }).Build());
        Assert.Single((await db.Assessments.Include(a => a.Ratings).SingleAsync()).Ratings);
        Assert.Contains(report.Warnings, w => w.Contains("Kitchen"));
    }

    [Fact]
    public async Task Ranks_are_ignored_on_passed_homes()
    {
        var (db, report) = await RunAsync(new WorkbookBuilder().Row("Removed", new() { ["MLS #"] = 3001, ["My Status"] = "Pass", ["Ranking"] = 11, ["Notes"] = "too small" }).Build());
        Assert.Null((await db.Assessments.SingleAsync()).Rank);
        Assert.Equal(1, report.RanksIgnoredOnPassedRows);
    }

    [Fact]
    public async Task Hoa_amount_none_and_blank_are_told_apart()
    {
        var data = new WorkbookBuilder()
            .Row("Favorites", Fav(1001, hoa: 173))
            .Row("Favorites", Fav(1002, hoa: "None"))
            .Row("Favorites", Fav(1003, hoa: null))
            .Build();
        var (db, report) = await RunAsync(data);

        var fee = await db.HoaFees.SingleAsync();
        Assert.Equal((173m, FeeFrequency.Monthly, FeeSource.Manual, "HOA (imported)"), (fee.Amount, fee.Frequency, fee.Source, fee.Name));
        var byMls = await db.Properties.ToDictionaryAsync(p => p.MlsNumber);
        Assert.False(byMls["1001"].HoaNoneConfirmed);
        Assert.True(byMls["1002"].HoaNoneConfirmed);
        Assert.False(byMls["1003"].HoaNoneConfirmed);
        Assert.Equal(1, await db.HoaFees.CountAsync());
        Assert.Equal(1, report.HoaNoneConfirmed);
    }

    [Fact]
    public async Task Price_is_kept_as_a_manual_listing_until_a_source_replaces_it()
    {
        var (db, _) = await RunAsync(new WorkbookBuilder().Row("Favorites", Fav(1001, price: 549900)).Build());
        var l = await db.SourceListings.SingleAsync();
        Assert.Equal((ListingSource.Manual, 549900m, Availability.Unknown), (l.Source, l.ListPrice, l.Availability));
    }

    [Fact]
    public async Task Address_is_split_into_parts()
    {
        var (db, _) = await RunAsync(new WorkbookBuilder().Row("Favorites", new() { ["MLS #"] = 1001, ["Address"] = "123 Main St Unit 4, Las Vegas, NV 89101", ["Name"] = "N" }).Build());
        var p = await db.Properties.SingleAsync();
        Assert.Equal(("123", "Main St", "4", "Las Vegas", "NV", "89101"), (p.StreetNumber, p.StreetName, p.UnitNumber, p.City, p.State, p.PostalCode));
    }

    [Fact]
    public async Task Row_without_an_mls_number_is_skipped_and_reported()
    {
        var (db, report) = await RunAsync(new WorkbookBuilder().Row("Favorites", new() { ["Address"] = "No Mls Ave", ["Name"] = "x" }).Build());
        Assert.Empty(db.Properties);
        Assert.Equal(1, report.Tab("Favorites").Skipped);
        Assert.Contains(report.Warnings, w => w.Contains("no MLS #"));
    }

    [Fact]
    public async Task A_home_on_an_active_tab_beats_the_same_home_on_the_removed_tab()
    {
        var data = new WorkbookBuilder().Row("Favorites", Fav(1001)).Row("Removed", new() { ["MLS #"] = 1001, ["My Status"] = "Pass", ["Name"] = "Nick" }).Build();
        var (db, report) = await RunAsync(data);
        Assert.Equal(Stage.NewCandidate, (await HouseholdAsync(db, "1001")).Stage);
        Assert.Equal(1, await db.HouseholdProperties.CountAsync());
        Assert.Contains(report.Warnings, w => w.Contains("also on the Favorites tab"));
    }

    [Fact]
    public async Task Long_nicknames_are_shortened_with_a_warning()
    {
        var (db, report) = await RunAsync(new WorkbookBuilder().Row("Favorites", Fav(1001, name: new string('n', 60))).Build());
        Assert.Equal(40, (await HouseholdAsync(db, "1001")).Nickname!.Length);
        Assert.Contains(report.Warnings, w => w.Contains("40 characters"));
    }

    [Fact]
    public async Task Running_twice_creates_nothing_new_and_keeps_changes_made_in_homey()
    {
        var data = new WorkbookBuilder().Row("Favorites", Fav(1001, rank: 2)).Build();
        var cs = await pg.NewDatabaseAsync();
        await using (var db1 = PostgresFixture.CreateContext(cs))
            await new SpreadsheetImporter(db1).ImportAsync(data, Options);

        await using (var edit = PostgresFixture.CreateContext(cs))
        {
            var h = await edit.HouseholdProperties.SingleAsync();
            h.Stage = Stage.WantToTour; h.Nickname = "Renamed in Homey";
            await edit.SaveChangesAsync();
        }

        await using var db2 = PostgresFixture.CreateContext(cs);
        var second = await new SpreadsheetImporter(db2).ImportAsync(data, Options);

        Assert.Equal(1, second.Tab("Favorites").AlreadyImported);
        Assert.Equal(0, second.HouseholdRowsCreated);
        var kept = await db2.HouseholdProperties.SingleAsync();
        Assert.Equal((Stage.WantToTour, "Renamed in Homey"), (kept.Stage, kept.Nickname));
        Assert.Equal(1, await db2.Members.CountAsync());
        Assert.Equal(1, await db2.StageHistories.CountAsync());
    }

    [Fact]
    public async Task Dry_run_reports_everything_and_saves_nothing()
    {
        var data = new WorkbookBuilder().Row("Favorites", Fav(1001, rank: 2, kitchen: "High")).Build();
        var cs = await pg.NewDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(cs);
        var report = await new SpreadsheetImporter(db).ImportAsync(data, new ImportOptions { BuyerName = "B", DryRun = true });

        Assert.True(report.DryRun);
        Assert.Equal(1, report.HouseholdRowsCreated);
        await using var check = PostgresFixture.CreateContext(cs);
        Assert.Empty(check.Properties);
        Assert.Empty(check.SearchProfiles);
    }

    [Fact]
    public async Task Report_text_has_counts_but_no_addresses_or_nicknames()
    {
        var (_, report) = await RunAsync(new WorkbookBuilder().Row("Favorites", Fav(1001, name: "Secret Nickname")).Build());
        var text = report.ToText();
        Assert.Contains("Favorites", text);
        Assert.DoesNotContain("Secret Nickname", text);
        Assert.DoesNotContain("Test St", text);
    }
}
