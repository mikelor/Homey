using Homey.Web;
using Homey.Web.Api;
using Homey.Web.Components;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Authorization;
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
// Behind a proxy that ends TLS (Fly), the redirect address Google is given must say https. Only trusted when asked for, because
// otherwise anyone could send these headers.
if (builder.Configuration.GetValue<bool>("Web:TrustForwardedHeaders"))
{
    builder.Services.Configure<ForwardedHeadersOptions>(o =>
    {
        o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
        o.KnownIPNetworks.Clear();
        o.KnownProxies.Clear();
    });
}
// Everything needs a signed-in buyer unless it says otherwise.
builder.Services.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
builder.Services.AddAntiforgery();
builder.Services.AddRazorComponents();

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

app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

Actions.Map(app);
app.MapRazorComponents<App>();

app.Run();

public partial class Program;
