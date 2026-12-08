using System.Net;

namespace Homey.Web.Tests;

public class HealthAndKeysTests
{
    private static FakeApi Api(bool healthy = true) => new() { Healthy = healthy, List = new([], 0, true, FakeApi.Ok(), "active") };

    [Fact]
    public async Task Liveness_is_open_and_says_nothing_but_ok()
    {
        using var factory = new WebFactory(Api(), environment: "Production");
        var r = await Site.HttpsClient(factory).GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("{\"status\":\"ok\"}", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Readiness_is_ok_when_the_api_answers_and_503_when_it_does_not()
    {
        var api = Api(healthy: true);
        using var factory = new WebFactory(api, environment: "Production");
        var client = Site.HttpsClient(factory);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready")).StatusCode);

        api.Healthy = false;
        var down = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, down.StatusCode);
        Assert.Contains("api unreachable", await down.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Liveness_stays_ok_even_when_the_api_is_down()
    {
        using var factory = new WebFactory(Api(healthy: false), environment: "Production");
        Assert.Equal(HttpStatusCode.OK, (await Site.HttpsClient(factory).GetAsync("/health")).StatusCode);
    }

    [Fact]
    public async Task Persistent_sign_in_keys_are_written_to_the_configured_folder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "homey-keys-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var factory = new WebFactory(Api(), settings: new() { ["DataProtection:KeysPath"] = dir });
            await Site.Client(factory).GetAsync("/signin");              // a page with a form creates the antiforgery key
            Assert.True(Directory.Exists(dir));
            Assert.NotEmpty(Directory.GetFiles(dir, "key-*.xml"));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_session_issued_before_a_restart_still_works_after_it_when_the_keys_are_persisted()
    {
        var dir = Path.Combine(Path.GetTempPath(), "homey-keys-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var settings = new Dictionary<string, string?> { ["DataProtection:KeysPath"] = dir };

            string cookie;
            using (var before = new WebFactory(Api(), settings: settings))
            {
                var client = Site.Client(before);
                var token = await Site.TokenFromAsync(client, "/signin");
                var signin = await client.PostAsync("/actions/signin", new FormUrlEncodedContent([new("memberId", "1"), new("__RequestVerificationToken", token)]));
                cookie = signin.Headers.GetValues("Set-Cookie").First(c => c.StartsWith("homey.auth=")).Split(';')[0];
            }

            // "Restart": a brand new host over the same key folder must honor the cookie the old one issued.
            using var after = new WebFactory(Api(), settings: settings);
            var request = new HttpRequestMessage(HttpMethod.Get, "/");
            request.Headers.Add("Cookie", cookie);
            var response = await Site.Client(after).SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
