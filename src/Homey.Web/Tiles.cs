using Microsoft.Extensions.Caching.Memory;

namespace Homey.Web;

/// <summary>
/// Where the map's picture tiles come from. The buyers' browser never talks to a tile server: it asks Homey (<c>/tiles/z/x/y.png</c>,
/// signed-in buyers only) and Homey fetches, checks and caches each tile. So the page's security policy stays "images from ourselves only",
/// the tile server never learns which buyer is looking, and the same tile is not fetched twice.
/// </summary>
public interface ITileSource
{
    /// <summary>The PNG for a tile, or null when it is out of range, unavailable, or not a PNG.</summary>
    Task<byte[]?> GetAsync(int z, int x, int y, CancellationToken ct);
}

public sealed class TileOptions
{
    /// <summary>OpenStreetMap's own tile server. Light personal use is what its usage policy allows; change this one setting to use another provider.</summary>
    public string UrlTemplate { get; set; } = "https://tile.openstreetmap.org/{z}/{x}/{y}.png";
    public int MaxZoom { get; set; } = 19;
    /// <summary>A tile is about 10 to 30 KB; anything bigger is not a tile.</summary>
    public int MaxTileBytes { get; set; } = 300_000;
    /// <summary>The tile policy asks for at most two connections at a time.</summary>
    public int MaxParallel { get; set; } = 2;
    public TimeSpan CacheFor { get; set; } = TimeSpan.FromDays(7);
    /// <summary>Total size of the in-memory cache (bytes).</summary>
    public long CacheBytes { get; set; } = 64L * 1024 * 1024;
    /// <summary>Honest identification, as the tile policy requires. No personal details.</summary>
    public string UserAgent { get; set; } = "Homey/0.1 (personal home-search tool)";
}

public sealed class TileSource : ITileSource, IDisposable
{
    private readonly HttpClient _http;
    private readonly TileOptions _options;
    private readonly MemoryCache _cache;
    private readonly SemaphoreSlim _gate;

    public TileSource(HttpClient http, TileOptions options)
    {
        _http = http;
        _options = options;
        _cache = new MemoryCache(new MemoryCacheOptions { SizeLimit = options.CacheBytes });
        _gate = new SemaphoreSlim(Math.Max(1, options.MaxParallel));
    }

    /// <summary>True when the tile address is inside the map's grid at that zoom.</summary>
    public static bool InRange(int z, int x, int y, int maxZoom)
    {
        if (z < 0 || z > maxZoom) return false;
        var size = 1L << z;
        return x >= 0 && y >= 0 && x < size && y < size;
    }

    public async Task<byte[]?> GetAsync(int z, int x, int y, CancellationToken ct)
    {
        if (!InRange(z, x, y, _options.MaxZoom)) return null;
        var key = $"{z}/{x}/{y}";
        if (_cache.TryGetValue(key, out byte[]? hit)) return hit;

        var url = _options.UrlTemplate.Replace("{z}", z.ToString()).Replace("{x}", x.ToString()).Replace("{y}", y.ToString());
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return null;

        await _gate.WaitAsync(ct);
        try
        {
            if (_cache.TryGetValue(key, out hit)) return hit;   // someone else fetched it while we waited
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd(_options.UserAgent);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) return null;                                   // redirects are not followed (see Program.cs)
            if (response.Content.Headers.ContentLength > _options.MaxTileBytes) return null;

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(chunk, ct)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > _options.MaxTileBytes) return null;
            }
            var bytes = buffer.ToArray();
            if (!IsPng(bytes)) return null;                                                   // the file's own bytes decide, not the server's say-so

            _cache.Set(key, bytes, new MemoryCacheEntryOptions { Size = bytes.Length, SlidingExpiration = _options.CacheFor });
            return bytes;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return null;   // the map shows a grey square, nothing else breaks
        }
        finally
        {
            _gate.Release();
        }
    }

    public static bool IsPng(ReadOnlySpan<byte> b) =>
        b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 && b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A;

    public void Dispose()
    {
        _cache.Dispose();
        _gate.Dispose();
    }
}
