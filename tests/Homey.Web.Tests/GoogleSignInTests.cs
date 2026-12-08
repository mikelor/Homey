using System.Net;
using System.Security.Claims;
using System.Web;
using Microsoft.AspNetCore.Http;
using Homey.Contracts;
using Homey.Web;
using Homey.Web.Api;

namespace Homey.Web.Tests;

/// <summary>Stands in for "who Google said this person is", so the real decision runs without talking to Google.</summary>
sealed class FakeExternal : IExternalIdentity
{
    public ClaimsPrincipal? Principal { get; set; }
    public Task<ClaimsPrincipal?> ReadAsync(HttpContext http) => Task.FromResult(Principal);

    public static ClaimsPrincipal Google(string? email, string? verified = "true")
    {
        var claims = new List<Claim>();
        if (email is not null) claims.Add(new Claim(ClaimTypes.Email, email));
        if (verified is not null) claims.Add(new Claim(ExternalClaims.EmailVerified, verified));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
    }
}

public class ExternalSignInDecisionTests
{
    private static FakeApi ApiWith(string email, int id = 7, string name = "Mike")
    {
        var api = new FakeApi();
        api.ByEmail[email] = new MemberDto(id, name);
        return api;
    }

    [Fact]
    public async Task A_verified_email_on_the_list_is_let_in_as_that_member()
    {
        var api = ApiWith("mike@example.invalid");
        var r = await ExternalSignIn.DecideAsync(FakeExternal.Google("mike@example.invalid"), api);
        Assert.True(r.Allowed);
        Assert.Equal((7, "Mike"), (r.Member!.Id, r.Member.Name));
    }

    [Fact]
    public async Task The_list_check_ignores_capitalization_and_stray_spaces()
    {
        var api = ApiWith("mike@example.invalid");
        var r = await ExternalSignIn.DecideAsync(FakeExternal.Google("  Mike@Example.INVALID "), api);
        Assert.True(r.Allowed);
        Assert.Equal("Mike@Example.INVALID", Assert.Single(api.EmailLookups));      // the api normalizes; we send it trimmed
    }

    [Fact]
    public async Task An_email_that_is_not_on_the_list_is_refused()
    {
        var r = await ExternalSignIn.DecideAsync(FakeExternal.Google("stranger@example.invalid"), ApiWith("mike@example.invalid"));
        Assert.False(r.Allowed);
        Assert.Equal("not on the list", r.Reason);
    }

    [Theory]
    [InlineData("false")]
    [InlineData("")]
    [InlineData("yes")]
    [InlineData(null)]
    public async Task An_email_google_did_not_verify_is_refused_without_even_asking_the_api(string? verified)
    {
        var api = ApiWith("mike@example.invalid");
        var r = await ExternalSignIn.DecideAsync(FakeExternal.Google("mike@example.invalid", verified), api);
        Assert.False(r.Allowed);
        Assert.Equal("email not verified", r.Reason);
        Assert.Empty(api.EmailLookups);
    }

    [Fact]
    public async Task Verified_may_be_written_True_by_the_google_handler()
    {
        var r = await ExternalSignIn.DecideAsync(FakeExternal.Google("mike@example.invalid", "True"), ApiWith("mike@example.invalid"));
        Assert.True(r.Allowed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task No_email_at_all_is_refused_without_asking_the_api(string? email)
    {
        var api = ApiWith("mike@example.invalid");
        var r = await ExternalSignIn.DecideAsync(FakeExternal.Google(email), api);
        Assert.False(r.Allowed);
        Assert.Equal("no email", r.Reason);
        Assert.Empty(api.EmailLookups);
    }

    [Fact]
    public void Addresses_are_masked_for_the_logs()
    {
        Assert.Equal("m***@example.com", ExternalSignIn.Mask("mike@example.com"));
        Assert.Equal("***", ExternalSignIn.Mask("nonsense"));
        Assert.Equal("***", ExternalSignIn.Mask(null));
    }
}

public class GoogleSignInSiteTests
{
    private static readonly Dictionary<string, string?> GoogleOn = new()
    {
        ["Authentication:Google:ClientId"] = "test-client-id.apps.googleusercontent.com",
        ["Authentication:Google:ClientSecret"] = "test-client-secret-value",
    };

    private static async Task<string> Body(HttpClient c, string path) => await (await c.GetAsync(path)).Content.ReadAsStringAsync();

    // ---------- what the sign-in page offers ----------

    [Fact]
    public async Task With_google_configured_the_page_offers_google_and_never_shows_the_secret()
    {
        using var factory = new WebFactory(new FakeApi(), settings: GoogleOn);
        var html = await Body(Site.Client(factory), "/signin");
        Assert.Contains("Sign in with Google", html);
        Assert.Contains("action=\"/actions/signin/google\"", html);
        Assert.DoesNotContain("test-client-secret-value", html);
    }

    [Fact]
    public async Task In_production_with_google_configured_only_google_is_offered_not_the_development_list()
    {
        using var factory = new WebFactory(new FakeApi(), environment: "Production", settings: GoogleOn);
        var html = await Body(Site.Client(factory), "/signin");
        Assert.Contains("Sign in with Google", html);
        Assert.DoesNotContain("Continue as", html);
        Assert.DoesNotContain("Local development", html);
    }

    [Fact]
    public async Task In_production_without_google_there_is_still_no_way_in()
    {
        using var factory = new WebFactory(new FakeApi(), environment: "Production");
        var html = await Body(Site.Client(factory), "/signin");
        Assert.Contains("Sign-in is not set up yet", html);
        Assert.DoesNotContain("Sign in with Google", html);
        Assert.DoesNotContain("<form", html);
    }

    [Fact]
    public async Task A_half_configured_google_is_treated_as_off()
    {
        using var factory = new WebFactory(new FakeApi(), environment: "Production", settings: new() { ["Authentication:Google:ClientId"] = "only-an-id" });
        var html = await Body(Site.Client(factory), "/signin");
        Assert.Contains("Sign-in is not set up yet", html);
    }

    [Fact]
    public async Task In_development_both_google_and_the_local_sign_in_show()
    {
        using var factory = new WebFactory(new FakeApi(), settings: GoogleOn);
        var html = await Body(Site.Client(factory), "/signin");
        Assert.Contains("Sign in with Google", html);
        Assert.Contains("Continue as Mike", html);
    }

    // ---------- step 1: sending the person to Google ----------

    [Fact]
    public async Task Pressing_the_button_redirects_to_google_with_the_right_client_scope_and_callback_and_no_secret()
    {
        using var factory = new WebFactory(new FakeApi(), settings: GoogleOn);
        var client = Site.Client(factory);
        var r = await Site.PostFormAsync(client, "/signin", "/actions/signin/google");

        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        var location = r.Headers.Location!;
        Assert.Equal(("accounts.google.com", "/o/oauth2/v2/auth"), (location.Host, location.AbsolutePath));
        var query = HttpUtility.ParseQueryString(location.Query);
        Assert.Equal("test-client-id.apps.googleusercontent.com", query["client_id"]);
        Assert.Equal("code", query["response_type"]);
        Assert.Equal("http://localhost/signin-google", query["redirect_uri"]);
        Assert.Contains("email", query["scope"]!.Split(' '));
        Assert.False(string.IsNullOrEmpty(query["state"]));
        Assert.DoesNotContain("test-client-secret-value", location.OriginalString);
    }

    [Fact]
    public async Task Starting_google_sign_in_without_the_antiforgery_token_is_refused()
    {
        using var factory = new WebFactory(new FakeApi(), settings: GoogleOn);
        var r = await Site.Client(factory).PostAsync("/actions/signin/google", new FormUrlEncodedContent([new("x", "y")]));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }

    [Fact]
    public async Task Starting_google_sign_in_when_it_is_not_configured_is_not_found()
    {
        using var factory = new WebFactory(new FakeApi());
        var client = Site.Client(factory);
        var r = await Site.PostFormAsync(client, "/signin", "/actions/signin/google");
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
    }

    [Fact]
    public async Task Behind_a_proxy_on_a_private_network_the_callback_address_says_https_but_the_host_header_is_not_believed()
    {
        var settings = new Dictionary<string, string?>(GoogleOn) { ["Web:TrustForwardedHeaders"] = "true" };
        using var factory = new WebFactory(new FakeApi(), settings: settings, remoteIp: "172.16.4.2");
        var client = Site.Client(factory);
        var token = await Site.TokenFromAsync(client, "/signin");
        var request = new HttpRequestMessage(HttpMethod.Post, "/actions/signin/google")
        {
            Content = new FormUrlEncodedContent([new("__RequestVerificationToken", token)]),
        };
        request.Headers.Add("X-Forwarded-Proto", "https");
        request.Headers.Add("X-Forwarded-Host", "evil.example.invalid");

        var r = await client.SendAsync(request);

        var query = HttpUtility.ParseQueryString(r.Headers.Location!.Query);
        Assert.Equal("https://localhost/signin-google", query["redirect_uri"]);
    }

    [Fact]
    public async Task With_the_trust_setting_on_headers_from_a_public_address_are_still_ignored()
    {
        var settings = new Dictionary<string, string?>(GoogleOn) { ["Web:TrustForwardedHeaders"] = "true" };
        using var factory = new WebFactory(new FakeApi(), settings: settings, remoteIp: "203.0.113.9");
        var client = Site.Client(factory);
        var token = await Site.TokenFromAsync(client, "/signin");
        var request = new HttpRequestMessage(HttpMethod.Post, "/actions/signin/google")
        {
            Content = new FormUrlEncodedContent([new("__RequestVerificationToken", token)]),
        };
        request.Headers.Add("X-Forwarded-Proto", "https");
        request.Headers.Add("X-Forwarded-Host", "evil.example.invalid");

        var r = await client.SendAsync(request);

        var query = HttpUtility.ParseQueryString(r.Headers.Location!.Query);
        Assert.Equal("http://localhost/signin-google", query["redirect_uri"]);
    }

    [Fact]
    public async Task Without_the_trust_setting_forwarded_headers_from_a_visitor_are_ignored()
    {
        using var factory = new WebFactory(new FakeApi(), settings: GoogleOn);
        var client = Site.Client(factory);
        var token = await Site.TokenFromAsync(client, "/signin");
        var request = new HttpRequestMessage(HttpMethod.Post, "/actions/signin/google")
        {
            Content = new FormUrlEncodedContent([new("__RequestVerificationToken", token)]),
        };
        request.Headers.Add("X-Forwarded-Proto", "https");
        request.Headers.Add("X-Forwarded-Host", "evil.example.invalid");

        var r = await client.SendAsync(request);

        var query = HttpUtility.ParseQueryString(r.Headers.Location!.Query);
        Assert.Equal("http://localhost/signin-google", query["redirect_uri"]);
    }

    [Fact]
    public async Task The_page_policy_lets_a_form_post_continue_to_google_and_nowhere_else()
    {
        using var factory = new WebFactory(new FakeApi(), settings: GoogleOn);
        var csp = (await Site.Client(factory).GetAsync("/signin")).Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("form-action 'self' https://accounts.google.com;", csp);
        Assert.DoesNotContain("form-action *", csp);
    }

    // ---------- step 2: coming back from google ----------

    private static async Task<(WebFactory Factory, HttpClient Client, FakeApi Api, FakeExternal External)> BackFromGoogleAsync(ClaimsPrincipal? principal, bool onList = true)
    {
        var api = new FakeApi { List = new([], 0, true, FakeApi.Ok(), "active") };
        if (onList) api.ByEmail["mike@example.invalid"] = new MemberDto(7, "Mike");
        var external = new FakeExternal { Principal = principal };
        var factory = new WebFactory(api, environment: "Production", settings: GoogleOn, external: external);
        return (factory, Site.HttpsClient(factory), api, external);
    }

    [Fact]
    public async Task A_verified_email_on_the_list_signs_in_and_the_pages_open()
    {
        var (factory, client, _, _) = await BackFromGoogleAsync(FakeExternal.Google("mike@example.invalid"));
        using var _f = factory;
        var r = await client.GetAsync("/signin/complete");

        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("/", r.Headers.Location!.OriginalString);
        var cookies = r.Headers.GetValues("Set-Cookie").ToList();
        Assert.Contains(cookies, c => c.StartsWith("homey.auth=") && c.Contains("httponly", StringComparison.OrdinalIgnoreCase) && c.Contains("secure", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(cookies, c => c.StartsWith("homey.external=;"));                 // the temporary cookie is cleared
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task The_signed_in_name_is_the_members_not_the_google_profile()
    {
        var (factory, client, _, _) = await BackFromGoogleAsync(FakeExternal.Google("mike@example.invalid"));
        using var _f = factory;
        await client.GetAsync("/signin/complete");
        Assert.Contains("Mike", await Body(client, "/"));
    }

    [Fact]
    public async Task An_email_that_is_not_on_the_list_is_sent_back_with_one_plain_message_and_no_session()
    {
        var (factory, client, _, _) = await BackFromGoogleAsync(FakeExternal.Google("stranger@example.invalid"));
        using var _f = factory;
        var r = await client.GetAsync("/signin/complete");

        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.StartsWith("/signin?err=", r.Headers.Location!.OriginalString);
        Assert.Equal(ExternalSignIn.RefusalMessage, HttpUtility.UrlDecode(r.Headers.Location.OriginalString["/signin?err=".Length..]));
        Assert.DoesNotContain(r.Headers.GetValues("Set-Cookie"), c => c.StartsWith("homey.auth=") && !c.StartsWith("homey.auth=;"));
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/")).StatusCode);   // still signed out
    }

    [Fact]
    public async Task The_refusal_message_is_the_same_whether_the_email_is_unknown_or_unverified()
    {
        var (f1, c1, _, _) = await BackFromGoogleAsync(FakeExternal.Google("stranger@example.invalid"));
        var (f2, c2, _, _) = await BackFromGoogleAsync(FakeExternal.Google("mike@example.invalid", verified: "false"));
        var (f3, c3, _, _) = await BackFromGoogleAsync(FakeExternal.Google(null));
        using var _a = f1; using var _b = f2; using var _c = f3;
        var locations = new[] { c1, c2, c3 }.Select(async c => (await c.GetAsync("/signin/complete")).Headers.Location!.OriginalString);
        var results = await Task.WhenAll(locations);
        Assert.Single(results.Distinct());
    }

    [Fact]
    public async Task An_unverified_email_never_signs_in_even_if_it_is_on_the_list()
    {
        var (factory, client, api, _) = await BackFromGoogleAsync(FakeExternal.Google("mike@example.invalid", verified: "false"));
        using var _f = factory;
        await client.GetAsync("/signin/complete");
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/")).StatusCode);
        Assert.Empty(api.EmailLookups);
    }

    [Fact]
    public async Task Arriving_with_no_google_identity_at_all_just_asks_to_try_again()
    {
        var (factory, client, _, _) = await BackFromGoogleAsync(principal: null);
        using var _f = factory;
        var r = await client.GetAsync("/signin/complete");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Contains("err=", r.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task The_return_address_cannot_be_bent_to_another_site()
    {
        var (factory, client, _, _) = await BackFromGoogleAsync(FakeExternal.Google("mike@example.invalid"));
        using var _f = factory;
        var r = await client.GetAsync("/signin/complete?returnUrl=https%3A%2F%2Fevil.example.invalid&ReturnUrl=//evil.example.invalid");
        Assert.Equal("/", r.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task If_the_api_is_down_during_sign_in_the_person_sees_a_message_not_a_crash()
    {
        var (factory, client, api, _) = await BackFromGoogleAsync(FakeExternal.Google("mike@example.invalid"));
        using var _f = factory;
        api.Fail = new ApiException(503, "Homey is not ready yet.");
        var r = await client.GetAsync("/signin/complete");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Contains("Homey%20is%20not%20ready%20yet.", r.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task Signing_out_after_a_google_sign_in_really_ends_the_session()
    {
        var (factory, client, _, _) = await BackFromGoogleAsync(FakeExternal.Google("mike@example.invalid"));
        using var _f = factory;
        await client.GetAsync("/signin/complete");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/")).StatusCode);

        var r = await Site.PostFormAsync(client, "/settings", "/signout");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task The_sign_in_error_shows_on_the_page_as_a_message()
    {
        var (factory, client, _, _) = await BackFromGoogleAsync(FakeExternal.Google("stranger@example.invalid"));
        using var _f = factory;
        var r = await client.GetAsync("/signin/complete");
        var page = await Body(client, r.Headers.Location!.OriginalString);
        Assert.Contains("not allowed to use Homey", page);
    }
}
