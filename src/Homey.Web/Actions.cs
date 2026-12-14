using System.Security.Claims;
using Homey.Contracts;
using Homey.Web.Api;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Google;

namespace Homey.Web;

public sealed class WebOptions
{
    public string TimeZone { get; set; } = "America/Los_Angeles";
}

/// <summary>
/// The form posts. Each one calls the Api, then redirects back with a short message (post, redirect, get), so a refresh never
/// repeats an action.
///
/// Antiforgery: every handler takes the form as a parameter (<see cref="IFormCollection"/>). That is what makes the framework check
/// the antiforgery token before the handler runs. Reading the form by hand inside a handler skips the check, so do not.
/// </summary>
public static class Actions
{
    public static void Map(WebApplication app)
    {
        app.MapPost("/actions/signin", async (IFormCollection form, HttpContext http, IHomeyApi api, IWebHostEnvironment env) =>
        {
            // Real sign-in (D-12) is not chosen yet. Until it is, the only way in is the local development sign-in.
            if (!env.IsDevelopment()) return Results.NotFound();
            if (!int.TryParse(form["memberId"], out var id)) return Redirect("/signin", error: "Pick who you are.");

            var member = (await api.MembersAsync()).FirstOrDefault(m => m.Id == id);
            if (member is null) return Redirect("/signin", error: "That person does not exist.");

            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, member.Name), new Claim(Auth.MemberIdClaim, member.Id.ToString())], Auth.Scheme);
            await http.SignInAsync(Auth.Scheme, new ClaimsPrincipal(identity));
            return Results.Redirect("/");
        }).AllowAnonymous();

        // Step 1 of Google sign-in: send the person to Google. A form post (with the antiforgery token) so that a stranger's page
        // cannot start a sign-in for you. Only offered when the Google client id and secret are configured.
        app.MapPost("/actions/signin/google", (IFormCollection form, GoogleSignInOptions google) =>
        {
            if (!google.Enabled) return Results.NotFound();
            return Results.Challenge(new AuthenticationProperties { RedirectUri = "/signin/complete" }, [GoogleDefaults.AuthenticationScheme]);
        }).AllowAnonymous();

        // Step 2: Google has sent the person back and the handler left a temporary cookie saying who they are. Let them in only if
        // that verified email is on the allow-list. The temporary cookie is deleted either way. The return address is fixed ("/"),
        // never taken from the request, so this cannot be used to bounce someone to another site.
        app.MapGet("/signin/complete", async (HttpContext http, IExternalIdentity external, IHomeyApi api, ILogger<Program> log) =>
        {
            var principal = await external.ReadAsync(http);
            await http.SignOutAsync(Auth.ExternalScheme);
            if (principal is null) return Redirect("/signin", error: "Sign-in did not finish. Please try again.");

            ExternalSignInResult decision;
            try { decision = await ExternalSignIn.DecideAsync(principal, api, http.RequestAborted); }
            catch (ApiException ex) { return Redirect("/signin", error: ex.Message); }

            if (!decision.Allowed)
            {
                log.LogWarning("Refused a Google sign-in for {Email}: {Reason}", ExternalSignIn.Mask(principal.FindFirst(ClaimTypes.Email)?.Value), decision.Reason);
                return Redirect("/signin", error: ExternalSignIn.RefusalMessage);
            }

            var member = decision.Member!;
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, member.Name), new Claim(Auth.MemberIdClaim, member.Id.ToString())], Auth.Scheme);
            await http.SignInAsync(Auth.Scheme, new ClaimsPrincipal(identity));
            return Results.Redirect("/");
        }).AllowAnonymous();

        app.MapPost("/signout", async (IFormCollection form, HttpContext http) =>
        {
            await http.SignOutAsync(Auth.Scheme);
            return Results.Redirect("/signin");
        });

        app.MapPost("/actions/sync", async (IFormCollection form, IHomeyApi api, CancellationToken ct) =>
        {
            try
            {
                var run = await api.SyncAsync(ct);
                return run.Outcome switch
                {
                    "Succeeded" => Redirect("/", message: RefreshedText(run), open: run.RelistedHomeIds, duplicates: run.PossibleDuplicateHomeIds),
                    "Throttled" => Redirect("/", error: $"Refreshed a moment ago. Try again in {Math.Max(1, (run.RetryAfterSeconds ?? 60) / 60)} minute(s)."),
                    "AlreadyRunning" => Redirect("/", error: "A refresh is already running."),
                    "NeedsNewLink" => Redirect("/", error: "OneHome rejected the saved link. Ask your agent for a new one."),
                    "Blocked" => Redirect("/", error: "OneHome blocked the refresh. Check before trying again."),
                    _ => Redirect("/", error: run.Message ?? "The refresh did not work."),
                };
            }
            catch (ApiException ex) { return Redirect("/", error: ex.Message); }
        });

        app.MapPost("/actions/homes/add", async (IFormCollection form, IHomeyApi api, CancellationToken ct) =>
        {
            try
            {
                var result = await api.AddHomeAsync(form["input"], ct);
                return Redirect($"/home/{result.HomeId}", message: result.Message);
            }
            catch (ApiException ex) { return Redirect("/", error: ex.Message); }
        });

        // The tour-day sheet's arrows: the page posts the day's current order and one button; RankingMoves works out the new order.
        app.MapPost("/actions/tour-sheet/order", async (IFormCollection form, IHomeyApi api, CancellationToken ct) =>
        {
            // Only a real date is put back in the address; anything else goes to the sheet's own default day.
            var back = System.DateOnly.TryParseExact(form["date"], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day)
                ? "/tour-sheet?date=" + day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
                : "/tour-sheet";
            var posted = form["id"].Select(v => int.TryParse(v, out var n) ? n : 0).Where(n => n > 0).ToList();
            var order = RankingMoves.Apply(posted, form["op"]);
            if (order is null || order.Count == 0) return Redirect(back, error: "That move did not make sense. Reload the page and try again.");
            try
            {
                await api.SaveTourOrderAsync(order, ct);
                return Redirect(back);
            }
            catch (ApiException ex) { return Redirect(back, error: ex.Message); }
        });

        // The ranking board: the page posts the current order and one button; RankingMoves works out the new order.
        app.MapPost("/actions/board", async (IFormCollection form, IHomeyApi api, CancellationToken ct) =>
        {
            var posted = form["order"].Select(v => int.TryParse(v, out var id) ? id : 0).Where(id => id > 0).ToList();
            var order = RankingMoves.Apply(posted, form["op"]);
            if (order is null) return Redirect("/board", error: "That button was not understood. Reload the page.");
            return await Run("/board", "Ranking saved.", () => api.SaveRankingAsync(new RankingDto(order), ct));
        });

        // ---------- tours ----------
        // Each tour form says which page to come back to: the tours list, or the home. Nothing else is ever a destination.
        app.MapPost("/actions/homes/{id:int}/tour", async (int id, IFormCollection form, IHomeyApi api, CancellationToken ct) =>
            await Run($"/home/{id}", "Tour request saved.", () => api.RequestTourAsync(id, new TourRequestDto(form["times"], form["note"]), ct)));

        app.MapPost("/actions/tours/{id:int}/date", async (int id, IFormCollection form, IHomeyApi api, CancellationToken ct) =>
        {
            var back = BackTo(form);
            var when = TourFormat.ParseLocal(form["when"]);
            if (when is null) return Redirect(back, error: "Pick a date for the tour.");
            return await Run(back, "Tour date saved.", () => api.SetTourDateAsync(id, new TourDateDto(when.Value, form["agentnote"]), ct));
        });

        app.MapPost("/actions/tours/{id:int}/cancel", async (int id, IFormCollection form, IHomeyApi api, CancellationToken ct) =>
            await Run(BackTo(form), "Tour cancelled.", () => api.CancelTourAsync(id, ct)));

        app.MapPost("/actions/tours/{id:int}/complete", async (int id, IFormCollection form, IHomeyApi api, CancellationToken ct) =>
        {
            var ratings = new Dictionary<int, string?>();
            foreach (var key in form.Keys.Where(k => k.StartsWith("rating_", StringComparison.Ordinal)))
                if (int.TryParse(key["rating_".Length..], out var categoryId)) ratings[categoryId] = form[key];
            var reasons = form["reason"].Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r!).ToList();
            return await Run(BackTo(form), "Tour recorded.", () => api.CompleteTourAsync(id, new TourCompleteDto(form["outcome"], reasons, form["note"], ratings), ct));
        });

        app.MapPost("/actions/homes/{id:int}/nickname", async (int id, IFormCollection form, IHomeyApi api, CancellationToken ct) =>
            await Run($"/home/{id}", "Nickname saved.", () => api.SaveNicknameAsync(id, new NicknameUpdateDto(form["nickname"]), ct)));

        app.MapPost("/actions/homes/{id:int}/assessment", async (int id, IFormCollection form, IHomeyApi api, CancellationToken ct) =>
        {
            var ratings = new Dictionary<int, string?>();
            foreach (var key in form.Keys.Where(k => k.StartsWith("rating_", StringComparison.Ordinal)))
                if (int.TryParse(key["rating_".Length..], out var categoryId)) ratings[categoryId] = form[key];

            var rankText = form["rank"].ToString();
            var rank = Format.ParseInt(rankText);
            if (!string.IsNullOrWhiteSpace(rankText) && rank is null) return Redirect($"/home/{id}", error: "Rank must be a whole number.");

            uint? version = uint.TryParse(form["version"], out var v) ? v : null;
            return await Run($"/home/{id}", "Saved.", () => api.SaveAssessmentAsync(id, new AssessmentUpdateDto(rank, form["notes"], ratings, version), ct));
        });

        app.MapPost("/actions/homes/{id:int}/stage", async (int id, IFormCollection form, IHomeyApi api, CancellationToken ct) =>
        {
            var reasons = form["reason"].Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r!).ToList();
            // A quick button on the list sends the buyer back to the same list; the home page's own buttons stay on the home page.
            var back = form["from"] == "list" ? ListBack(form) : $"/home/{id}";
            return await Run(back, "Updated.", () => api.ChangeStageAsync(id, new StageChangeDto(form["to"].ToString(), reasons, form["note"]), ct));
        });

        // The relist question on a home's page: "yes, the same home" merges the two; "no" is remembered.
        app.MapPost("/actions/homes/{id:int}/relist/merge", async (int id, IFormCollection form, IHomeyApi api, CancellationToken ct) =>
        {
            if (!int.TryParse(form["other"], out var other)) return Redirect($"/home/{id}", error: "Something went wrong.");
            try
            {
                var result = await api.MergeRelistAsync(id, other, ct);
                return Redirect($"/home/{result.HomeId}", message: result.Message);
            }
            catch (ApiException ex) { return Redirect($"/home/{id}", error: ex.Message); }
        });

        app.MapPost("/actions/homes/{id:int}/relist/not-same", async (int id, IFormCollection form, IHomeyApi api, CancellationToken ct) =>
            int.TryParse(form["other"], out var other)
                ? await Run($"/home/{id}", "Noted: not the same home.", () => api.DismissRelistAsync(id, other, ct))
                : Redirect($"/home/{id}", error: "Something went wrong."));

        // "Select several" on the list: the ticked homes all make the same move.
        app.MapPost("/actions/homes/stage", async (IFormCollection form, IHomeyApi api, CancellationToken ct) =>
        {
            var back = ListBack(form);
            var ids = form["id"].Select(v => int.TryParse(v, out var n) ? n : 0).Where(n => n > 0).Distinct().ToList();
            if (ids.Count == 0) return Redirect(back, error: "Tick at least one home first.");
            var reasons = form["reason"].Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r!).ToList();
            try
            {
                var result = await api.BulkStageAsync(new BulkStageDto(ids, form["to"].ToString(), reasons, form["note"]), ct);
                return Redirect(back, message: result.Message);
            }
            catch (ApiException ex) { return Redirect(back, error: ex.Message); }
        });

        app.MapPost("/actions/assumptions", async (IFormCollection form, IHomeyApi api, CancellationToken ct) =>
        {
            var term = Format.ParseInt(form["term"]) ?? 30;
            var dto = new CostAssumptionsDto(
                Format.PercentToFraction(form["rate"]), term, Format.PercentToFraction(form["down"]), Format.PercentToFraction(form["taxrate"]),
                Format.ParseDecimal(form["insurance"]), Format.PercentToFraction(form["pmi"]) ?? 0m);
            return await Run("/settings", "Saved.", () => api.SaveAssumptionsAsync(dto, ct));
        });

        // "Open in OneHome". The page only links to this address; the agent's key is added here, on the server, and used for this one redirect.
        // It is never written into a page, and the answer is marked so nothing keeps it.
        app.MapGet("/onehome/{id:int}", async (int id, HttpContext http, IHomeyApi api, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            try
            {
                var url = await api.OneHomeLinkAsync(id, ct);
                // Only ever redirect to OneHome's own site, whatever the Api said.
                if (!Uri.TryCreate(url, UriKind.Absolute, out var target) || target.Scheme != Uri.UriSchemeHttps || target.Host != "portal.onehome.com")
                    return Redirect($"/home/{id}", error: "That OneHome address did not look right, so it was not opened.");
                return Results.Redirect(target.AbsoluteUri);
            }
            catch (ApiException ex) { return Redirect($"/home/{id}", error: ex.Message); }
        });

        // "Save as HTML": the home and all its photos as one file. The Api fetches the photos from OneHome, so this takes a while for a big listing.
        app.MapGet("/home/{id:int}/page.html", async (int id, string? photos, HttpContext http, IHomeyApi api, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            try
            {
                var (bytes, name) = await api.SavedPageAsync(id, photos == "only", ct);
                return Results.File(bytes, "text/html; charset=utf-8", name);
            }
            catch (ApiException ex) { return Redirect($"/home/{id}", error: ex.Message); }
        });

        // Map tiles, fetched and cached by Homey so the browser never contacts a tile server (see Tiles.cs).
        app.MapGet("/tiles/{z:int}/{x:int}/{y:int}.png", async (int z, int x, int y, HttpContext http, ITileSource tiles, CancellationToken ct) =>
        {
            var tile = await tiles.GetAsync(z, x, y, ct);
            if (tile is null) return Results.NotFound();
            http.Response.Headers.CacheControl = "private, max-age=604800";
            return Results.File(tile, "image/png");
        });

        app.MapGet("/photo/{id:int}", async (int id, HttpContext http, IHomeyApi api, CancellationToken ct) =>
        {
            var photo = await api.PhotoAsync(id, ct);
            if (photo is null) return Results.NotFound();
            http.Response.Headers.CacheControl = "private, max-age=86400";   // the buyers' own browser may keep it; no shared cache
            return Results.File(photo.Value.Bytes, photo.Value.ContentType);
        });

        // The table under the map as a spreadsheet: the same chip, order and selection as the page that links here.
        app.MapGet("/map.csv", async (string? view, string? by, string? size, string? ids, IHomeyApi api, CancellationToken ct) =>
        {
            var (sort, dir) = MapSelection.ParseSort(by);
            var list = await api.HomesAsync(MapSelection.View(view), sort, dir, size, ct);
            var rows = MapSelection.OnTheMap(MapSelection.Apply(list.Homes, MapSelection.ParseIds(ids)));
            return Results.File(MapSelection.Csv(rows), "text/csv; charset=utf-8", "homey-map.csv");
        });

        app.MapGet("/export/homes.csv", async (IHomeyApi api, CancellationToken ct) =>
            Results.File(await api.ExportCsvAsync(ct), "text/csv; charset=utf-8", "homey-homes.csv"));
    }

    private static readonly HashSet<string> ListViews = ["active", "review", "tour", "toured", "passed", "all"];

    /// <summary>Back to the homes list on the chip the buyer was on. Only the known chips are accepted; anything else goes to the first.</summary>
    private static string ListBack(IFormCollection form) =>
        ListViews.Contains(form["view"].ToString()) && form["view"] != "active" ? "/?view=" + form["view"] : "/";

    /// <summary>Where to go after a tour form: the tours list, or a home by its id. Anything else goes to the tours list.</summary>
    private static string BackTo(IFormCollection form) =>
        int.TryParse(form["home"], out var home) && home > 0 && form["from"] == "home" ? $"/home/{home}" : "/tours";

    private static async Task<IResult> Run(string back, string successMessage, Func<Task> action)
    {
        try
        {
            await action();
            return Redirect(back, message: successMessage);
        }
        catch (ApiException ex)
        {
            return Redirect(back, error: ex.Message);
        }
    }

    /// <summary>Redirects with a short message in the query string. Messages are our own plain sentences, never user content.</summary>
    public static IResult Redirect(string path, string? message = null, string? error = null, IReadOnlyList<int>? open = null, IReadOnlyList<int>? duplicates = null)
    {
        var join = path.Contains('?') ? "&" : "?";
        var query = error is not null ? join + "err=" + Uri.EscapeDataString(Trim(error)) : message is not null ? join + "msg=" + Uri.EscapeDataString(Trim(message, 400)) : "";
        // Homes to link to from the message (ids only, so the address never carries anyone's text).
        if (error is null && message is not null && open is { Count: > 0 }) query += "&open=" + string.Join(",", open.Where(id => id > 0).Distinct().Take(5));
        if (error is null && message is not null && duplicates is { Count: > 0 }) query += "&dup=" + string.Join(",", duplicates.Where(id => id > 0).Distinct().Take(5));
        return Results.Redirect(path + query);
    }

    /// <summary>"Refreshed: 59 homes checked, 0 changed." and, when a relisted home was folded into the one you had, a sentence saying so.</summary>
    internal static string RefreshedText(SyncRunDto run)
    {
        var text = $"Refreshed: {run.HomesChecked} homes checked, {run.HomesChanged} changed.";
        if (run.PossibleDuplicateHomeIds is { Count: > 0 } dups)
            text += dups.Count == 1 ? " 1 new favorite looks like a home you already have: check whether it is the same home." : $" {dups.Count} new favorites look like homes you already have: check whether they are the same homes.";
        return run.RelistedHomeIds is { Count: > 0 } relisted
            ? text + (relisted.Count == 1 ? " 1 home was relisted under a new MLS number and merged into the home you already had." : $" {relisted.Count} homes were relisted under new MLS numbers and merged into the homes you already had.")
            : text;
    }

    /// <summary>Errors are cut short (they can echo anything); our own refresh message is longer, because it can report several things at once.</summary>
    private static string Trim(string s, int max = 200) => s.Length <= max ? s : s[..max];
}
