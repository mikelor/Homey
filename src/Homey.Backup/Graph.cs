using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Homey.Backup;

/// <summary>OneDrive refused us in a way only a person can fix (not signed in, or the sign-in expired). Never contains a token.</summary>
public sealed class GraphAuthException(string message) : Exception(message);

/// <summary>
/// Keeps OneDrive sign-in alive. Microsoft hands out a short-lived access token plus a refresh token that is replaced on every use,
/// so the newest pair is saved to a file on the data volume after each refresh. The file is the only place the tokens live.
/// </summary>
public sealed class GraphTokenProvider(HttpClient http, GraphOptions options, TimeProvider clock)
{
    public const string Scope = "Files.ReadWrite.AppFolder offline_access";
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(2);

    private sealed record Saved(string RefreshToken, string? AccessToken, DateTimeOffset? ExpiresAt);

    public async Task<string> GetAccessTokenAsync(CancellationToken ct = default)
    {
        var saved = Load() ?? throw new GraphAuthException("Not signed in to OneDrive yet. Run the backup login once (see docs/deployment.md).");
        if (saved.AccessToken is not null && saved.ExpiresAt is { } expires && expires - clock.GetUtcNow() > Margin) return saved.AccessToken;

        using var response = await http.PostAsync(TokenUrl(options.Tenant), new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = options.ClientId, ["grant_type"] = "refresh_token", ["refresh_token"] = saved.RefreshToken, ["scope"] = Scope,
        }), ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);

        if (!response.IsSuccessStatusCode)
        {
            var error = doc.RootElement.TryGetProperty("error", out var e) ? e.GetString() : null;
            if (error is "invalid_grant" or "interaction_required")
                throw new GraphAuthException("The OneDrive sign-in has expired or was revoked. Run the backup login again.");
            throw new HttpRequestException($"Microsoft sign-in returned HTTP {(int)response.StatusCode}{(error is null ? "" : " (" + error + ")")}.");
        }

        var access = doc.RootElement.GetProperty("access_token").GetString()!;
        var refresh = doc.RootElement.TryGetProperty("refresh_token", out var r) && r.GetString() is { Length: > 0 } rt ? rt : saved.RefreshToken;
        var seconds = doc.RootElement.TryGetProperty("expires_in", out var x) ? x.GetInt32() : 3600;
        Save(new Saved(refresh, access, clock.GetUtcNow().AddSeconds(seconds)));
        return access;
    }

    /// <summary>Called by the login flow once the person has approved the sign-in.</summary>
    public void SaveInitial(string refreshToken, string? accessToken, int expiresInSeconds) =>
        Save(new Saved(refreshToken, accessToken, accessToken is null ? null : clock.GetUtcNow().AddSeconds(expiresInSeconds)));

    public bool IsSignedIn => Load() is not null;

    internal static string TokenUrl(string tenant) => $"https://login.microsoftonline.com/{tenant}/oauth2/v2.0/token";

    private Saved? Load()
    {
        if (!File.Exists(options.TokenFile)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(options.TokenFile));
            var refresh = doc.RootElement.GetProperty("refresh_token").GetString();
            if (string.IsNullOrEmpty(refresh)) return null;
            var access = doc.RootElement.TryGetProperty("access_token", out var a) ? a.GetString() : null;
            DateTimeOffset? expires = doc.RootElement.TryGetProperty("expires_at", out var e) && e.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(e.GetString(), out var parsed) ? parsed : null;
            return new Saved(refresh, access, expires);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    private void Save(Saved s)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(options.TokenFile));
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
        var temp = options.TokenFile + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(new Dictionary<string, string?>
        {
            ["refresh_token"] = s.RefreshToken, ["access_token"] = s.AccessToken, ["expires_at"] = s.ExpiresAt?.ToString("o"),
        }));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);   // owner only
        File.Move(temp, options.TokenFile, overwrite: true);
    }
}

/// <summary>The one-time "sign in on another device" flow: show a short code, the person approves it in a browser, we keep the tokens.</summary>
public sealed class GraphDeviceLogin(HttpClient http, GraphOptions options, GraphTokenProvider tokens, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    public async Task LoginAsync(Action<string> show, CancellationToken ct = default)
    {
        using var start = await http.PostAsync($"https://login.microsoftonline.com/{options.Tenant}/oauth2/v2.0/devicecode",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["client_id"] = options.ClientId, ["scope"] = GraphTokenProvider.Scope }), ct);
        var startBody = await start.Content.ReadAsStringAsync(ct);
        if (!start.IsSuccessStatusCode) throw new GraphAuthException($"Microsoft would not start a sign-in (HTTP {(int)start.StatusCode}). Check the client id and tenant.");

        using var startDoc = JsonDocument.Parse(startBody);
        var deviceCode = startDoc.RootElement.GetProperty("device_code").GetString()!;
        var interval = TimeSpan.FromSeconds(startDoc.RootElement.TryGetProperty("interval", out var i) ? i.GetInt32() : 5);
        var lifetime = TimeSpan.FromSeconds(startDoc.RootElement.TryGetProperty("expires_in", out var x) ? x.GetInt32() : 900);
        show($"Open {startDoc.RootElement.GetProperty("verification_uri").GetString()} and enter the code {startDoc.RootElement.GetProperty("user_code").GetString()}");

        var waited = TimeSpan.Zero;
        while (waited < lifetime)
        {
            await _delay(interval, ct);
            waited += interval;
            using var poll = await http.PostAsync(GraphTokenProvider.TokenUrl(options.Tenant), new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = options.ClientId, ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code", ["device_code"] = deviceCode,
            }), ct);
            using var doc = JsonDocument.Parse(await poll.Content.ReadAsStringAsync(ct));

            if (poll.IsSuccessStatusCode)
            {
                var refresh = doc.RootElement.GetProperty("refresh_token").GetString()!;
                var access = doc.RootElement.GetProperty("access_token").GetString();
                tokens.SaveInitial(refresh, access, doc.RootElement.TryGetProperty("expires_in", out var e) ? e.GetInt32() : 3600);
                return;
            }
            switch (doc.RootElement.TryGetProperty("error", out var err) ? err.GetString() : null)
            {
                case "authorization_pending": break;
                case "slow_down": interval += TimeSpan.FromSeconds(5); break;
                case "authorization_declined": throw new GraphAuthException("The sign-in was declined.");
                case "expired_token": throw new GraphAuthException("The code expired before it was used. Start the login again.");
                default: throw new GraphAuthException("Microsoft refused the sign-in.");
            }
        }
        throw new GraphAuthException("The code expired before it was used. Start the login again.");
    }
}

/// <summary>
/// Stores backups in the app's own OneDrive folder (/Apps/&lt;your app registration name&gt;/). The Files.ReadWrite.AppFolder permission
/// lets the app see that one folder and nothing else in the OneDrive.
/// </summary>
public sealed class GraphBackupStore(HttpClient http, GraphTokenProvider tokens, Func<TimeSpan, CancellationToken, Task>? delay = null) : IBackupStore
{
    private const string Root = "https://graph.microsoft.com/v1.0/me/drive/special/approot";
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    public async Task UploadAsync(string name, byte[] content, CancellationToken ct = default)
    {
        Require(name);
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Put, $"{Root}:/{Uri.EscapeDataString(name)}:/content?@microsoft.graph.conflictBehavior=fail")
        {
            Content = new ByteArrayContent(content) { Headers = { ContentType = new MediaTypeHeaderValue("application/octet-stream") } },
        }, ct);
        if (response.StatusCode == HttpStatusCode.Conflict) throw new IOException("A backup with that name already exists.");
        Ensure(response, "upload");
    }

    public async Task<byte[]> DownloadAsync(string name, CancellationToken ct = default)
    {
        Require(name);
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, $"{Root}:/{Uri.EscapeDataString(name)}:/content"), ct);
        if (response.StatusCode == HttpStatusCode.NotFound) throw new FileNotFoundException("That backup is not in OneDrive.");
        Ensure(response, "download");
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    public async Task<IReadOnlyList<StoredBackup>> ListAsync(CancellationToken ct = default)
    {
        var found = new List<StoredBackup>();
        string? url = $"{Root}/children?$select=name,size,createdDateTime&$top=200";
        while (url is not null)
        {
            var current = url;
            using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, current), ct);
            if (response.StatusCode == HttpStatusCode.NotFound) return found;   // nothing uploaded yet: the folder does not exist
            Ensure(response, "list");
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            foreach (var item in doc.RootElement.GetProperty("value").EnumerateArray())
            {
                var name = item.GetProperty("name").GetString() ?? "";
                if (!BackupNames.TryParse(name, out var created)) continue;
                found.Add(new StoredBackup(name, created, item.TryGetProperty("size", out var s) ? s.GetInt64() : 0));
            }
            url = doc.RootElement.TryGetProperty("@odata.nextLink", out var next) ? next.GetString() : null;
        }
        return found;
    }

    public async Task DeleteAsync(string name, CancellationToken ct = default)
    {
        Require(name);
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Delete, $"{Root}:/{Uri.EscapeDataString(name)}"), ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return;
        Ensure(response, "delete");
    }

    /// <summary>Sends with a fresh token. One polite retry when Microsoft says to slow down (429) or is briefly unavailable (503).</summary>
    private async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> build, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = build();
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await tokens.GetAccessTokenAsync(ct));
            var response = await http.SendAsync(request, ct);
            if (attempt == 0 && response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            {
                var wait = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(5);
                response.Dispose();
                await _delay(wait > TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(30) : wait, ct);
                continue;
            }
            return response;
        }
    }

    private static void Ensure(HttpResponseMessage response, string what)
    {
        if (response.IsSuccessStatusCode) return;
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new GraphAuthException($"OneDrive refused the {what} (HTTP {(int)response.StatusCode}). The sign-in may have expired; run the backup login again.");
        throw new HttpRequestException($"OneDrive {what} failed (HTTP {(int)response.StatusCode}).");
    }

    private static void Require(string name)
    {
        if (!BackupNames.TryParse(name, out _) || name != Path.GetFileName(name)) throw new InvalidOperationException("Not a valid backup file name.");
    }
}
