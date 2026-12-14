using System.Globalization;
using System.Net;
using System.Text;
using Homey.Connectors.OneHome;
using Homey.Contracts;
using Homey.Data;
using Microsoft.EntityFrameworkCore;

namespace Homey.Api;

/// <summary>One photo ready for the page: the image bytes as OneHome gave them, and its caption.</summary>
public sealed record PagePhoto(byte[] Bytes, string ContentType, string? Caption);

/// <summary>
/// Writes a home as one self-contained HTML file: its facts, the agent's description, and every photo embedded at the size OneHome gave it,
/// shown as thumbnails that open in a lightbox with previous/next. Nothing in it leaves the file (no links, no fonts, no scripts from elsewhere),
/// and nothing private is in it: no nickname, stage, notes, ratings, or the agent's key.
/// </summary>
public static class ListingPage
{
    /// <summary>Why a home cannot be saved as a page right now, or null when it can. The photos are only available while OneHome still shows the listing.</summary>
    public static (SourceListing? Listing, string? Why) Pick(IEnumerable<SourceListing> listings)
    {
        var oneHome = listings.Where(l => l.Source == ListingSource.OneHome && !string.IsNullOrEmpty(l.SourceKey)).ToList();
        if (oneHome.Count == 0) return (null, "This home has no OneHome listing, so there are no photos to save.");
        var live = oneHome.Where(l => !Homey.Data.Relists.RelistMerger.IsEnded(l.Availability))
            .OrderByDescending(l => l.ListedOn ?? DateOnly.MinValue).ThenByDescending(l => l.LastSeenAt).FirstOrDefault();
        return live is null ? (null, "This listing has ended (withdrawn, sold, expired or cancelled), so OneHome no longer shows its photos.") : (live, null);
    }

    public static string FileName(string? address, string mlsNumber)
    {
        var raw = $"{address} {mlsNumber}".ToLowerInvariant();
        var sb = new StringBuilder();
        foreach (var c in raw) sb.Append(c is >= 'a' and <= 'z' or >= '0' and <= '9' ? c : '-');
        var name = string.Join('-', sb.ToString().Split('-', StringSplitOptions.RemoveEmptyEntries));
        if (name.Length > 80) name = name[..80].TrimEnd('-');
        return (name.Length == 0 ? "home" : name) + ".html";
    }

    /// <summary>The file name for a pictures-only page: nothing about the home, so the name gives nothing away either.</summary>
    public static string PhotosOnlyFileName(int propertyId) => $"photos-{propertyId}.html";

    /// <param name="photosOnly">Only the pictures: no address, facts, description, MLS number or date anywhere in the file.</param>
    public static byte[] Build(HomeDetailDto home, string? description, IReadOnlyList<PagePhoto> photos, int missing, DateTimeOffset savedAt, bool photosOnly = false)
    {
        string E(string? s) => WebUtility.HtmlEncode(s ?? "");
        var title = photosOnly ? "Photos" : home.Address ?? home.DisplayName;
        var facts = new List<(string Label, string Value)>();
        if (!photosOnly) {
        if (home.ListPrice is { } price) facts.Add(("Price", Money(price)));
        if (home.Beds is { } beds) facts.Add(("Bedrooms", beds.ToString("0.#", CultureInfo.InvariantCulture)));
        if (home.Baths is { } baths) facts.Add(("Bathrooms", baths.ToString("0.#", CultureInfo.InvariantCulture)));
        if (home.SquareFeet is { } sq)
        {
            facts.Add(("Square feet", sq.ToString("N0", CultureInfo.InvariantCulture)));
            if (home.ListPrice is { } p && sq > 0) facts.Add(("Price per sq ft", Money(Math.Round(p / sq))));
        }
        if (home.YearBuilt is { } year) facts.Add(("Year built", year.ToString(CultureInfo.InvariantCulture)));
        if (home.HoaMonthlyTotal > 0) facts.Add(("HOA", Money(home.HoaMonthlyTotal) + " a month"));
        if (home.TaxAnnual is { } tax) facts.Add(("Property tax", Money(tax) + " a year"));
        if (!string.IsNullOrEmpty(home.Availability)) facts.Add(("Status", Humanize(home.Availability)));
        if (!string.IsNullOrEmpty(home.MlsNumber)) facts.Add(("MLS #", home.MlsNumber));
        }

        var sb = new StringBuilder(1 << 20);
        sb.Append("<!DOCTYPE html>\n<html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
        sb.Append("<title>").Append(E(title)).Append("</title>\n<style>").Append(Css).Append("</style></head><body>\n");
        if (photosOnly) sb.Append("<main>\n");
        else
        {
            sb.Append("<header><h1>").Append(E(title)).Append("</h1>");
            sb.Append("<p class=\"sub\">Saved from Homey on ").Append(E(savedAt.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture))).Append("</p></header>\n<main>\n");
        }
        if (facts.Count > 0)
        {
            sb.Append("<dl class=\"facts\">");
            foreach (var (label, value) in facts) sb.Append("<div><dt>").Append(E(label)).Append("</dt><dd>").Append(E(value)).Append("</dd></div>");
            sb.Append("</dl>\n");
        }
        if (!photosOnly && !string.IsNullOrWhiteSpace(description)) sb.Append("<section><h2>About this home</h2><p class=\"desc\">").Append(E(description)).Append("</p></section>\n");

        sb.Append(photosOnly ? "<section class=\"only\">\n<div class=\"grid\">\n" : "<section><h2>Photos (" + photos.Count.ToString(CultureInfo.InvariantCulture) + ")</h2>\n<div class=\"grid\">\n");
        for (var i = 0; i < photos.Count; i++)
        {
            var ph = photos[i];
            sb.Append("<button type=\"button\" class=\"thumb\" data-i=\"").Append(i.ToString(CultureInfo.InvariantCulture)).Append("\" aria-label=\"Open photo ").Append((i + 1).ToString(CultureInfo.InvariantCulture)).Append("\">");
            sb.Append("<img loading=\"lazy\" alt=\"").Append(E(ph.Caption ?? $"Photo {i + 1}")).Append("\" data-caption=\"").Append(E(ph.Caption)).Append("\" src=\"data:").Append(ph.ContentType).Append(";base64,");
            sb.Append(Convert.ToBase64String(ph.Bytes)).Append("\"></button>\n");
        }
        sb.Append("</div>\n");
        if (missing > 0) sb.Append("<p class=\"note\">").Append(missing.ToString(CultureInfo.InvariantCulture)).Append(missing == 1 ? " photo" : " photos").Append(" could not be downloaded and ").Append(missing == 1 ? "is" : "are").Append(" not included.</p>\n");
        sb.Append("</section></main>\n");
        sb.Append("<div id=\"lb\" class=\"lb\" hidden role=\"dialog\" aria-modal=\"true\" aria-label=\"Photo viewer\">")
          .Append("<button type=\"button\" class=\"lb-close\" aria-label=\"Close\">&times;</button>")
          .Append("<button type=\"button\" class=\"lb-nav lb-prev\" aria-label=\"Previous photo\">&#8249;</button>")
          .Append("<figure><img id=\"lb-img\" alt=\"\"><figcaption><span id=\"lb-count\"></span> <span id=\"lb-cap\"></span></figcaption></figure>")
          .Append("<button type=\"button\" class=\"lb-nav lb-next\" aria-label=\"Next photo\">&#8250;</button></div>\n");
        sb.Append("<script>").Append(Js).Append("</script>\n</body></html>\n");
        return new UTF8Encoding(false).GetBytes(sb.ToString());
    }

    private static string Money(decimal v) => "$" + v.ToString("N0", CultureInfo.InvariantCulture);

    private static string Humanize(string snake) => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(snake.Replace('_', ' '));

    private const string Css = """
:root{color-scheme:light dark;--bg:#fff;--fg:#1d2430;--muted:#5d6675;--line:#d9dde3;--card:#f5f7fa}
@media (prefers-color-scheme:dark){:root{--bg:#14181f;--fg:#e8ebf0;--muted:#9aa3b2;--line:#2b323d;--card:#1c222b}}
*{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--fg);font:16px/1.5 system-ui,-apple-system,"Segoe UI",Roboto,sans-serif}
header,main{max-width:1100px;margin:0 auto;padding:0 20px}header{padding-top:28px}h1{margin:0;font-size:1.7rem}h2{font-size:1.2rem;margin:28px 0 10px}
.sub{margin:4px 0 0;color:var(--muted);font-size:.9rem}
.facts{display:grid;grid-template-columns:repeat(auto-fill,minmax(150px,1fr));gap:10px;margin:20px 0 0}
.facts div{background:var(--card);border:1px solid var(--line);border-radius:8px;padding:10px 12px}.facts dt{font-size:.78rem;color:var(--muted)}.facts dd{margin:0;font-weight:600}
.desc{white-space:pre-line;max-width:70ch}
.grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(180px,1fr));gap:8px}
.thumb{padding:0;border:1px solid var(--line);border-radius:6px;overflow:hidden;background:var(--card);cursor:zoom-in;aspect-ratio:4/3}
.thumb img{display:block;width:100%;height:100%;object-fit:cover}.thumb:focus-visible{outline:3px solid #2f7de1;outline-offset:2px}
.only{padding-top:20px}.note{color:var(--muted);font-size:.9rem}main{padding-bottom:40px}
.lb{position:fixed;inset:0;background:rgba(0,0,0,.92);display:flex;align-items:center;justify-content:center;z-index:10}.lb[hidden]{display:none}
.lb figure{margin:0;max-width:calc(100vw - 150px);max-height:100vh;display:flex;flex-direction:column;align-items:center}
.lb img{max-width:100%;max-height:calc(100vh - 70px);object-fit:contain}.lb figcaption{color:#e8ebf0;padding:10px 0;font-size:.95rem;text-align:center}
.lb button{background:rgba(255,255,255,.12);border:0;color:#fff;cursor:pointer;border-radius:50%}.lb button:hover{background:rgba(255,255,255,.25)}
.lb-nav{position:absolute;top:50%;transform:translateY(-50%);width:56px;height:56px;font-size:2.4rem;line-height:1}.lb-prev{left:16px}.lb-next{right:16px}
.lb-close{position:absolute;top:14px;right:16px;width:44px;height:44px;font-size:1.8rem;line-height:1}
@media (max-width:600px){.lb figure{max-width:100vw}.lb-nav{width:44px;height:44px;font-size:1.9rem;background:rgba(0,0,0,.4)}.lb-prev{left:6px}.lb-next{right:6px}}
@media print{.lb{display:none!important}.thumb{break-inside:avoid}}
""";

    private const string Js = """
(function(){
var thumbs=[].slice.call(document.querySelectorAll('.thumb img')),lb=document.getElementById('lb'),big=document.getElementById('lb-img'),
count=document.getElementById('lb-count'),cap=document.getElementById('lb-cap'),cur=0,opener=null,startX=null;
function show(i){cur=(i+thumbs.length)%thumbs.length;var t=thumbs[cur];big.src=t.src;big.alt=t.alt;count.textContent=(cur+1)+' / '+thumbs.length;cap.textContent=t.getAttribute('data-caption')?'— '+t.getAttribute('data-caption'):'';}
function open(i,btn){opener=btn;lb.hidden=false;show(i);lb.querySelector('.lb-close').focus();}
function close(){lb.hidden=true;big.removeAttribute('src');if(opener)opener.focus();}
thumbs.forEach(function(t,i){t.parentNode.addEventListener('click',function(){open(i,this);});});
lb.querySelector('.lb-prev').addEventListener('click',function(){show(cur-1);});
lb.querySelector('.lb-next').addEventListener('click',function(){show(cur+1);});
lb.querySelector('.lb-close').addEventListener('click',close);
lb.addEventListener('click',function(e){if(e.target===lb||e.target.tagName==='FIGURE')close();});
document.addEventListener('keydown',function(e){if(lb.hidden)return;if(e.key==='ArrowLeft')show(cur-1);else if(e.key==='ArrowRight')show(cur+1);else if(e.key==='Escape')close();});
lb.addEventListener('touchstart',function(e){startX=e.touches[0].clientX;},{passive:true});
lb.addEventListener('touchend',function(e){if(startX===null)return;var dx=e.changedTouches[0].clientX-startX;startX=null;if(Math.abs(dx)>40)show(dx<0?cur+1:cur-1);},{passive:true});
})();
""";
}

/// <summary>Fetches a home's photos from OneHome (read-only) and builds its saved page. Only homes on this household's list, or OneHome favorites.</summary>
public sealed class ListingPageService(HomeyDbContext db, HomeReadService read, IOneHomeClient client, TimeProvider clock)
{
    public async Task<(byte[] Html, string FileName)> BuildAsync(Member member, int propertyId, CancellationToken ct, bool photosOnly = false)
    {
        var home = await read.DetailAsync(member.Id, propertyId, ct) ?? throw new HomeyApiException(404, "That home does not exist.");
        var listings = await db.SourceListings.AsNoTracking().Where(l => l.PropertyId == propertyId).ToListAsync(ct);
        var (listing, why) = ListingPage.Pick(listings);
        if (listing is null) throw new HomeyApiException(409, why!);

        ListingPhotoSet set;
        try { set = await client.GetListingPhotosAsync(listing.SourceKey, ct); }
        catch (OneHomeAuthException) { throw new HomeyApiException(502, "OneHome did not accept Homey's link, so the photos could not be fetched. Ask the agent for a new link."); }
        catch (OneHomeBlockedException) { throw new HomeyApiException(503, "OneHome is limiting requests right now. Try again later."); }
        catch (HttpRequestException) { throw new HomeyApiException(502, "OneHome could not be reached. Try again later."); }
        if (set.Photos.Count == 0) throw new HomeyApiException(409, "OneHome has no photos for this listing, so there is nothing to save.");

        var photos = new List<PagePhoto>(set.Photos.Count);
        var missing = 0;
        foreach (var p in set.Photos)
        {
            ct.ThrowIfCancellationRequested();
            PhotoData? data;
            try { data = await client.DownloadPhotoAsync(p.Url, OneHomeClient.MaxPagePhotoBytes, ct); }
            catch (HttpRequestException) { data = null; }
            catch (OneHomeBlockedException) { throw new HomeyApiException(503, "OneHome is limiting requests right now. Try again later."); }
            if (data is null) { missing++; continue; }
            photos.Add(new PagePhoto(data.Bytes, data.ContentType, p.Caption));
        }
        if (photos.Count == 0) throw new HomeyApiException(502, "None of the photos could be downloaded from OneHome. Try again later.");

        return (ListingPage.Build(home, set.Description, photos, missing, clock.GetUtcNow(), photosOnly), photosOnly ? ListingPage.PhotosOnlyFileName(propertyId) : ListingPage.FileName(home.Address, home.MlsNumber));
    }
}
