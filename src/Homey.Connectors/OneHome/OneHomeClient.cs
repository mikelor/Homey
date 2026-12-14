using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Homey.Connectors.OneHome;

public sealed class OneHomeOptions
{
    /// <summary>The agent's magic link (or just its token). A credential: keep it in user secrets or Fly secrets.</summary>
    public string MagicLink { get; set; } = "";
    public Uri BaseAddress { get; set; } = new("https://services.onehome.com");
    /// <summary>The OneHome website the buyers' "Open in OneHome" button goes to.</summary>
    public Uri PortalAddress { get; set; } = new("https://portal.onehome.com");
    /// <summary>Honest identification. Do not impersonate a browser.</summary>
    public string UserAgent { get; set; } = "Homey/0.1 (personal home-search tool; read-only)";
    /// <summary>Pause before every request after the first, to stay polite.</summary>
    public TimeSpan RequestDelay { get; set; } = TimeSpan.FromSeconds(1);
    public int PageSize { get; set; } = 25;
    /// <summary>Hard cap so a wrong page count from the server cannot loop forever.</summary>
    public int MaxPages { get; set; } = 20;
    /// <summary>Replaceable for tests.</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;
}

/// <summary>The link was rejected or has expired. The fix is a new link from the agent.</summary>
public sealed class OneHomeAuthException(string message) : Exception(message);

/// <summary>A CDN/WAF block page or a rate limit. The fix is to stop and ask a person, not to retry.</summary>
public sealed class OneHomeBlockedException(string message) : Exception(message);

public interface IOneHomeClient
{
    Task<IReadOnlyList<ListingSnapshot>> GetFavoritesAsync(CancellationToken ct = default);
    Task<ListingDetailInfo> GetListingDetailAsync(string listingId, CancellationToken ct = default);
    /// <summary>Searches by street address. Callers must confirm a hit by MLS number before trusting it.</summary>
    Task<IReadOnlyList<ListingSuggestion>> SearchByAddressAsync(string address, CancellationToken ct = default);
    /// <summary>Downloads a listing photo from a link OneHome just gave. Null when it is not an acceptable image.</summary>
    Task<PhotoData?> DownloadPhotoAsync(string url, CancellationToken ct = default) => Task.FromResult<PhotoData?>(null);
    /// <summary>Every photo of a listing, for saving a home as a page. Empty when the listing has none (it may have been taken down).</summary>
    Task<ListingPhotoSet> GetListingPhotosAsync(string listingId, CancellationToken ct = default) => Task.FromResult(new ListingPhotoSet(null, []));
    /// <summary>Like <see cref="DownloadPhotoAsync(string, CancellationToken)"/> with a larger limit for one photo (the saved page keeps photos at the size OneHome gives).</summary>
    Task<PhotoData?> DownloadPhotoAsync(string url, int maxBytes, CancellationToken ct = default) => DownloadPhotoAsync(url, ct);
}

/// <summary>
/// Read-only client for OneHome. Exchanges the magic link for a session token, then issues only GraphQL
/// queries. Never logs or includes tokens in exception messages.
/// </summary>
public sealed class OneHomeClient : IOneHomeClient
{
    private readonly HttpClient _http;
    private readonly OneHomeOptions _options;
    private int _requestsSent;
    private string? _session;
    private string? _groupId;
    private string? _savedSearchId;

    public OneHomeClient(HttpClient http, OneHomeOptions options)
    {
        _http = http;
        _options = options;
    }

    public async Task<IReadOnlyList<ListingSnapshot>> GetFavoritesAsync(CancellationToken ct = default)
    {
        var homes = new List<ListingSnapshot>();
        var seen = new HashSet<string>();
        var totalPages = 1;
        for (var page = 0; page < Math.Min(totalPages, _options.MaxPages); page++)
        {
            var json = await QueryAsync("FavoritesPage", OneHomeQueries.FavoritesPage, () => new
            {
                groupId = _groupId,
                isFavorite = true,
                browseParameter = new { pageInput = new { pageNum = page, size = _options.PageSize } },
            }, ct);
            var parsed = OneHomeParser.ParseFavoritesPage(json);
            totalPages = parsed.TotalPages;
            foreach (var home in parsed.Listings)
                if (seen.Add(home.MlsNumber)) homes.Add(home);
        }
        return homes;
    }

    public async Task<ListingDetailInfo> GetListingDetailAsync(string listingId, CancellationToken ct = default)
    {
        var json = await QueryAsync("ListingDetail", OneHomeQueries.ListingDetail, () => new
        {
            listingId,
            groupId = _groupId,
            savedSearchId = _savedSearchId,
            suppressEvent = true,
        }, ct);
        return OneHomeParser.ParseListingDetail(json);
    }

    public async Task<ListingPhotoSet> GetListingPhotosAsync(string listingId, CancellationToken ct = default)
    {
        var json = await QueryAsync("ListingPhotos", OneHomeQueries.ListingPhotos, () => new
        {
            listingId,
            groupId = _groupId,
            savedSearchId = _savedSearchId,
            suppressEvent = true,
        }, ct);
        return OneHomeParser.ParseListingPhotos(json);
    }

    public async Task<IReadOnlyList<ListingSuggestion>> SearchByAddressAsync(string address, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(address)) throw new ArgumentException("An address is required.", nameof(address));
        var json = await QueryAsync("ListingSuggestionsSearch", OneHomeQueries.ListingSuggestions,
            () => new { browseParameter = address.Trim(), groupId = _groupId }, ct);
        return OneHomeParser.ParseSuggestions(json);
    }

    /// <summary>The largest photo kept. OneHome's medium size is about 200 KB, so this leaves room and stops a surprise.</summary>
    public const int MaxPhotoBytes = 1_000_000;
    public const int MaxPhotoRedirects = 3;

    /// <summary>One photo of a saved page: a safety limit on a single image only. The page as a whole has no size limit.</summary>
    public const int MaxPagePhotoBytes = 25_000_000;

    public Task<PhotoData?> DownloadPhotoAsync(string url, CancellationToken ct = default) => DownloadPhotoAsync(url, MaxPhotoBytes, ct);

    public async Task<PhotoData?> DownloadPhotoAsync(string url, int maxBytes, CancellationToken ct = default)
    {
        if (!IsPhotoHost(url, out var uri)) return null;
        if (_requestsSent++ > 0 && _options.RequestDelay > TimeSpan.Zero) await _options.Delay(_options.RequestDelay, ct);

        // OneHome's photo links hand off once to the provider's image host, so redirects are followed by hand: every hop must pass the
        // same allow-list (https, provider hosts only) and there are at most MaxPhotoRedirects. The Sync host turns automatic
        // redirects off, so nothing is ever requested that this loop has not checked first.
        HttpResponseMessage? response = null;
        try
        {
            for (var hop = 0; ; hop++)
            {
                response?.Dispose();
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.UserAgent.ParseAdd(_options.UserAgent);   // no OneHome session token: the photo link carries its own access
                response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

                if ((int)response.StatusCode is >= 300 and < 400)
                {
                    var next = response.Headers.Location;
                    if (hop >= MaxPhotoRedirects || next is null) return null;
                    var target = next.IsAbsoluteUri ? next : new Uri(uri, next);
                    if (!IsPhotoHost(target.AbsoluteUri, out var checkedUri)) return null;
                    uri = checkedUri;
                    continue;
                }
                break;
            }

            if (response.RequestMessage?.RequestUri is { } finalUri && !IsPhotoHost(finalUri.AbsoluteUri, out _)) return null;   // a redirect followed behind our back
            if (!response.IsSuccessStatusCode) return null;
            if (response.Content.Headers.ContentLength > maxBytes) return null;

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(chunk, ct)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > maxBytes) return null;
            }
            var bytes = buffer.ToArray();
            var type = SniffImage(bytes);
            return type is null ? null : new PhotoData(bytes, type);
        }
        finally { response?.Dispose(); }
    }

    /// <summary>Only https links on the listing-data provider's own hosts are fetched, so a doctored response cannot point Homey at anything else.</summary>
    public static bool IsPhotoHost(string url, out Uri uri)
    {
        uri = null!;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(u.UserInfo)) return false;
        var host = u.IdnHost.ToLowerInvariant();
        string[] allowed = ["cotality.com", "onehome.com", "corelogic.com"];
        if (!allowed.Any(d => host == d || host.EndsWith("." + d, StringComparison.Ordinal))) return false;
        uri = u;
        return true;
    }

    /// <summary>The content type from the file's first bytes (never from the server's say-so), or null if it is not JPEG, PNG or WebP.</summary>
    public static string? SniffImage(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "image/jpeg";
        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return "image/png";
        if (b.Length >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P') return "image/webp";
        return null;
    }

    /// <summary>Pulls the email token out of a magic link, or accepts a bare token.</summary>
    public static string ExtractEmailToken(string linkOrToken)
    {
        if (string.IsNullOrWhiteSpace(linkOrToken))
            throw new ArgumentException("No OneHome magic link or token is configured.");
        var input = linkOrToken.Trim();
        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri)) return input;
        foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2);
            if (kv[0] == "token" && kv.Length == 2 && kv[1].Length > 0)
                return Uri.UnescapeDataString(kv[1].Replace("+", "%2B"));
        }
        throw new ArgumentException("The OneHome link has no token parameter.");
    }

    // ---- internals ----

    private async Task<string> QueryAsync(string operation, string query, Func<object> variables, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            if (_session is null) await ExchangeAsync(ct);
            var payload = JsonSerializer.Serialize(new { operationName = operation, query, variables = variables() });
            var (status, body) = await SendAsync("/graphql", payload, _session, ct);

            if (IsBlocked(status, body)) throw new OneHomeBlockedException($"OneHome blocked or rate-limited the request (HTTP {(int)status}). Stop and check before retrying.");
            if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                _session = null;
                if (attempt == 0) continue; // the session may simply have expired: exchange the link once more
                throw new OneHomeAuthException("OneHome rejected the session after a fresh exchange. Ask the agent for a new link.");
            }
            if ((int)status >= 400) throw new HttpRequestException($"OneHome {operation} returned HTTP {(int)status}.");
            return body;
        }
    }

    private async Task ExchangeAsync(CancellationToken ct)
    {
        var token = ExtractEmailToken(_options.MagicLink);
        var payload = JsonSerializer.Serialize(new { emailToken = token });
        var (status, body) = await SendAsync("/api/authentication/checkToken", payload, null, ct);

        if (IsBlocked(status, body)) throw new OneHomeBlockedException($"OneHome blocked or rate-limited the link exchange (HTTP {(int)status}). Stop and check before retrying.");
        if ((int)status is < 200 or >= 300)
            throw new OneHomeAuthException($"OneHome did not accept the link (HTTP {(int)status}). Ask the agent for a new link.");

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var session = root.TryGetProperty("sessionToken", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
        if (string.IsNullOrEmpty(session))
            throw new OneHomeAuthException("OneHome returned no session for the link. Ask the agent for a new link.");
        _session = session;
        _groupId = AsString(root, "groupID");
        _savedSearchId = AsString(root, "savedSearchID");
    }

    private async Task<(HttpStatusCode Status, string Body)> SendAsync(string path, string json, string? bearer, CancellationToken ct)
    {
        if (_requestsSent++ > 0 && _options.RequestDelay > TimeSpan.Zero)
            await _options.Delay(_options.RequestDelay, ct);

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_options.BaseAddress, path))
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        request.Headers.UserAgent.ParseAdd(_options.UserAgent);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);

        using var response = await _http.SendAsync(request, ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }

    /// <summary>A rate limit, a gateway error, or a non-JSON refusal (a CDN/WAF page) is a block, not a bad token.</summary>
    private static bool IsBlocked(HttpStatusCode status, string body)
    {
        if (status == HttpStatusCode.TooManyRequests || status == HttpStatusCode.ServiceUnavailable) return true;
        if (status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            return !LooksLikeJson(body);
        return false;
    }

    private static bool LooksLikeJson(string body)
    {
        var t = body.AsSpan().TrimStart();
        return t.Length > 0 && (t[0] == '{' || t[0] == '[');
    }

    private static string? AsString(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null,
        } : null;
}
