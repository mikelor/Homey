using Npgsql;

namespace Homey.Data;

/// <summary>
/// Fly hands a database over as a URL (postgres://user:password@host:5432/dbname?sslmode=disable) in the DATABASE_URL secret.
/// Npgsql wants "Host=...;Username=..." instead. This converts one to the other so no connection string is ever written to a file.
/// </summary>
public static class DatabaseUrl
{
    /// <summary>The Npgsql connection string for a postgres:// or postgresql:// URL, or null when the text is not such a URL.</summary>
    public static string? ToConnectionString(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme is not ("postgres" or "postgresql")) return null;
        if (string.IsNullOrEmpty(uri.Host)) return null;

        var database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
        if (database.Length == 0) return null;

        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.Port > 0 ? uri.Port : 5432,
            Database = database,
        };
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            var parts = uri.UserInfo.Split(':', 2);
            builder.Username = Uri.UnescapeDataString(parts[0]);
            if (parts.Length == 2) builder.Password = Uri.UnescapeDataString(parts[1]);
        }

        // Fly's private network does not use TLS; an explicit sslmode in the URL always wins.
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            if (kv.Length == 2 && kv[0].Equals("sslmode", StringComparison.OrdinalIgnoreCase) && Enum.TryParse<SslMode>(Uri.UnescapeDataString(kv[1]), ignoreCase: true, out var mode))
                builder.SslMode = mode;
        }
        return builder.ConnectionString;
    }

    /// <summary>
    /// The connection string to use: an explicit one wins, then DATABASE_URL converted from its URL form.
    /// Null when neither is set, so callers can show their own "set the connection string" message.
    /// </summary>
    public static string? Resolve(string? explicitConnectionString, string? databaseUrl) =>
        !string.IsNullOrWhiteSpace(explicitConnectionString) ? explicitConnectionString : ToConnectionString(databaseUrl);
}
