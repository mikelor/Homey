using Homey.Web;
using Homey.Web.Api;
using Homey.Web.Components;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;

// Homey.Web: the mobile-first pages. Pages are server-rendered HTML with ordinary forms (no live connection needed).
// The Api is internal; this app signs people in and calls it with the service key and the buyer's id.

var builder = WebApplication.CreateBuilder(args);

var apiOptions = new ApiClientOptions
{
    BaseUrl = builder.Configuration["services:api:https:0"] ?? builder.Configuration["services:api:http:0"] ?? builder.Configuration["Api:BaseUrl"] ?? "",
    ServiceKey = builder.Configuration["Api:ServiceKey"] ?? "",
};
var webOptions = builder.Configuration.GetSection("Web").Get<WebOptions>() ?? new WebOptions();

builder.Services.AddSingleton(apiOptions);
builder.Services.AddSingleton(webOptions);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpContextAccessor();
var tileOptions = builder.Configuration.GetSection("Web:Tiles").Get<TileOptions>() ?? new TileOptions();
builder.Services.AddSingleton(tileOptions);
builder.Services.AddSingleton<AssetUrls>();
// One tile source for the whole app, so every request shares its cache and its limit of two connections to the tile server. (A typed
// HttpClient would make it transient: a new, empty cache and gate for every request.) Redirects are never followed: a tile address must
// never lead elsewhere. The handler's connections are renewed every few minutes so a changed address is picked up.
builder.Services.AddSingleton<ITileSource>(sp => new TileSource(
    new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromSeconds(15) },
    sp.GetRequiredService<TileOptions>()));
builder.Services.AddTransient<ApiHeadersHandler>();
builder.Services.AddHttpClient<IHomeyApi, HomeyApiClient>(client =>
{
    if (!string.IsNullOrEmpty(apiOptions.BaseUrl)) client.BaseAddress = new Uri(apiOptions.BaseUrl.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromMinutes(5); // a manual sync waits for OneHome
}).AddHttpMessageHandler<ApiHeadersHandler>();

var google = builder.Configuration.GetSection("Authentication:Google").Get<GoogleSignInOptions>() ?? new GoogleSignInOptions();
builder.Services.AddSingleton(google);
builder.Services.AddSingleton<IExternalIdentity, CookieExternalIdentity>();

var authentication = builder.Services.AddAuthentication(Auth.Scheme);
authentication.AddCookie(Auth.Scheme, o =>
{
    o.LoginPath = "/signin";
    o.Cookie.Name = "homey.auth";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Lax;
    o.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
    o.ExpireTimeSpan = TimeSpan.FromDays(30);
    o.SlidingExpiration = true;
});
// Google sign-in. Google proves who someone is; the allow-list (a buyer with that email in the database) decides if they may enter.
// The temporary cookie only carries Google's answer from the callback to /signin/complete and is deleted there.
authentication.AddCookie(Auth.ExternalScheme, o =>
{
    o.Cookie.Name = "homey.external";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Lax; // the callback is a cross-site redirect, so Strict would drop it
    o.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
    o.ExpireTimeSpan = TimeSpan.FromMinutes(10);
});
if (google.Enabled)
{
    authentication.AddGoogle(GoogleDefaults.AuthenticationScheme, o =>
    {
        o.ClientId = google.ClientId;
        o.ClientSecret = google.ClientSecret;
        o.SignInScheme = Auth.ExternalScheme;
        o.CallbackPath = "/signin-google";
        o.SaveTokens = false;
        o.ClaimActions.MapJsonKey(ExternalClaims.EmailVerified, "email_verified");
    });
}
// Behind a proxy that ends TLS (Fly), the redirect address Google is given must say https. Only trusted when asked for, and then only
// from the proxy's own (private) network, so a visitor who reaches the app directly cannot choose the scheme. The host is never
// taken from a header: the proxy passes the real Host through. Override the networks with Web:KnownProxyNetworks (a list of CIDRs).
if (builder.Configuration.GetValue<bool>("Web:TrustForwardedHeaders"))
{
    var proxyNetworks = builder.Configuration.GetSection("Web:KnownProxyNetworks").Get<string[]>() is { Length: > 0 } configured
        ? configured
        : ["127.0.0.0/8", "::1/128", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "fc00::/7"];
    builder.Services.Configure<ForwardedHeadersOptions>(o =>
    {
        o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        o.KnownIPNetworks.Clear();
        o.KnownProxies.Clear();
        foreach (var network in proxyNetworks) o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
    });
}
// Everything needs a signed-in buyer unless it says otherwise.
builder.Services.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
builder.Services.AddAntiforgery();

// Keep the keys that protect sign-in cookies and form tokens on a persistent folder (a Fly volume in production), so a restart
// or a redeploy does not sign everyone out. Without a folder configured, the framework default (lost on restart) applies.
var keysPath = builder.Configuration["DataProtection:KeysPath"];
if (!string.IsNullOrWhiteSpace(keysPath))
    builder.Services.AddDataProtection().SetApplicationName("homey").PersistKeysToFileSystem(new DirectoryInfo(keysPath));
builder.Services.AddRazorComponents();

// The time zone tours are shown and typed in (they are stored in UTC).
TourFormat.Zone = TourFormat.ZoneFrom(builder.Configuration["Web:TimeZone"] ?? "America/Los_Angeles");

var app = builder.Build();

if (app.Configuration.GetValue<bool>("Web:TrustForwardedHeaders")) app.UseForwardedHeaders();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/error", createScopeForErrors: true);
    app.UseHsts();
}

app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers["Content-Security-Policy"] = "default-src 'self'; img-src 'self' data:; style-src 'self'; script-src 'self'; frame-ancestors 'none'; form-action 'self' https://accounts.google.com; base-uri 'self'";
    headers["X-Content-Type-Options"] = "nosniff";
    headers["Referrer-Policy"] = "no-referrer";
    headers["X-Frame-Options"] = "DENY";
    await next();
});

// Our own files are served so that a browser can never keep showing an old copy after an update: a file asked for with its version
// (/app.css?v=...) may be kept for a year, because the version changes with the contents; anything else must be re-checked every time.
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = context =>
    {
        context.Context.Response.Headers.CacheControl = context.Context.Request.Query.ContainsKey("v")
            ? "public, max-age=31536000, immutable"
            : "no-cache";
    },
});
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

// Liveness: the web app is up. Readiness: it is up and can reach the Api. Both are open (no sign-in) and say nothing about data.
app.MapGet("/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
app.MapGet("/health/ready", async (IHomeyApi api, CancellationToken ct) =>
    await api.IsHealthyAsync(ct) ? Results.Ok(new { status = "ok" }) : Results.Json(new { status = "api unreachable" }, statusCode: StatusCodes.Status503ServiceUnavailable)).AllowAnonymous();

Actions.Map(app);
app.MapRazorComponents<App>();

app.Run();

public partial class Program;
