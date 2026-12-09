using System.Net.Http.Json;
using Homey.Connectors.OneHome;
using Homey.Data;
using Microsoft.EntityFrameworkCore;

namespace Homey.Api.Tests;

[Collection("postgres")]
public class RefreshTests(PostgresFixture pg)
{
    /// <summary>A OneHome that holds the sync part-way until the test lets it go, and remembers the token the sync gave it.</summary>
    private sealed class HeldOneHome : IOneHomeClient
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken SeenToken { get; private set; }

        public async Task<IReadOnlyList<Connectors.OneHome.ListingSnapshot>> GetFavoritesAsync(CancellationToken ct = default)
        {
            SeenToken = ct;
            Started.TrySetResult();
            await Release.Task;
            return [];
        }
        public Task<ListingDetailInfo> GetListingDetailAsync(string listingId, CancellationToken ct = default) => throw new InvalidOperationException("not used");
        public Task<IReadOnlyList<ListingSuggestion>> SearchByAddressAsync(string address, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ListingSuggestion>>([]);
    }

    [Fact]
    public async Task A_refresh_keeps_going_and_finishes_when_the_page_that_started_it_goes_away()
    {
        var cs = await pg.NewDatabaseAsync();
        var seed = await new Seeder(cs).HouseholdAsync();
        var held = new HeldOneHome();
        using var factory = new ApiFactory(cs, oneHome: held);
        var client = factory.CreateClient();
        using var pageGone = new CancellationTokenSource();

        var request = client.PostAsJsonAsync("/api/sync", new { }, pageGone.Token);
        await held.Started.Task.WaitAsync(TimeSpan.FromSeconds(20));
        pageGone.Cancel();                                              // the buyer reloads or leaves the page
        await Task.WhenAny(request, Task.Delay(500));                   // the test server may not drop the request at once; do not wait for it
        await Task.Delay(300);                                          // give the server time to (wrongly) notice and cancel the sync

        Assert.False(held.SeenToken.IsCancellationRequested);           // the sync was not told to stop
        held.Release.SetResult();
        try { await request.WaitAsync(TimeSpan.FromSeconds(20)); } catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException) { }

        SyncRun? run = null;
        for (var i = 0; i < 100 && run is not { Status: not SyncStatus.Running }; i++)
        {
            await Task.Delay(100);
            await using var db = seed.Db();
            run = await db.SyncRuns.OrderByDescending(r => r.Id).FirstOrDefaultAsync();
        }
        Assert.NotNull(run);
        Assert.Equal(SyncStatus.Succeeded, run!.Status);
        Assert.NotNull(run.FinishedAt);
    }
}
