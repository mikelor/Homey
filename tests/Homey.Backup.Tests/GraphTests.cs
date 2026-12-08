using System.Net;
using System.Text;
using System.Text.Json;
using Homey.Backup;

namespace Homey.Backup.Tests;

/// <summary>A fake Microsoft: replays queued responses and records every request, including its body and headers.</summary>
sealed class FakeMicrosoft : HttpMessageHandler
{
    public sealed record Seen(HttpMethod Method, string Url, string Body, string? Authorization, string? ContentType);

    private readonly Queue<Func<HttpResponseMessage>> _queue = new();
    public List<Seen> Requests { get; } = [];

    public FakeMicrosoft Json(object body, HttpStatusCode status = HttpStatusCode.OK) =>
        Enqueue(() => new HttpResponseMessage(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") });

    public FakeMicrosoft Bytes(byte[] bytes, HttpStatusCode status = HttpStatusCode.OK) =>
        Enqueue(() => new HttpResponseMessage(status) { Content = new ByteArrayContent(bytes) });

    public FakeMicrosoft Empty(HttpStatusCode status, TimeSpan? retryAfter = null) =>
        Enqueue(() =>
        {
            var r = new HttpResponseMessage(status);
            if (retryAfter is { } wait) r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(wait);
            return r;
        });

    private FakeMicrosoft Enqueue(Func<HttpResponseMessage> f) { _queue.Enqueue(f); return this; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        Requests.Add(new Seen(request.Method, request.RequestUri!.ToString(), body, request.Headers.Authorization?.ToString(), request.Content?.Headers.ContentType?.MediaType));
        if (_queue.Count == 0) throw new InvalidOperationException("Unexpected request: " + request.RequestUri);
        return _queue.Dequeue()();
    }
}

public class GraphTokenTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "homey-graph-test-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 12, 9, 15, 0, 0, TimeSpan.Zero));
    private string TokenFile => Path.Combine(_folder, "token.json");
    private GraphOptions Options => new() { ClientId = "client-123", Tenant = "consumers", TokenFile = TokenFile };

    public void Dispose() { if (Directory.Exists(_folder)) Directory.Delete(_folder, true); }

    private GraphTokenProvider Provider(FakeMicrosoft ms) => new(new HttpClient(ms), Options, _clock);

    [Fact]
    public async Task Not_signed_in_says_to_run_the_login()
    {
        var ex = await Assert.ThrowsAsync<GraphAuthException>(() => Provider(new FakeMicrosoft()).GetAccessTokenAsync());
        Assert.Contains("login", ex.Message);
    }

    [Fact]
    public async Task A_fresh_access_token_is_used_without_calling_microsoft()
    {
        var ms = new FakeMicrosoft();
        var p = Provider(ms);
        p.SaveInitial("refresh-1", "access-1", 3600);
        Assert.Equal("access-1", await p.GetAccessTokenAsync());
        Assert.Empty(ms.Requests);
    }

    [Fact]
    public async Task An_expiring_token_is_refreshed_and_the_new_pair_is_saved_for_next_time()
    {
        var ms = new FakeMicrosoft().Json(new { access_token = "access-2", refresh_token = "refresh-2", expires_in = 3600 });
        var p = Provider(ms);
        p.SaveInitial("refresh-1", "access-1", 60);                          // less than the safety margin left

        Assert.Equal("access-2", await p.GetAccessTokenAsync());

        var sent = Assert.Single(ms.Requests);
        Assert.Equal("https://login.microsoftonline.com/consumers/oauth2/v2.0/token", sent.Url);
        Assert.Contains("grant_type=refresh_token", sent.Body);
        Assert.Contains("refresh_token=refresh-1", sent.Body);
        Assert.Contains("client_id=client-123", sent.Body);
        Assert.Contains("Files.ReadWrite.AppFolder", Uri.UnescapeDataString(sent.Body));

        // the rotated refresh token is what the next refresh uses
        _clock.Now += TimeSpan.FromHours(2);
        var ms2 = new FakeMicrosoft().Json(new { access_token = "access-3", expires_in = 3600 });
        Assert.Equal("access-3", await Provider(ms2).GetAccessTokenAsync());
        Assert.Contains("refresh_token=refresh-2", ms2.Requests[0].Body);
    }

    [Fact]
    public async Task If_microsoft_sends_no_new_refresh_token_the_old_one_is_kept()
    {
        var ms = new FakeMicrosoft().Json(new { access_token = "a", expires_in = 3600 }).Json(new { access_token = "b", expires_in = 3600 });
        var p = Provider(ms);
        p.SaveInitial("refresh-1", null, 0);
        await p.GetAccessTokenAsync();
        _clock.Now += TimeSpan.FromHours(2);
        await p.GetAccessTokenAsync();
        Assert.Contains("refresh_token=refresh-1", ms.Requests[1].Body);
    }

    [Fact]
    public async Task A_revoked_or_expired_sign_in_says_to_log_in_again_and_never_shows_a_token()
    {
        var ms = new FakeMicrosoft().Json(new { error = "invalid_grant", error_description = "AADSTS70000 refresh-secret-xyz" }, HttpStatusCode.BadRequest);
        var p = Provider(ms);
        p.SaveInitial("refresh-secret-xyz", null, 0);
        var ex = await Assert.ThrowsAsync<GraphAuthException>(() => p.GetAccessTokenAsync());
        Assert.Contains("login again", ex.Message);
        Assert.DoesNotContain("refresh-secret-xyz", ex.Message);
    }

    [Fact]
    public async Task Another_microsoft_error_is_reported_by_status_not_by_body()
    {
        var ms = new FakeMicrosoft().Json(new { error = "temporarily_unavailable" }, HttpStatusCode.ServiceUnavailable);
        var p = Provider(ms);
        p.SaveInitial("refresh-1", null, 0);
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => p.GetAccessTokenAsync());
        Assert.Contains("503", ex.Message);
    }

    [Fact]
    public void A_damaged_token_file_counts_as_not_signed_in_rather_than_crashing()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(TokenFile, "{ this is not json");
        Assert.False(Provider(new FakeMicrosoft()).IsSignedIn);
        File.WriteAllText(TokenFile, "{\"refresh_token\":\"\"}");
        Assert.False(Provider(new FakeMicrosoft()).IsSignedIn);
    }

    [Fact]
    public void The_token_file_is_written_atomically_and_leaves_no_temporary_file()
    {
        var p = Provider(new FakeMicrosoft());
        p.SaveInitial("r", "a", 3600);
        Assert.True(File.Exists(TokenFile));
        Assert.False(File.Exists(TokenFile + ".tmp"));
        Assert.True(p.IsSignedIn);
    }
}

public class GraphLoginTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "homey-graph-login-" + Guid.NewGuid().ToString("N"));
    private GraphOptions Options => new() { ClientId = "client-123", Tenant = "consumers", TokenFile = Path.Combine(_folder, "token.json") };
    public void Dispose() { if (Directory.Exists(_folder)) Directory.Delete(_folder, true); }

    private static object Start => new { device_code = "dc-secret", user_code = "ABCD-EFGH", verification_uri = "https://microsoft.com/devicelogin", expires_in = 900, interval = 5 };

    private (GraphDeviceLogin Login, GraphTokenProvider Tokens, List<TimeSpan> Waits) Make(FakeMicrosoft ms)
    {
        var waits = new List<TimeSpan>();
        var tokens = new GraphTokenProvider(new HttpClient(ms), Options, new FakeClock(DateTimeOffset.UtcNow));
        return (new GraphDeviceLogin(new HttpClient(ms), Options, tokens, (t, _) => { waits.Add(t); return Task.CompletedTask; }), tokens, waits);
    }

    [Fact]
    public async Task The_person_is_shown_a_code_and_address_then_the_tokens_are_saved_once_they_approve()
    {
        var ms = new FakeMicrosoft().Json(Start)
            .Json(new { error = "authorization_pending" }, HttpStatusCode.BadRequest)
            .Json(new { access_token = "access-1", refresh_token = "refresh-1", expires_in = 3600 });
        var (login, tokens, waits) = Make(ms);
        var shown = new List<string>();

        await login.LoginAsync(shown.Add);

        Assert.Equal("Open https://microsoft.com/devicelogin and enter the code ABCD-EFGH", Assert.Single(shown));
        Assert.True(tokens.IsSignedIn);
        Assert.Equal([TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)], waits);
        Assert.Contains("devicecode", ms.Requests[0].Url);
        Assert.Contains("client_id=client-123", ms.Requests[0].Body);
        Assert.Contains("grant_type=urn%3Aietf%3Aparams%3Aoauth%3Agrant-type%3Adevice_code", ms.Requests[1].Body);
        Assert.Contains("device_code=dc-secret", ms.Requests[1].Body);
    }

    [Fact]
    public async Task Slow_down_lengthens_the_wait()
    {
        var ms = new FakeMicrosoft().Json(Start).Json(new { error = "slow_down" }, HttpStatusCode.BadRequest)
            .Json(new { access_token = "a", refresh_token = "r", expires_in = 3600 });
        var (login, _, waits) = Make(ms);
        await login.LoginAsync(_ => { });
        Assert.Equal([TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)], waits);
    }

    [Fact]
    public async Task Declining_the_sign_in_is_a_clear_failure_and_saves_nothing()
    {
        var ms = new FakeMicrosoft().Json(Start).Json(new { error = "authorization_declined" }, HttpStatusCode.BadRequest);
        var (login, tokens, _) = Make(ms);
        var ex = await Assert.ThrowsAsync<GraphAuthException>(() => login.LoginAsync(_ => { }));
        Assert.Contains("declined", ex.Message);
        Assert.False(tokens.IsSignedIn);
    }

    [Fact]
    public async Task A_code_nobody_used_in_time_expires_cleanly()
    {
        var ms = new FakeMicrosoft().Json(new { device_code = "d", user_code = "U", verification_uri = "https://x.invalid", expires_in = 10, interval = 5 })
            .Json(new { error = "authorization_pending" }, HttpStatusCode.BadRequest).Json(new { error = "authorization_pending" }, HttpStatusCode.BadRequest);
        var (login, tokens, _) = Make(ms);
        var ex = await Assert.ThrowsAsync<GraphAuthException>(() => login.LoginAsync(_ => { }));
        Assert.Contains("expired", ex.Message);
        Assert.False(tokens.IsSignedIn);
    }

    [Fact]
    public async Task A_rejected_start_points_at_the_client_id_and_tenant()
    {
        var ms = new FakeMicrosoft().Json(new { error = "unauthorized_client" }, HttpStatusCode.BadRequest);
        var (login, _, _) = Make(ms);
        var ex = await Assert.ThrowsAsync<GraphAuthException>(() => login.LoginAsync(_ => { }));
        Assert.Contains("client id", ex.Message);
    }

    [Fact]
    public async Task The_device_code_never_appears_in_anything_shown_to_the_person()
    {
        var ms = new FakeMicrosoft().Json(Start).Json(new { access_token = "a", refresh_token = "r", expires_in = 3600 });
        var (login, _, _) = Make(ms);
        var shown = new List<string>();
        await login.LoginAsync(shown.Add);
        Assert.DoesNotContain(shown, s => s.Contains("dc-secret"));
    }
}

public class GraphStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "homey-graph-store-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_folder)) Directory.Delete(_folder, true); }

    private GraphBackupStore Make(FakeMicrosoft ms, List<TimeSpan>? waits = null)
    {
        var options = new GraphOptions { ClientId = "c", Tenant = "consumers", TokenFile = Path.Combine(_folder, "token.json") };
        var tokens = new GraphTokenProvider(new HttpClient(ms), options, new FakeClock(DateTimeOffset.UtcNow));
        tokens.SaveInitial("refresh", "access-token", 3600);
        return new GraphBackupStore(new HttpClient(ms), tokens, (t, _) => { waits?.Add(t); return Task.CompletedTask; });
    }

    private const string Name = "homey-20261209-150000.hybk";

    [Fact]
    public async Task Upload_puts_the_bytes_in_the_app_folder_and_refuses_to_overwrite()
    {
        var ms = new FakeMicrosoft().Empty(HttpStatusCode.Created);
        await Make(ms).UploadAsync(Name, [1, 2, 3]);

        var r = Assert.Single(ms.Requests);
        Assert.Equal(HttpMethod.Put, r.Method);
        Assert.Equal($"https://graph.microsoft.com/v1.0/me/drive/special/approot:/{Name}:/content?@microsoft.graph.conflictBehavior=fail", r.Url);
        Assert.Equal("Bearer access-token", r.Authorization);
        Assert.Equal("application/octet-stream", r.ContentType);
    }

    [Fact]
    public async Task Uploading_a_name_that_already_exists_is_an_io_error()
    {
        var ms = new FakeMicrosoft().Empty(HttpStatusCode.Conflict);
        await Assert.ThrowsAsync<IOException>(() => Make(ms).UploadAsync(Name, [1]));
    }

    [Fact]
    public async Task Download_returns_the_bytes_and_a_missing_file_is_not_found()
    {
        var ms = new FakeMicrosoft().Bytes([9, 8, 7]).Empty(HttpStatusCode.NotFound);
        var store = Make(ms);
        Assert.Equal([9, 8, 7], await store.DownloadAsync(Name));
        Assert.Equal(HttpMethod.Get, ms.Requests[0].Method);
        await Assert.ThrowsAsync<FileNotFoundException>(() => store.DownloadAsync(Name));
    }

    [Fact]
    public async Task List_follows_pages_and_keeps_only_backups()
    {
        // Graph's paging property is literally "@odata.nextLink", so the responses are written out by hand.
        var ms = new FakeMicrosoft()
            .Json(JsonDocument.Parse("{\"value\":[{\"name\":\"homey-20261209-150000.hybk\",\"size\":100},{\"name\":\"holiday.zip\",\"size\":5}],\"@odata.nextLink\":\"https://graph.microsoft.com/v1.0/next-page\"}").RootElement)
            .Json(JsonDocument.Parse("{\"value\":[{\"name\":\"homey-20261208-150000.hybk\",\"size\":90}]}").RootElement);
        var found = await Make(ms).ListAsync();

        Assert.Equal(["homey-20261209-150000.hybk", "homey-20261208-150000.hybk"], found.Select(f => f.Name));
        Assert.Equal((100L, 90L), (found[0].Size, found[1].Size));
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 15, 0, 0, TimeSpan.Zero), found[0].Created);
        Assert.Contains("special/approot/children", ms.Requests[0].Url);
        Assert.Equal("https://graph.microsoft.com/v1.0/next-page", ms.Requests[1].Url);
    }

    [Fact]
    public async Task A_folder_that_does_not_exist_yet_means_no_backups_rather_than_an_error()
    {
        var ms = new FakeMicrosoft().Empty(HttpStatusCode.NotFound);
        Assert.Empty(await Make(ms).ListAsync());
    }

    [Fact]
    public async Task Delete_is_quiet_when_the_file_is_already_gone()
    {
        var ms = new FakeMicrosoft().Empty(HttpStatusCode.NoContent).Empty(HttpStatusCode.NotFound);
        var store = Make(ms);
        await store.DeleteAsync(Name);
        await store.DeleteAsync(Name);
        Assert.All(ms.Requests, r => Assert.Equal(HttpMethod.Delete, r.Method));
    }

    [Fact]
    public async Task A_refusal_means_the_sign_in_may_have_expired_and_says_so()
    {
        var ms = new FakeMicrosoft().Empty(HttpStatusCode.Unauthorized);
        var ex = await Assert.ThrowsAsync<GraphAuthException>(() => Make(ms).UploadAsync(Name, [1]));
        Assert.Contains("login again", ex.Message);
        Assert.DoesNotContain("access-token", ex.Message);
    }

    [Fact]
    public async Task Other_failures_are_reported_by_status()
    {
        var ms = new FakeMicrosoft().Empty(HttpStatusCode.InternalServerError);
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => Make(ms).UploadAsync(Name, [1]));
        Assert.Contains("500", ex.Message);
    }

    [Fact]
    public async Task One_polite_retry_after_a_slow_down_honouring_retry_after_but_never_more_than_thirty_seconds()
    {
        var waits = new List<TimeSpan>();
        var ms = new FakeMicrosoft().Empty(HttpStatusCode.TooManyRequests, retryAfter: TimeSpan.FromSeconds(120)).Empty(HttpStatusCode.Created);
        await Make(ms, waits).UploadAsync(Name, [1]);
        Assert.Equal(2, ms.Requests.Count);
        Assert.Equal([TimeSpan.FromSeconds(30)], waits);
    }

    [Fact]
    public async Task A_second_slow_down_is_a_failure_not_an_endless_loop()
    {
        var ms = new FakeMicrosoft().Empty(HttpStatusCode.TooManyRequests).Empty(HttpStatusCode.TooManyRequests);
        await Assert.ThrowsAsync<HttpRequestException>(() => Make(ms).UploadAsync(Name, [1]));
        Assert.Equal(2, ms.Requests.Count);
    }

    [Theory]
    [InlineData("../homey-20261209-150000.hybk")]
    [InlineData("homey-20261209-150000.hybk/../../x")]
    [InlineData("random.txt")]
    [InlineData("")]
    public async Task A_name_that_is_not_a_backup_name_never_reaches_microsoft(string name)
    {
        var ms = new FakeMicrosoft();
        var store = Make(ms);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.UploadAsync(name, [1]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.DownloadAsync(name));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.DeleteAsync(name));
        Assert.Empty(ms.Requests);
    }
}
