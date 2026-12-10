using Homey.Connectors.OneHome;
using Homey.Data;
using Homey.Sync;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Availability = Homey.Connectors.OneHome.Availability;
using DataAvailability = Homey.Data.Availability;
using FeeFrequency = Homey.Connectors.OneHome.FeeFrequency;
using ListingSnapshot = Homey.Connectors.OneHome.ListingSnapshot;
using HoaFee = Homey.Data.HoaFee;
using ChangeEvent = Homey.Connectors.OneHome.ChangeEvent;
using DataFeeFrequency = Homey.Data.FeeFrequency;

namespace Homey.Sync.Tests;

[Collection("postgres")]
public class SyncRunnerTests(PostgresFixture pg)
{
    private sealed record Rig(string Cs, FakeOneHome Client, TestClock Clock, SyncOptions Options)
    {
        public HomeyDbContext Db() => PostgresFixture.CreateContext(Cs);
        public async Task<SyncResult> RunAsync(SyncTrigger trigger = SyncTrigger.Daily)
        {
            await using var db = Db();
            return await new SyncRunner(db, Client, Options, Clock).RunAsync(trigger);
        }
    }

    private async Task<Rig> NewRigAsync(Action<SyncOptions>? tweak = null)
    {
        var options = new SyncOptions();
        tweak?.Invoke(options);
        return new Rig(await pg.NewDatabaseAsync(), new FakeOneHome(), new TestClock(Make.T0), options);
    }

    private static void Add(Rig rig, ListingSnapshot card, ListingDetailInfo? detail = null)
    {
        rig.Client.Favorites.Add(card);
        rig.Client.Details[card.Id] = detail ?? Make.Detail(card.MlsNumber, card.ListPrice ?? 0, card.Availability, card.LastChange, card.LastChangeAt, card.PreviousListPrice);
    }

    /// <summary>A home the household already tracks (as the spreadsheet import leaves it), with a manual price.</summary>
    private static async Task<Property> ImportedAsync(Rig rig, string mls, Stage stage, decimal manualPrice = 500000m)
    {
        await using var db = rig.Db();
        var profile = await db.SearchProfiles.FirstOrDefaultAsync() ?? db.SearchProfiles.Add(new SearchProfile { Name = "P" }).Entity;
        var home = new Property { MlsNumber = mls, StreetNumber = "100", StreetName = "Fixture", CreatedAt = Make.T0.AddDays(-1) };
        db.Properties.Add(home);
        await db.SaveChangesAsync();
        db.HouseholdProperties.Add(new HouseholdProperty { SearchProfileId = profile.Id, PropertyId = home.Id, Stage = stage, StageChangedAt = Make.T0.AddDays(-1) });
        db.SourceListings.Add(new SourceListing { PropertyId = home.Id, Source = ListingSource.Manual, SourceKey = mls, ListPrice = manualPrice, FirstSeenAt = Make.T0.AddDays(-1), LastSeenAt = Make.T0.AddDays(-1) });
        await db.SaveChangesAsync();
        return home;
    }

    // ---------- discovery ----------

    [Fact]
    public async Task A_new_favorite_creates_the_home_listing_snapshot_and_event_but_no_household_decision()
    {
        var rig = await NewRigAsync();
        Add(rig, Make.Card("A1"), Make.Detail("A1", fees: [Make.Fee("Master", 76m, FeeFrequency.Monthly), Make.Fee(null, 118m, FeeFrequency.Quarterly)]));

        var result = await rig.RunAsync();

        Assert.Equal(SyncOutcome.Succeeded, result.Outcome);
        await using var db = rig.Db();
        var home = await db.Properties.SingleAsync();
        Assert.Equal(("A1", "Fixture", "Las Vegas"), (home.MlsNumber, home.StreetName, home.City));
        var listing = await db.SourceListings.SingleAsync();
        Assert.Equal((ListingSource.OneHome, "id-A1", true, DataAvailability.Active, 500000m), (listing.Source, listing.SourceKey, listing.IsFavorite, listing.Availability, listing.ListPrice));
        Assert.Equal(3000m, listing.TaxAnnualAmount);
        Assert.Equal(ChangeEventKind.Favorited, (await db.ChangeEvents.SingleAsync()).Kind);
        Assert.Single(db.ListingSnapshots);
        Assert.Empty(db.HouseholdProperties); // sync never writes people's decisions
        Assert.Equal(2, await db.HoaFees.CountAsync());
    }

    [Fact]
    public async Task A_favorite_that_matches_an_imported_home_links_to_it_without_noise_or_stage_change()
    {
        var rig = await NewRigAsync();
        await ImportedAsync(rig, "B1", Stage.WantToTour, manualPrice: 480000m); // spreadsheet price differs from today's
        Add(rig, Make.Card("B1", price: 450000m));

        await rig.RunAsync();

        await using var db = rig.Db();
        Assert.Equal(1, await db.Properties.CountAsync());
        var oh = await db.SourceListings.SingleAsync(l => l.Source == ListingSource.OneHome);
        Assert.Equal(450000m, oh.ListPrice);
        Assert.Empty(db.ChangeEvents);                       // the sheet price was only a stale baseline
        Assert.Equal(Stage.WantToTour, (await db.HouseholdProperties.SingleAsync()).Stage);
    }

    // ---------- change detection ----------

    [Fact]
    public async Task A_price_drop_is_an_event_and_a_new_snapshot()
    {
        var rig = await NewRigAsync();
        Add(rig, Make.Card("C1", price: 500000m));
        await rig.RunAsync();

        rig.Clock.Advance(TimeSpan.FromDays(1));
        rig.Client.Favorites = [Make.Card("C1", price: 485000m, change: ChangeEvent.PriceChange, at: rig.Clock.Now, previous: 500000m)];
        rig.Client.Details["id-C1"] = Make.Detail("C1", 485000m, change: ChangeEvent.PriceChange, at: rig.Clock.Now, previous: 500000m);
        var result = await rig.RunAsync();

        await using var db = rig.Db();
        var ev = await db.ChangeEvents.SingleAsync(e => e.Kind == ChangeEventKind.PriceChange);
        Assert.Equal(("500000.00", "485000.00"), (ev.OldValue, ev.NewValue));
        Assert.Equal(485000m, (await db.SourceListings.SingleAsync()).ListPrice);
        Assert.Equal(2, await db.ListingSnapshots.CountAsync());
        Assert.Equal(1, result.HomesChanged);
    }

    [Fact]
    public async Task Going_pending_is_an_availability_event_and_never_changes_the_stage()
    {
        var rig = await NewRigAsync();
        await ImportedAsync(rig, "D1", Stage.WantToTour);
        Add(rig, Make.Card("D1"));
        await rig.RunAsync();

        rig.Clock.Advance(TimeSpan.FromDays(1));
        rig.Client.Favorites = [Make.Card("D1", avail: Availability.Pending, change: ChangeEvent.Pending, at: rig.Clock.Now)];
        rig.Client.Details["id-D1"] = Make.Detail("D1", avail: Availability.Pending, change: ChangeEvent.Pending, at: rig.Clock.Now);
        await rig.RunAsync();

        await using var db = rig.Db();
        var ev = await db.ChangeEvents.SingleAsync(e => e.Kind == ChangeEventKind.AvailabilityChange);
        Assert.Equal(("active", "pending"), (ev.OldValue, ev.NewValue));
        Assert.Equal(DataAvailability.Pending, (await db.SourceListings.SingleAsync(l => l.Source == ListingSource.OneHome)).Availability);
        Assert.Equal(Stage.WantToTour, (await db.HouseholdProperties.SingleAsync()).Stage);
    }

    [Fact]
    public async Task Back_on_market_is_reported_once_per_event()
    {
        var rig = await NewRigAsync();
        Add(rig, Make.Card("E1"));
        await rig.RunAsync();

        rig.Clock.Advance(TimeSpan.FromDays(1));
        var relist = Make.Card("E1", change: ChangeEvent.BackOnMarket, at: rig.Clock.Now);
        rig.Client.Favorites = [relist];
        rig.Client.Details["id-E1"] = Make.Detail("E1", change: ChangeEvent.BackOnMarket, at: rig.Clock.Now);
        await rig.RunAsync();
        rig.Clock.Advance(TimeSpan.FromDays(1));
        await rig.RunAsync(); // same event still reported by OneHome

        await using var db = rig.Db();
        Assert.Equal(1, await db.ChangeEvents.CountAsync(e => e.Kind == ChangeEventKind.BackOnMarket));
    }

    [Fact]
    public async Task An_unchanged_run_writes_a_snapshot_but_no_events()
    {
        var rig = await NewRigAsync();
        Add(rig, Make.Card("F1"));
        await rig.RunAsync();
        var eventsAfterFirst = await rig.Db().ChangeEvents.CountAsync();

        rig.Clock.Advance(TimeSpan.FromDays(1));
        var result = await rig.RunAsync();

        await using var db = rig.Db();
        Assert.Equal(eventsAfterFirst, await db.ChangeEvents.CountAsync());
        Assert.Equal(2, await db.ListingSnapshots.CountAsync());
        Assert.Equal(0, result.HomesChanged);
    }

    // ---------- un-hearting and tracking ----------

    [Fact]
    public async Task Un_hearting_is_an_event_and_never_changes_the_stage()
    {
        var rig = await NewRigAsync();
        await ImportedAsync(rig, "G1", Stage.TouredCandidate);
        Add(rig, Make.Card("G1"));
        await rig.RunAsync();

        rig.Clock.Advance(TimeSpan.FromDays(1));
        rig.Client.Favorites = [];
        await rig.RunAsync();

        await using var db = rig.Db();
        Assert.False((await db.SourceListings.SingleAsync(l => l.Source == ListingSource.OneHome)).IsFavorite);
        Assert.Equal(1, await db.ChangeEvents.CountAsync(e => e.Kind == ChangeEventKind.Unfavorited));
        Assert.Equal(Stage.TouredCandidate, (await db.HouseholdProperties.SingleAsync()).Stage);
    }

    [Fact]
    public async Task A_tracked_home_that_is_no_longer_a_favorite_is_still_refreshed_by_detail()
    {
        var rig = await NewRigAsync();
        await ImportedAsync(rig, "H1", Stage.TouredCandidate);
        Add(rig, Make.Card("H1"));
        await rig.RunAsync();

        rig.Clock.Advance(TimeSpan.FromDays(1));
        rig.Client.Favorites = [];
        rig.Client.Details["id-H1"] = Make.Detail("H1", avail: Availability.ActiveUnderContract, change: ChangeEvent.ActiveUnderContract, at: rig.Clock.Now);
        rig.Client.DetailCalls.Clear();
        await rig.RunAsync();

        Assert.Equal(["id-H1"], rig.Client.DetailCalls);
        await using var db = rig.Db();
        Assert.Equal(DataAvailability.ActiveUnderContract, (await db.SourceListings.SingleAsync(l => l.Source == ListingSource.OneHome)).Availability);
        Assert.Contains(await db.ChangeEvents.ToListAsync(), e => e.Kind == ChangeEventKind.AvailabilityChange && e.NewValue == "active_under_contract");
    }

    [Fact]
    public async Task Passed_homes_are_not_refreshed_by_detail()
    {
        var rig = await NewRigAsync();
        await ImportedAsync(rig, "I1", Stage.Passed);
        Add(rig, Make.Card("I1"));
        await rig.RunAsync(); // first sight of a favorite reads detail only if the home is not passed
        Assert.Empty(rig.Client.DetailCalls);

        rig.Clock.Advance(TimeSpan.FromDays(30));
        rig.Client.Favorites = [];
        await rig.RunAsync();
        Assert.Empty(rig.Client.DetailCalls);
    }

    [Fact]
    public async Task Detail_is_not_re_read_for_an_unchanged_favorite_until_it_goes_stale()
    {
        var rig = await NewRigAsync(o => o.DetailRefreshDays = 7);
        Add(rig, Make.Card("J1"));
        await rig.RunAsync();
        Assert.Single(rig.Client.DetailCalls);

        rig.Clock.Advance(TimeSpan.FromDays(2));
        await rig.RunAsync();
        Assert.Single(rig.Client.DetailCalls); // still fresh

        rig.Clock.Advance(TimeSpan.FromDays(6));
        await rig.RunAsync();
        Assert.Equal(2, rig.Client.DetailCalls.Count); // 8 days old
    }

    [Fact]
    public async Task A_changed_card_forces_a_detail_read_even_when_the_detail_is_fresh()
    {
        var rig = await NewRigAsync();
        Add(rig, Make.Card("K1", price: 500000m));
        await rig.RunAsync();

        rig.Clock.Advance(TimeSpan.FromDays(1));
        rig.Client.Favorites = [Make.Card("K1", price: 490000m, change: ChangeEvent.PriceChange, at: rig.Clock.Now, previous: 500000m)];
        rig.Client.Details["id-K1"] = Make.Detail("K1", 490000m, change: ChangeEvent.PriceChange, at: rig.Clock.Now, previous: 500000m);
        await rig.RunAsync();

        Assert.Equal(2, rig.Client.DetailCalls.Count);
    }

    // ---------- HOA ----------

    [Fact]
    public async Task Onehome_fee_set_is_replaced_but_imported_fees_are_left_alone()
    {
        var rig = await NewRigAsync(o => o.DetailRefreshDays = 0);
        var home = await ImportedAsync(rig, "L1", Stage.NewCandidate);
        await using (var db = rig.Db())
        {
            db.HoaFees.Add(new HoaFee { PropertyId = home.Id, Name = "HOA (imported)", Amount = 173m, Frequency = DataFeeFrequency.Monthly, Source = FeeSource.Manual });
            await db.SaveChangesAsync();
        }
        Add(rig, Make.Card("L1"), Make.Detail("L1", fees: [Make.Fee("Master", 76m, FeeFrequency.Monthly), Make.Fee("Sub", 118m, FeeFrequency.Quarterly)]));
        await rig.RunAsync();

        rig.Clock.Advance(TimeSpan.FromDays(1));
        rig.Client.Details["id-L1"] = Make.Detail("L1", fees: [Make.Fee("Master", 80m, FeeFrequency.Monthly)]); // Sub went away, Master changed
        await rig.RunAsync();

        await using var check = rig.Db();
        var fees = await check.HoaFees.OrderBy(f => f.Name).ToListAsync();
        Assert.Equal(["HOA (imported)", "Master"], fees.Select(f => f.Name));
        Assert.Equal(80m, fees.Single(f => f.Name == "Master").Amount);
        Assert.Equal(FeeSource.Manual, fees.Single(f => f.Name == "HOA (imported)").Source);
    }

    [Fact]
    public async Task Unnamed_fees_get_stable_names_and_the_snapshot_records_the_monthly_equivalent()
    {
        var rig = await NewRigAsync();
        Add(rig, Make.Card("M1"), Make.Detail("M1", fees: [Make.Fee("Master", 76m, FeeFrequency.Monthly), Make.Fee(null, 118m, FeeFrequency.Quarterly), Make.Fee(null, 160m, FeeFrequency.Quarterly)]));
        await rig.RunAsync();

        await using var db = rig.Db();
        Assert.Equal(["HOA 2", "HOA 3", "Master"], (await db.HoaFees.OrderBy(f => f.Name).ToListAsync()).Select(f => f.Name));
        Assert.Equal(168.67m, Math.Round((await db.ListingSnapshots.SingleAsync()).HoaMonthlyEquivalent!.Value, 2));
    }

    // ---------- run safety ----------

    [Fact]
    public async Task Every_run_is_recorded_with_its_trigger_and_counts()
    {
        var rig = await NewRigAsync();
        Add(rig, Make.Card("N1"));
        var result = await rig.RunAsync(SyncTrigger.Cli);

        await using var db = rig.Db();
        var run = await db.SyncRuns.SingleAsync();
        Assert.Equal((SyncTrigger.Cli, SyncStatus.Succeeded, 1, 1), (run.Trigger, run.Status, run.HomesChecked, run.HomesChanged));
        Assert.NotNull(run.FinishedAt);
        Assert.Equal(run.Id, result.RunId);
    }

    [Fact]
    public async Task A_second_run_while_one_is_in_progress_is_refused()
    {
        var rig = await NewRigAsync();
        Add(rig, Make.Card("O1"));

        await using var holder = new NpgsqlConnection(rig.Cs);
        await holder.OpenAsync();
        await using (var cmd = new NpgsqlCommand($"select pg_advisory_lock({SyncRunner.AdvisoryLockKey})", holder)) await cmd.ExecuteNonQueryAsync();

        var result = await rig.RunAsync();

        Assert.Equal(SyncOutcome.AlreadyRunning, result.Outcome);
        Assert.Empty(rig.Db().SyncRuns);
        Assert.Empty(rig.Client.DetailCalls);
    }

    [Fact]
    public async Task The_lock_is_released_after_a_run_so_the_next_one_can_start()
    {
        var rig = await NewRigAsync();
        Add(rig, Make.Card("P1"));
        Assert.Equal(SyncOutcome.Succeeded, (await rig.RunAsync()).Outcome);
        Assert.Equal(SyncOutcome.Succeeded, (await rig.RunAsync()).Outcome);
    }

    [Fact]
    public async Task Manual_runs_are_throttled_but_daily_runs_are_not()
    {
        var rig = await NewRigAsync(o => o.MinManualInterval = TimeSpan.FromMinutes(5));
        Add(rig, Make.Card("Q1"));
        Assert.Equal(SyncOutcome.Succeeded, (await rig.RunAsync(SyncTrigger.Manual)).Outcome);

        rig.Clock.Advance(TimeSpan.FromMinutes(2));
        var throttled = await rig.RunAsync(SyncTrigger.Manual);
        Assert.Equal(SyncOutcome.Throttled, throttled.Outcome);
        Assert.Equal(TimeSpan.FromMinutes(3), throttled.RetryAfter);

        Assert.Equal(SyncOutcome.Succeeded, (await rig.RunAsync(SyncTrigger.Daily)).Outcome);

        rig.Clock.Advance(TimeSpan.FromMinutes(6));
        Assert.Equal(SyncOutcome.Succeeded, (await rig.RunAsync(SyncTrigger.Manual)).Outcome);
    }

    [Fact]
    public async Task An_expired_link_ends_the_run_as_needs_new_link_with_a_safe_message()
    {
        var rig = await NewRigAsync();
        rig.Client.ThrowOnFavorites = new OneHomeAuthException("OneHome did not accept the link (HTTP 400). Ask the agent for a new link.");
        var result = await rig.RunAsync();

        Assert.Equal(SyncOutcome.NeedsNewLink, result.Outcome);
        await using var db = rig.Db();
        var run = await db.SyncRuns.SingleAsync();
        Assert.Equal(SyncStatus.NeedsNewLink, run.Status);
        Assert.Contains("new link", run.Error);
        Assert.NotNull(run.FinishedAt);
    }

    [Fact]
    public async Task A_block_is_recorded_as_blocked_and_nothing_is_retried()
    {
        var rig = await NewRigAsync();
        rig.Client.ThrowOnFavorites = new OneHomeBlockedException("OneHome blocked or rate-limited the request (HTTP 429). Stop and check before retrying.");
        var result = await rig.RunAsync();
        Assert.Equal(SyncOutcome.Blocked, result.Outcome);
        Assert.Equal(SyncStatus.Blocked, (await rig.Db().SyncRuns.SingleAsync()).Status);
    }

    [Fact]
    public async Task Schema_drift_is_recorded_as_schema_drift()
    {
        var rig = await NewRigAsync();
        rig.Client.ThrowOnFavorites = new OneHomeSchemaException("OneHome schema no longer matches our query: Field 'X' is undefined");
        var result = await rig.RunAsync();
        Assert.Equal(SyncOutcome.SchemaDrift, result.Outcome);
        Assert.Equal(SyncStatus.SchemaDrift, (await rig.Db().SyncRuns.SingleAsync()).Status);
    }

    [Fact]
    public async Task A_run_that_fails_part_way_leaves_no_partial_data_behind_only_the_failed_run_record()
    {
        var rig = await NewRigAsync();
        await ImportedAsync(rig, "B1", Stage.WantToTour);
        Add(rig, Make.Card("A1"));                 // handled first: would create a home, listing, snapshot and event
        rig.Client.Favorites.Add(Make.Card("B1")); // tracked and new to OneHome, so its detail is read: not scripted, so the read fails

        var result = await rig.RunAsync();

        Assert.Equal(SyncOutcome.Failed, result.Outcome);
        await using var db = rig.Db();
        Assert.Equal(["B1"], await db.Properties.Select(p => p.MlsNumber).ToListAsync());
        Assert.Empty(db.SourceListings.Where(l => l.Source == ListingSource.OneHome));
        Assert.Empty(db.ListingSnapshots);
        Assert.Empty(db.ChangeEvents);
        var run = await db.SyncRuns.SingleAsync();
        Assert.Equal(SyncStatus.Failed, run.Status);
        Assert.Equal((0, 0, 0), (run.HomesChecked, run.HomesChanged, run.EventsWritten)); // nothing is claimed that was rolled back
        Assert.Equal((0, 0), (result.HomesChecked, result.EventsWritten));

        // The next healthy run starts clean and finds both homes.
        rig.Client.Details["id-B1"] = Make.Detail("B1");
        Assert.Equal(SyncOutcome.Succeeded, (await rig.RunAsync()).Outcome);
        await using var after = rig.Db();
        Assert.Equal(2, await after.Properties.CountAsync());
    }

    [Fact]
    public async Task An_unexpected_error_is_recorded_as_failed_and_the_lock_is_still_released()
    {
        var rig = await NewRigAsync();
        rig.Client.ThrowOnFavorites = new InvalidOperationException("boom");
        Assert.Equal(SyncOutcome.Failed, (await rig.RunAsync()).Outcome);

        rig.Client.ThrowOnFavorites = null;
        Assert.Equal(SyncOutcome.Succeeded, (await rig.RunAsync()).Outcome);
    }

    private static readonly byte[] Jpeg1 = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];
    private static readonly byte[] Jpeg2 = [0xFF, 0xD8, 0xFF, 0xE0, 9, 9, 9, 9];

    [Fact]
    public async Task A_new_favorites_first_photo_is_downloaded_after_the_pass_and_kept_with_its_key()
    {
        var rig = await NewRigAsync();
        Add(rig, Make.Card("P1", photo: new ListingPhoto("k1", "https://api.cotality.com/p/one")));
        rig.Client.Photos["https://api.cotality.com/p/one"] = new PhotoData(Jpeg1, "image/jpeg");

        var result = await rig.RunAsync();

        Assert.Equal(SyncOutcome.Succeeded, result.Outcome);
        await using var db = rig.Db();
        var photo = await db.PropertyPhotos.SingleAsync();
        Assert.Equal(("k1", "image/jpeg"), (photo.MediaKey, photo.ContentType));
        Assert.Equal(Jpeg1, photo.Bytes);
    }

    [Fact]
    public async Task The_same_photo_is_not_downloaded_again_even_though_its_link_changes_every_time()
    {
        var rig = await NewRigAsync();
        Add(rig, Make.Card("P1", photo: new ListingPhoto("k1", "https://api.cotality.com/p/first-link")));
        rig.Client.Photos["https://api.cotality.com/p/first-link"] = new PhotoData(Jpeg1, "image/jpeg");
        await rig.RunAsync();
        rig.Clock.Advance(TimeSpan.FromDays(1));
        rig.Client.Favorites[0] = Make.Card("P1", photo: new ListingPhoto("k1", "https://api.cotality.com/p/second-link"));

        await rig.RunAsync();

        Assert.Equal(["https://api.cotality.com/p/first-link"], rig.Client.PhotoCalls);
    }

    [Fact]
    public async Task A_new_first_photo_replaces_the_old_copy()
    {
        var rig = await NewRigAsync();
        Add(rig, Make.Card("P1", photo: new ListingPhoto("k1", "https://api.cotality.com/p/one")));
        rig.Client.Photos["https://api.cotality.com/p/one"] = new PhotoData(Jpeg1, "image/jpeg");
        await rig.RunAsync();
        rig.Clock.Advance(TimeSpan.FromDays(1));
        rig.Client.Favorites[0] = Make.Card("P1", photo: new ListingPhoto("k2", "https://api.cotality.com/p/two"));
        rig.Client.Photos["https://api.cotality.com/p/two"] = new PhotoData(Jpeg2, "image/jpeg");

        await rig.RunAsync();

        await using var db = rig.Db();
        var photo = await db.PropertyPhotos.SingleAsync();
        Assert.Equal("k2", photo.MediaKey);
        Assert.Equal(Jpeg2, photo.Bytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_photo_that_cannot_be_kept_never_fails_the_sync_it_only_counts_as_a_warning(bool throws)
    {
        var rig = await NewRigAsync();
        Add(rig, Make.Card("P1", photo: new ListingPhoto("k1", "https://api.cotality.com/p/one")));
        if (throws) rig.Client.ThrowOnPhoto = new HttpRequestException("down");   // otherwise the fake refuses the download (null)

        var result = await rig.RunAsync();

        Assert.Equal(SyncOutcome.Succeeded, result.Outcome);
        await using var db = rig.Db();
        Assert.Empty(db.PropertyPhotos);
        Assert.Equal(1, (await db.SyncRuns.SingleAsync()).Warnings);
        Assert.Single(db.ListingSnapshots);   // the home itself was still recorded
    }

    [Fact]
    public async Task No_more_than_the_per_run_limit_of_photos_are_fetched_and_the_rest_wait_for_the_next_run()
    {
        var rig = await NewRigAsync(o => o.MaxPhotosPerRun = 2);
        foreach (var n in new[] { "A", "B", "C" })
        {
            Add(rig, Make.Card(n, photo: new ListingPhoto("k" + n, "https://api.cotality.com/p/" + n)));
            rig.Client.Photos["https://api.cotality.com/p/" + n] = new PhotoData(Jpeg1, "image/jpeg");
        }

        await rig.RunAsync();
        await using (var db = rig.Db()) Assert.Equal(2, await db.PropertyPhotos.CountAsync());
        rig.Clock.Advance(TimeSpan.FromDays(1));
        await rig.RunAsync();

        await using var db2 = rig.Db();
        Assert.Equal(3, await db2.PropertyPhotos.CountAsync());
    }

    [Fact]
    public async Task A_sync_that_is_stopped_part_way_keeps_nothing_and_its_record_does_not_stay_running()
    {
        var rig = await NewRigAsync();
        Add(rig, Make.Card("S1"));
        var reached = new TaskCompletionSource();
        rig.Client.BeforeFavorites = async ct => { reached.SetResult(); await Task.Delay(Timeout.Infinite, ct); };
        using var stop = new CancellationTokenSource();

        SyncResult result;
        await using (var db = rig.Db())
        {
            var running = new SyncRunner(db, rig.Client, rig.Options, rig.Clock).RunAsync(SyncTrigger.Manual, stop.Token);
            await reached.Task;
            stop.Cancel();
            result = await running;
        }

        Assert.Equal(SyncOutcome.Failed, result.Outcome);
        Assert.Contains("Stopped", result.Message);
        await using var check = rig.Db();
        var run = await check.SyncRuns.SingleAsync();
        Assert.Equal(SyncStatus.Failed, run.Status);
        Assert.NotNull(run.FinishedAt);
        Assert.Contains("Stopped", run.Error);
        Assert.Empty(check.Properties);                      // nothing half-done was kept

        // and the lock was let go, so the next sync can run
        rig.Client.BeforeFavorites = null;
        Assert.Equal(SyncOutcome.Succeeded, (await rig.RunAsync()).Outcome);
    }

    [Fact]
    public async Task A_timeout_talking_to_onehome_is_an_ordinary_failure_not_a_stop()
    {
        var rig = await NewRigAsync();
        Add(rig, Make.Card("S2"));
        rig.Client.BeforeFavorites = _ => throw new TaskCanceledException("The request was canceled due to timeout.");

        var result = await rig.RunAsync();

        Assert.Equal(SyncOutcome.Failed, result.Outcome);
        Assert.DoesNotContain("Stopped", result.Message);
        Assert.Contains("TaskCanceledException", result.Message);
        await using var db = rig.Db();
        Assert.Equal(SyncStatus.Failed, (await db.SyncRuns.SingleAsync()).Status);
    }

    [Fact]
    public async Task A_run_left_marked_running_by_a_stopped_program_is_closed_by_the_next_sync()
    {
        var rig = await NewRigAsync();
        await using (var db = rig.Db())
        {
            db.SyncRuns.Add(new SyncRun { Trigger = SyncTrigger.Manual, StartedAt = Make.T0.AddHours(-3), Status = SyncStatus.Running });
            await db.SaveChangesAsync();
        }
        Add(rig, Make.Card("S3"));

        var result = await rig.RunAsync();

        Assert.Equal(SyncOutcome.Succeeded, result.Outcome);
        await using var check = rig.Db();
        var runs = await check.SyncRuns.OrderBy(r => r.Id).ToListAsync();
        Assert.Equal(2, runs.Count);
        Assert.Equal(SyncStatus.Failed, runs[0].Status);
        Assert.NotNull(runs[0].FinishedAt);
        Assert.Contains("Interrupted", runs[0].Error);
        Assert.Equal(SyncStatus.Succeeded, runs[1].Status);
        Assert.DoesNotContain(runs, r => r.Status == SyncStatus.Running);
    }

    [Fact]
    public async Task A_homes_location_is_saved_on_the_property()
    {
        var rig = await NewRigAsync();
        Add(rig, Make.Card("L1", location: new GeoPoint(36.19876, -115.31234)));

        await rig.RunAsync();

        await using var db = rig.Db();
        var home = await db.Properties.SingleAsync();
        Assert.Equal((36.19876, -115.31234), (home.Latitude, home.Longitude));
    }

    [Fact]
    public async Task A_corrected_location_replaces_the_old_one_but_a_missing_one_never_erases_it_and_neither_counts_as_a_change()
    {
        var rig = await NewRigAsync();
        Add(rig, Make.Card("L1", location: new GeoPoint(36.1, -115.1)));
        await rig.RunAsync();
        rig.Clock.Advance(TimeSpan.FromDays(1));

        rig.Client.Favorites[0] = Make.Card("L1", location: new GeoPoint(36.2, -115.2));
        var corrected = await rig.RunAsync();
        rig.Clock.Advance(TimeSpan.FromDays(1));
        rig.Client.Favorites[0] = Make.Card("L1", location: null);
        var missing = await rig.RunAsync();

        await using var db = rig.Db();
        var home = await db.Properties.SingleAsync();
        Assert.Equal((36.2, -115.2), (home.Latitude, home.Longitude));
        Assert.Equal((0, 0), (corrected.EventsWritten, missing.EventsWritten));
        Assert.Equal(1, await db.ChangeEvents.CountAsync());   // only the original "favorited"
    }

    [Fact]
    public async Task A_homes_size_is_saved_and_replaces_a_stale_value_but_a_missing_one_never_erases_it_and_none_counts_as_a_change()
    {
        var rig = await NewRigAsync();
        Add(rig, Make.Card("F1", facts: new HomeFacts(3, 2.5m, 1800)));
        await rig.RunAsync();
        await using (var db0 = rig.Db())
        {
            var first = await db0.Properties.SingleAsync();
            Assert.Equal((3m, 2.5m, 1800), (first.Beds, first.Baths, first.SquareFeet));
        }
        rig.Clock.Advance(TimeSpan.FromDays(1));
        rig.Client.Favorites[0] = Make.Card("F1", facts: new HomeFacts(4, 3m, 2262));
        var changed = await rig.RunAsync();
        rig.Clock.Advance(TimeSpan.FromDays(1));
        rig.Client.Favorites[0] = Make.Card("F1", facts: new HomeFacts(null, null, null));
        var missing = await rig.RunAsync();
        rig.Clock.Advance(TimeSpan.FromDays(1));
        rig.Client.Favorites[0] = Make.Card("F1");
        await rig.RunAsync();

        await using var db = rig.Db();
        var home = await db.Properties.SingleAsync();
        Assert.Equal((4m, 3m, 2262), (home.Beds, home.Baths, home.SquareFeet));
        Assert.Equal((0, 0), (changed.EventsWritten, missing.EventsWritten));
        Assert.Equal(1, await db.ChangeEvents.CountAsync());
    }

    [Fact]
    public async Task A_homes_subdivision_and_list_day_are_saved_replaced_when_corrected_and_never_erased_by_a_missing_one()
    {
        var rig = await NewRigAsync();
        Add(rig, Make.Card("D1", subdivision: "Mesa Park", listedOn: new DateOnly(2026, 11, 20)));
        var first = await rig.RunAsync();
        rig.Clock.Advance(TimeSpan.FromDays(1));
        rig.Client.Favorites[0] = Make.Card("D1", subdivision: "Mesa Park II", listedOn: new DateOnly(2026, 11, 21));
        var changed = await rig.RunAsync();
        rig.Clock.Advance(TimeSpan.FromDays(1));
        rig.Client.Favorites[0] = Make.Card("D1");
        var missing = await rig.RunAsync();

        await using var db = rig.Db();
        Assert.Equal("Mesa Park II", (await db.Properties.SingleAsync()).Subdivision);
        Assert.Equal(new DateOnly(2026, 11, 21), (await db.SourceListings.SingleAsync()).ListedOn);
        Assert.Equal((0, 0), (changed.EventsWritten, missing.EventsWritten));       // neither is news
        Assert.Equal(1, await db.ChangeEvents.CountAsync());
    }

    [Fact]
    public async Task A_home_that_has_no_size_yet_stays_without_one()
    {
        var rig = await NewRigAsync();
        Add(rig, Make.Card("F2"));
        await rig.RunAsync();
        await using var db = rig.Db();
        var home = await db.Properties.SingleAsync();
        Assert.Null(home.SquareFeet);
        Assert.Null(home.Beds);
        Assert.Null(home.Baths);
    }

    [Fact]
    public async Task A_home_that_has_no_location_yet_stays_without_one()
    {
        var rig = await NewRigAsync();
        Add(rig, Make.Card("L2"));

        await rig.RunAsync();

        await using var db = rig.Db();
        var home = await db.Properties.SingleAsync();
        Assert.Null(home.Latitude);
        Assert.Null(home.Longitude);
    }

    [Fact]
    public async Task A_photo_that_cannot_be_saved_leaves_the_run_closed_and_the_committed_data_in_place()
    {
        var rig = await NewRigAsync();
        var tooLongKey = "k" + new string('x', 120);               // longer than the column: saving the photo row fails in the database
        Add(rig, Make.Card("P9", photo: new ListingPhoto(tooLongKey, "https://api.cotality.com/p/nine")));
        rig.Client.Photos["https://api.cotality.com/p/nine"] = new PhotoData([0xFF, 0xD8, 0xFF, 0xE0, 1], "image/jpeg");

        var result = await rig.RunAsync();

        Assert.Equal(SyncOutcome.Succeeded, result.Outcome);
        await using var db = rig.Db();
        var run = await db.SyncRuns.SingleAsync();
        Assert.Equal(SyncStatus.Succeeded, run.Status);              // not left "running"
        Assert.NotNull(run.FinishedAt);
        Assert.Equal(1, run.Warnings);
        Assert.Single(db.Properties);                                // the pass itself was kept
        Assert.Empty(db.PropertyPhotos);

        // and the next sync does not claim the committed run was interrupted
        rig.Client.Photos.Clear();
        rig.Clock.Advance(TimeSpan.FromDays(1));
        await rig.RunAsync();
        await using var after = rig.Db();
        Assert.DoesNotContain(await after.SyncRuns.ToListAsync(), r => r.Error != null && r.Error.Contains("Interrupted"));
    }
}
