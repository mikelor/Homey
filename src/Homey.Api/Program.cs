using System.Text;
using Homey.Api;
using Homey.Connectors.OneHome;
using Homey.Contracts;
using Homey.Data;
using Homey.Sync;
using Microsoft.EntityFrameworkCore;

// Homey.Api: the internal API behind the web pages. Not meant to be reachable from the internet:
// Homey.Web signs people in and calls it with the service key and the member id.

var builder = WebApplication.CreateBuilder(args);

var connection = DatabaseUrl.Resolve(builder.Configuration.GetConnectionString("homey") ?? builder.Configuration.GetConnectionString("Homey"), builder.Configuration["DATABASE_URL"]);
if (string.IsNullOrWhiteSpace(connection)) throw new InvalidOperationException("No database connection string. Set ConnectionStrings__homey (Aspire does this for you).");

var apiOptions = builder.Configuration.GetSection("Api").Get<ApiOptions>() ?? new ApiOptions();
var oneHome = builder.Configuration.GetSection("OneHome").Get<OneHomeOptions>() ?? new OneHomeOptions();
var syncOptions = builder.Configuration.GetSection("Sync").Get<SyncOptions>() ?? new SyncOptions();

builder.Services.AddDbContext<HomeyDbContext>(o => HomeyDb.Configure(o, connection));
builder.Services.AddSingleton(apiOptions);
builder.Services.AddSingleton(oneHome);
builder.Services.AddSingleton(syncOptions);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpClient<IOneHomeClient, OneHomeClient>()
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });   // photo links must never lead elsewhere (the client checks each hop itself)
builder.Services.AddScoped<HomeReadService>();
builder.Services.AddScoped<HomeCommandService>();
builder.Services.AddScoped<AddHomeService>();
builder.Services.AddScoped<OneHomeLinkService>();
builder.Services.AddScoped<ListingPageService>();
builder.Services.AddScoped<TourService>();
builder.Services.AddScoped<SyncRunner>();

var app = builder.Build();

if (builder.Configuration.GetValue<bool>("Database:MigrateOnStart"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<HomeyDbContext>().Database.MigrateAsync();
}

app.UseMiddleware<ServiceKeyMiddleware>();
app.Use(async (context, next) =>
{
    try { await next(context); }
    catch (HomeyApiException ex) when (!context.Response.HasStarted)
    {
        context.Response.StatusCode = ex.Status;
        await context.Response.WriteAsJsonAsync(new ApiErrorDto(ex.Message));
    }
});

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

var api = app.MapGroup("/api");

// The buyers who can sign in. Used by the local development sign-in; the service key protects it everywhere else.
api.MapGet("/members", async (HomeyDbContext db, CancellationToken ct) =>
    Results.Ok(await db.Members.Where(m => m.Role == MemberRole.Buyer).OrderBy(m => m.Id).Select(m => new MemberDto(m.Id, m.DisplayName)).ToListAsync(ct)));

// The allow-list check for Google sign-in: only a buyer whose email is on file may sign in. Emails are stored lower-case.
api.MapGet("/members/by-email", async (HomeyDbContext db, string? email, CancellationToken ct) =>
{
    var normalized = email?.Trim().ToLowerInvariant();
    if (string.IsNullOrEmpty(normalized)) return Results.NotFound(new ApiErrorDto("No such member."));
    var member = await db.Members.Where(m => m.Role == MemberRole.Buyer && m.Email == normalized).Select(m => new MemberDto(m.Id, m.DisplayName)).FirstOrDefaultAsync(ct);
    return member is null ? Results.NotFound(new ApiErrorDto("No such member.")) : Results.Ok(member);
});

api.MapGet("/homes", async (HttpContext http, HomeyDbContext db, IHostEnvironment env, HomeReadService read, string? view, string? sort, string? dir, string? size, CancellationToken ct) =>
{
    var member = await MemberResolver.RequireBuyerAsync(http, db, env, ct);
    return Results.Ok(await read.ListAsync(member.Id, view ?? "active", ct, sort, dir, size));
});

api.MapGet("/homes/{id:int}", async (int id, HttpContext http, HomeyDbContext db, IHostEnvironment env, HomeReadService read, TourService tours, CancellationToken ct) =>
{
    var member = await MemberResolver.RequireBuyerAsync(http, db, env, ct);
    var detail = await read.DetailAsync(member.Id, id, ct);
    if (detail is null) return Results.NotFound(new ApiErrorDto("That home does not exist."));
    return Results.Ok(detail with { Tour = await tours.ForHomeAsync(member.SearchProfileId, id, ct) });
});

// Where to send the buyer to see the home on the OneHome website. The answer carries the agent's key: it is only for one redirect.
api.MapGet("/homes/{id:int}/onehome-link", async (int id, HttpContext http, HomeyDbContext db, IHostEnvironment env, OneHomeLinkService links, CancellationToken ct) =>
{
    var member = await MemberResolver.RequireBuyerAsync(http, db, env, ct);
    http.Response.Headers.CacheControl = "no-store";
    return Results.Ok(await links.LinkAsync(member, id, ct));
});

// A home as one HTML file with all its photos (thumbnails and a lightbox). The photos come from OneHome while the listing is live.
api.MapGet("/homes/{id:int}/page", async (int id, HttpContext http, HomeyDbContext db, IHostEnvironment env, ListingPageService pages, bool? photosOnly, CancellationToken ct) =>
{
    var member = await MemberResolver.RequireBuyerAsync(http, db, env, ct);
    http.Response.Headers.CacheControl = "no-store";
    var (html, fileName) = await pages.BuildAsync(member, id, ct, photosOnly == true);
    return Results.File(html, "text/html; charset=utf-8", fileName);
});

// The saved first photo of a home. Signed-in buyers only; never public.
api.MapGet("/homes/{id:int}/photo", async (int id, HttpContext http, HomeyDbContext db, IHostEnvironment env, CancellationToken ct) =>
{
    var member = await MemberResolver.RequireBuyerAsync(http, db, env, ct);
    // Only homes on this buyer's own list (a household row for their search profile) or on the OneHome favorites, as the home list shows.
    var visible = await db.HouseholdProperties.AnyAsync(h => h.PropertyId == id && h.SearchProfileId == member.SearchProfileId, ct)
        || await db.SourceListings.AnyAsync(l => l.PropertyId == id && l.Source == ListingSource.OneHome && l.IsFavorite, ct);
    var photo = visible ? await db.PropertyPhotos.AsNoTracking().FirstOrDefaultAsync(p => p.PropertyId == id, ct) : null;
    if (photo is null) return Results.NotFound(new ApiErrorDto("That home has no saved photo."));
    return Results.File(photo.Bytes, photo.ContentType, lastModified: photo.FetchedAt, entityTag: new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{photo.MediaKey}-{photo.FetchedAt.ToUnixTimeSeconds()}\""));
});

// Add a home by pasted link, address or MLS number. Looked up in OneHome; nothing else is fetched.
api.MapPost("/homes/add", async (AddHomeDto dto, HttpContext http, HomeyDbContext db, IHostEnvironment env, AddHomeService add, CancellationToken ct) =>
{
    var member = await MemberResolver.RequireBuyerAsync(http, db, env, ct);
    return Results.Ok(await add.AddAsync(member, dto.Input, ct));
});

api.MapGet("/tours", async (HttpContext http, HomeyDbContext db, IHostEnvironment env, TourService tours, CancellationToken ct) =>
{
    var member = await MemberResolver.RequireBuyerAsync(http, db, env, ct);
    return Results.Ok(await tours.ListAsync(member, ct));
});

api.MapPost("/homes/{id:int}/tour", async (int id, TourRequestDto dto, HttpContext http, HomeyDbContext db, IHostEnvironment env, TourService tours, CancellationToken ct) =>
{
    var member = await MemberResolver.RequireBuyerAsync(http, db, env, ct);
    return Results.Ok(await tours.RequestAsync(member, id, dto, ct));
});

api.MapGet("/tours/sheet", async (HttpContext http, HomeyDbContext db, IHostEnvironment env, TourService tours, CancellationToken ct) =>
{
    var member = await MemberResolver.RequireBuyerAsync(http, db, env, ct);
    return Results.Ok(await tours.SheetAsync(member, ct));
});

api.MapPut("/tours/order", async (TourOrderDto dto, HttpContext http, HomeyDbContext db, IHostEnvironment env, TourService tours, CancellationToken ct) =>
{
    var member = await MemberResolver.RequireBuyerAsync(http, db, env, ct);
    await tours.SaveStopOrderAsync(member, dto, ct);
    return Results.NoContent();
});

api.MapPut("/tours/{id:int}/date", async (int id, TourDateDto dto, HttpContext http, HomeyDbContext db, IHostEnvironment env, TourService tours, CancellationToken ct) =>
{
    var member = await MemberResolver.RequireBuyerAsync(http, db, env, ct);
    return Results.Ok(await tours.SetDateAsync(member, id, dto, ct));
});

api.MapPost("/tours/{id:int}/cancel", async (int id, HttpContext http, HomeyDbContext db, IHostEnvironment env, TourService tours, CancellationToken ct) =>
{
    var member = await MemberResolver.RequireBuyerAsync(http, db, env, ct);
    await tours.CancelAsync(member, id, ct);
    return Results.NoContent();
});

api.MapPost("/tours/{id:int}/complete", async (int id, TourCompleteDto dto, HttpContext http, HomeyDbContext db, IHostEnvironment env, TourService tours, CancellationToken ct) =>
{
    var member = await MemberResolver.RequireBuyerAsync(http, db, env, ct);
    return Results.Ok(await tours.CompleteAsync(member, id, dto, ct));
});

api.MapPut("/homes/{id:int}/assessment", async (int id, AssessmentUpdateDto dto, HttpContext http, HomeyDbContext db, IHostEnvironment env, HomeCommandService cmd, CancellationToken ct) =>
{
    var member = await MemberResolver.RequireBuyerAsync(http, db, env, ct);
    await cmd.UpdateAssessmentAsync(member, id, dto, ct);
    return Results.NoContent();
});

api.MapPut("/ranking", async (RankingDto dto, HttpContext http, HomeyDbContext db, IHostEnvironment env, HomeCommandService cmd, CancellationToken ct) =>
{
    var member = await MemberResolver.RequireBuyerAsync(http, db, env, ct);
    await cmd.SaveRankingAsync(member, dto, ct);
    return Results.NoContent();
});

api.MapPut("/homes/{id:int}/nickname", async (int id, NicknameUpdateDto dto, HttpContext http, HomeyDbContext db, IHostEnvironment env, HomeCommandService cmd, CancellationToken ct) =>
{
    var member = await MemberResolver.RequireBuyerAsync(http, db, env, ct);
    await cmd.UpdateNicknameAsync(member, id, dto, ct);
    return Results.NoContent();
});

// Move several homes to one stage at once (the list's "select several").
api.MapPost("/homes/stage", async (BulkStageDto dto, HttpContext http, HomeyDbContext db, IHostEnvironment env, HomeCommandService cmd, CancellationToken ct) =>
{
    var member = await MemberResolver.RequireBuyerAsync(http, db, env, ct);
    return Results.Ok(await cmd.BulkChangeStageAsync(member, dto, ct));
});

api.MapPost("/homes/{id:int}/relist/merge", async (int id, RelistAnswerDto dto, HttpContext http, HomeyDbContext db, IHostEnvironment env, HomeCommandService cmd, CancellationToken ct) =>
{
    var member = await MemberResolver.RequireBuyerAsync(http, db, env, ct);
    return Results.Ok(await cmd.MergeRelistAsync(member, id, dto.OtherId, ct));
});

api.MapPost("/homes/{id:int}/relist/not-same", async (int id, RelistAnswerDto dto, HttpContext http, HomeyDbContext db, IHostEnvironment env, HomeCommandService cmd, CancellationToken ct) =>
{
    var member = await MemberResolver.RequireBuyerAsync(http, db, env, ct);
    await cmd.DismissRelistAsync(member, id, dto.OtherId, ct);
    return Results.NoContent();
});

api.MapPost("/homes/{id:int}/stage", async (int id, StageChangeDto dto, HttpContext http, HomeyDbContext db, IHostEnvironment env, HomeCommandService cmd, CancellationToken ct) =>
{
    var member = await MemberResolver.RequireBuyerAsync(http, db, env, ct);
    await cmd.ChangeStageAsync(member, id, dto, ct);
    return Results.NoContent();
});

api.MapGet("/changes", async (HttpContext http, HomeyDbContext db, IHostEnvironment env, HomeReadService read, int? days, CancellationToken ct) =>
{
    var member = await MemberResolver.RequireBuyerAsync(http, db, env, ct);
    return Results.Ok(await read.ChangesAsync(member.Id, member.SearchProfileId, days ?? 14, ct));
});

api.MapGet("/assumptions", async (HttpContext http, HomeyDbContext db, IHostEnvironment env, HomeReadService read, CancellationToken ct) =>
{
    await MemberResolver.RequireBuyerAsync(http, db, env, ct);
    return Results.Ok(await read.AssumptionsAsync(ct));
});

api.MapPut("/assumptions", async (CostAssumptionsDto dto, HttpContext http, HomeyDbContext db, IHostEnvironment env, HomeCommandService cmd, CancellationToken ct) =>
{
    var member = await MemberResolver.RequireBuyerAsync(http, db, env, ct);
    await cmd.SaveAssumptionsAsync(member, dto, ct);
    return Results.NoContent();
});

api.MapGet("/export/homes.csv", async (HttpContext http, HomeyDbContext db, IHostEnvironment env, HomeReadService read, CancellationToken ct) =>
{
    var member = await MemberResolver.RequireBuyerAsync(http, db, env, ct);
    var csv = await read.ExportCsvAsync(member.Id, ct);
    return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray(), "text/csv; charset=utf-8", "homey-homes.csv");
});

api.MapGet("/sync/status", async (HttpContext http, HomeyDbContext db, IHostEnvironment env, HomeReadService read, CancellationToken ct) =>
{
    await MemberResolver.RequireBuyerAsync(http, db, env, ct);
    return Results.Ok(await read.SyncStatusAsync(ct));
});

// Safe to run here: the sync takes a database lock, so it can never overlap the daily run in Homey.Sync.
//
// A refresh takes a minute or more and costs OneHome requests, so it is not tied to the request that started it: if the buyer reloads
// or leaves the page, the refresh still finishes (it stops only when the program stops).
api.MapPost("/sync", async (HttpContext http, HomeyDbContext db, IHostEnvironment env, SyncRunner runner, IHostApplicationLifetime lifetime, CancellationToken ct) =>
{
    await MemberResolver.RequireBuyerAsync(http, db, env, ct);
    var result = await runner.RunAsync(Homey.Data.SyncTrigger.Manual, lifetime.ApplicationStopping);
    return Results.Ok(new SyncRunDto(result.Outcome.ToString(), result.HomesChecked, result.HomesChanged, result.HomesLinked, result.EventsWritten,
        result.Message, result.RetryAfter is { } wait ? (int)Math.Ceiling(wait.TotalSeconds) : null, result.RelistedHomeIds, result.PossibleDuplicateHomeIds));
});

app.Run();

public partial class Program;
