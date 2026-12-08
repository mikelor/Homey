using Homey.Web;
using Homey.Web.Api;
using Homey.Web.Components;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;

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

builder.Services.AddAuthentication(Auth.Scheme).AddCookie(Auth.Scheme, o =>
{
    o.LoginPath = "/signin";
    o.Cookie.Name = "homey.auth";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Lax;
    o.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
    o.ExpireTimeSpan = TimeSpan.FromDays(30);
    o.SlidingExpiration = true;
});
// Everything needs a signed-in buyer unless it says otherwise.
builder.Services.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
builder.Services.AddAntiforgery();
builder.Services.AddRazorComponents();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/error", createScopeForErrors: true);
    app.UseHsts();
}

app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers["Content-Security-Policy"] = "default-src 'self'; img-src 'self' data:; style-src 'self'; script-src 'self'; frame-ancestors 'none'; form-action 'self'; base-uri 'self'";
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
