using Homey.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Homey.Data.Tests;

[Collection("postgres")]
public class SchemaTests(PostgresFixture pg)
{
    private static async Task<(SearchProfile Profile, Member Buyer, Property Home)> SeedAsync(HomeyDbContext db, string mls = "1000001")
    {
        var profile = new SearchProfile { Name = "Test search" };
        var buyer = new Member { DisplayName = "Buyer", Role = MemberRole.Buyer };
        profile.Members.Add(buyer);
        var home = new Property { MlsNumber = mls, StreetName = "Fixture", CreatedAt = DateTimeOffset.UtcNow };
        db.AddRange(profile, home);
        await db.SaveChangesAsync();
        return (profile, buyer, home);
    }

    private static async Task<string> ScalarAsync(HomeyDbContext db, string sql)
    {
        var conn = (NpgsqlConnection)db.Database.GetDbConnection();
        await conn.OpenAsync();
        try { return (await new NpgsqlCommand(sql, conn).ExecuteScalarAsync())?.ToString() ?? ""; }
        finally { await conn.CloseAsync(); }
    }

    private static async Task ExecAsync(HomeyDbContext db, string sql)
    {
        var conn = (NpgsqlConnection)db.Database.GetDbConnection();
        await conn.OpenAsync();
        try { await new NpgsqlCommand(sql, conn).ExecuteNonQueryAsync(); }
        finally { await conn.CloseAsync(); }
    }

    [Fact]
    public async Task All_migrations_apply_to_an_empty_database_and_model_matches()
    {
        await using var db = await pg.NewContextAsync();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public async Task Stage_is_stored_as_snake_case_text()
    {
        await using var db = await pg.NewContextAsync();
        var (profile, _, home) = await SeedAsync(db);
        db.HouseholdProperties.Add(new HouseholdProperty { SearchProfileId = profile.Id, PropertyId = home.Id, Stage = Stage.WantToTour, StageChangedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        Assert.Equal("want_to_tour", await ScalarAsync(db, "select stage from household_property"));
    }

    [Fact]
    public async Task Needs_review_is_stored_as_snake_case_text_and_accepted_by_the_database()
    {
        await using var db = await pg.NewContextAsync();
        var (profile, _, home) = await SeedAsync(db);
        db.HouseholdProperties.Add(new HouseholdProperty { SearchProfileId = profile.Id, PropertyId = home.Id, Stage = Stage.NeedsReview, StageChangedAt = DateTimeOffset.UtcNow });
        db.StageHistories.Add(new StageHistory { SearchProfileId = profile.Id, PropertyId = home.Id, FromStage = Stage.NewCandidate, ToStage = Stage.NeedsReview, At = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        Assert.Equal("needs_review", await ScalarAsync(db, "select stage from household_property"));
        Assert.Equal("needs_review", await ScalarAsync(db, "select to_stage from stage_history"));
    }

    [Fact]
    public async Task Database_rejects_a_stage_outside_the_enum()
    {
        await using var db = await pg.NewContextAsync();
        var (profile, _, home) = await SeedAsync(db);
        var sql = $"insert into household_property (search_profile_id, property_id, stage, stage_changed_at, pass_reasons) values ({profile.Id}, {home.Id}, 'bogus', now(), '{{}}')";
        var ex = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(db, sql));
        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
    }

    [Fact]
    public async Task Database_rejects_an_unknown_pass_reason()
    {
        await using var db = await pg.NewContextAsync();
        var (profile, _, home) = await SeedAsync(db);
        var sql = $"insert into household_property (search_profile_id, property_id, stage, stage_changed_at, pass_reasons) values ({profile.Id}, {home.Id}, 'passed', now(), '{{not_a_reason}}')";
        var ex = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(db, sql));
        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
    }

    [Fact]
    public async Task Pass_reasons_round_trip_as_an_array()
    {
        await using var db = await pg.NewContextAsync();
        var (profile, _, home) = await SeedAsync(db);
        db.HouseholdProperties.Add(new HouseholdProperty
        {
            SearchProfileId = profile.Id, PropertyId = home.Id, Stage = Stage.Passed, StageChangedAt = DateTimeOffset.UtcNow,
            PassReasons = [PassReasons.Price, PassReasons.HoaFees],
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        Assert.Equal([PassReasons.Price, PassReasons.HoaFees], (await db.HouseholdProperties.SingleAsync()).PassReasons);
    }

    [Fact]
    public async Task Mls_number_is_unique()
    {
        await using var db = await pg.NewContextAsync();
        await SeedAsync(db, "2000002");
        db.Properties.Add(new Property { MlsNumber = "2000002", CreatedAt = DateTimeOffset.UtcNow });
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.UniqueViolation, ((PostgresException)ex.InnerException!).SqlState);
    }

    [Fact]
    public async Task One_household_row_per_home()
    {
        await using var db = await pg.NewContextAsync();
        var (profile, _, home) = await SeedAsync(db);
        db.HouseholdProperties.Add(new HouseholdProperty { SearchProfileId = profile.Id, PropertyId = home.Id, StageChangedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        db.HouseholdProperties.Add(new HouseholdProperty { SearchProfileId = profile.Id, PropertyId = home.Id, StageChangedAt = DateTimeOffset.UtcNow });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task One_assessment_per_member_and_home()
    {
        await using var db = await pg.NewContextAsync();
        var (_, buyer, home) = await SeedAsync(db);
        db.Assessments.Add(new Assessment { MemberId = buyer.Id, PropertyId = home.Id, UpdatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        db.Assessments.Add(new Assessment { MemberId = buyer.Id, PropertyId = home.Id, UpdatedAt = DateTimeOffset.UtcNow });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Rating_values_use_low_med_high()
    {
        await using var db = await pg.NewContextAsync();
        var (profile, buyer, home) = await SeedAsync(db);
        var cat = new RatingCategory { SearchProfileId = profile.Id, Name = "Kitchen" };
        var assessment = new Assessment { MemberId = buyer.Id, PropertyId = home.Id, UpdatedAt = DateTimeOffset.UtcNow };
        db.AddRange(cat, assessment);
        await db.SaveChangesAsync();
        db.Ratings.Add(new Rating { AssessmentId = assessment.Id, CategoryId = cat.Id, Value = RatingValue.High, UpdatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        Assert.Equal("high", await ScalarAsync(db, "select value from rating"));
    }

    [Fact]
    public async Task Hoa_fee_frequency_and_uniqueness_are_enforced()
    {
        await using var db = await pg.NewContextAsync();
        var (_, _, home) = await SeedAsync(db);
        db.HoaFees.Add(new HoaFee { PropertyId = home.Id, Name = "Master", Amount = 76m, Frequency = FeeFrequency.Monthly, Source = FeeSource.OneHome });
        db.HoaFees.Add(new HoaFee { PropertyId = home.Id, Name = "Sub", Amount = 118m, Frequency = FeeFrequency.Quarterly, Source = FeeSource.OneHome });
        await db.SaveChangesAsync();

        db.HoaFees.Add(new HoaFee { PropertyId = home.Id, Name = "Master", Amount = 80m, Frequency = FeeFrequency.Monthly, Source = FeeSource.OneHome });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Negative_hoa_amount_is_rejected()
    {
        await using var db = await pg.NewContextAsync();
        var (_, _, home) = await SeedAsync(db);
        db.HoaFees.Add(new HoaFee { PropertyId = home.Id, Name = "Bad", Amount = -1m, Frequency = FeeFrequency.Monthly, Source = FeeSource.Manual });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Nickname_longer_than_40_characters_is_rejected()
    {
        await using var db = await pg.NewContextAsync();
        var (profile, _, home) = await SeedAsync(db);
        db.HouseholdProperties.Add(new HouseholdProperty { SearchProfileId = profile.Id, PropertyId = home.Id, Nickname = new string('x', 41), StageChangedAt = DateTimeOffset.UtcNow });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Concurrent_edits_to_one_household_row_do_not_silently_overwrite()
    {
        var cs = await pg.NewDatabaseAsync();
        await using var setup = PostgresFixture.CreateContext(cs);
        var (profile, _, home) = await SeedAsync(setup);
        setup.HouseholdProperties.Add(new HouseholdProperty { SearchProfileId = profile.Id, PropertyId = home.Id, Nickname = "start", StageChangedAt = DateTimeOffset.UtcNow });
        await setup.SaveChangesAsync();

        await using var a = PostgresFixture.CreateContext(cs);
        await using var b = PostgresFixture.CreateContext(cs);
        var rowA = await a.HouseholdProperties.SingleAsync();
        var rowB = await b.HouseholdProperties.SingleAsync();
        rowA.Nickname = "from A";
        await a.SaveChangesAsync();
        rowB.Nickname = "from B";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => b.SaveChangesAsync());
    }

    [Fact]
    public async Task A_property_with_a_household_decision_cannot_be_deleted()
    {
        await using var db = await pg.NewContextAsync();
        var (profile, _, home) = await SeedAsync(db);
        db.HouseholdProperties.Add(new HouseholdProperty { SearchProfileId = profile.Id, PropertyId = home.Id, StageChangedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(db, $"delete from property where id = {home.Id}"));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, ex.SqlState);
    }

    [Fact]
    public async Task Deleting_a_property_with_no_decision_removes_its_fees()
    {
        await using var db = await pg.NewContextAsync();
        var (_, _, home) = await SeedAsync(db);
        db.HoaFees.Add(new HoaFee { PropertyId = home.Id, Name = "HOA", Amount = 10m, Frequency = FeeFrequency.Monthly, Source = FeeSource.Manual });
        await db.SaveChangesAsync();

        await ExecAsync(db, $"delete from property where id = {home.Id}");
        Assert.Equal("0", await ScalarAsync(db, "select count(*) from hoa_fee"));
    }

    [Fact]
    public async Task Listing_availability_and_events_are_written_independently_of_stage()
    {
        await using var db = await pg.NewContextAsync();
        var (profile, _, home) = await SeedAsync(db);
        db.HouseholdProperties.Add(new HouseholdProperty { SearchProfileId = profile.Id, PropertyId = home.Id, Stage = Stage.WantToTour, StageChangedAt = DateTimeOffset.UtcNow });
        var listing = new SourceListing { PropertyId = home.Id, Source = ListingSource.OneHome, SourceKey = "abc", Availability = Availability.Active, FirstSeenAt = DateTimeOffset.UtcNow, LastSeenAt = DateTimeOffset.UtcNow };
        db.SourceListings.Add(listing);
        await db.SaveChangesAsync();

        listing.Availability = Availability.Pending;
        db.ChangeEvents.Add(new ChangeEvent { PropertyId = home.Id, SourceListingId = listing.Id, Kind = ChangeEventKind.AvailabilityChange, DetectedAt = DateTimeOffset.UtcNow, OldValue = "active", NewValue = "pending" });
        await db.SaveChangesAsync();

        Assert.Equal("pending", await ScalarAsync(db, "select availability from source_listing"));
        Assert.Equal("want_to_tour", await ScalarAsync(db, "select stage from household_property"));
    }

    [Fact]
    public async Task A_members_email_is_unique_and_may_be_absent_for_several_members()
    {
        await using var db = await pg.NewContextAsync();
        var profile = new SearchProfile { Name = "P" };
        db.SearchProfiles.Add(profile);
        await db.SaveChangesAsync();
        db.Members.AddRange(
            new Member { SearchProfileId = profile.Id, DisplayName = "A", Role = MemberRole.Buyer, Email = "a@example.invalid" },
            new Member { SearchProfileId = profile.Id, DisplayName = "No email 1", Role = MemberRole.Buyer },
            new Member { SearchProfileId = profile.Id, DisplayName = "No email 2", Role = MemberRole.Agent });
        await db.SaveChangesAsync();

        db.Members.Add(new Member { SearchProfileId = profile.Id, DisplayName = "Dupe", Role = MemberRole.Buyer, Email = "a@example.invalid" });
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.UniqueViolation, ((PostgresException)ex.InnerException!).SqlState);
    }

    [Fact]
    public async Task The_database_refuses_an_email_that_is_not_lower_case()
    {
        await using var db = await pg.NewContextAsync();
        var profile = new SearchProfile { Name = "P" };
        db.SearchProfiles.Add(profile);
        await db.SaveChangesAsync();
        db.Members.Add(new Member { SearchProfileId = profile.Id, DisplayName = "Loud", Role = MemberRole.Buyer, Email = "Loud@Example.invalid" });
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.CheckViolation, ((PostgresException)ex.InnerException!).SqlState);
    }
}

