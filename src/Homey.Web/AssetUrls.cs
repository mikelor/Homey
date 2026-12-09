using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.Extensions.FileProviders;

namespace Homey.Web;

/// <summary>
/// Addresses for the site's own stylesheets and scripts that change whenever the file's contents do (<c>/app.css?v=3fa9c1b2e0</c>).
/// Without this a browser may keep showing an old copy of a file after Homey is updated: new pages with an old stylesheet.
/// The version is a hash of the file's contents, so it changes with every edit and never otherwise.
/// </summary>
public sealed class AssetUrls(IWebHostEnvironment env)
{
    private readonly ConcurrentDictionary<string, (long Length, DateTimeOffset Modified, string Version)> _versions = new();

    /// <summary>The address to put in a page, such as <c>/app.css?v=3fa9c1b2e0</c>. A file that is not there gets the plain address (never an error).</summary>
    public string Url(string path)
    {
        var clean = "/" + path.TrimStart('/');
        if (clean.Contains("..", StringComparison.Ordinal) || clean.Contains('?') || clean.Contains('\\')) return clean;   // only plain site paths are versioned

        var file = env.WebRootFileProvider.GetFileInfo(clean);
        if (!file.Exists || file.IsDirectory) return clean;

        // Reading the whole file again on every page would be wasteful: it is read again only when its size or time stamp changes.
        var known = _versions.TryGetValue(clean, out var seen) && seen.Length == file.Length && seen.Modified == file.LastModified;
        if (!known)
        {
            seen = (file.Length, file.LastModified, HashOf(file));
            _versions[clean] = seen;
        }
        return $"{clean}?v={seen.Version}";
    }

    private static string HashOf(IFileInfo file)
    {
        using var stream = file.CreateReadStream();
        return Convert.ToHexString(SHA256.HashData(stream))[..10].ToLowerInvariant();
    }
}
