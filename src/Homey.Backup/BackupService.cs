using System.Globalization;

namespace Homey.Backup;

public sealed class BackupOptions
{
    public bool Enabled { get; set; }
    /// <summary>A credential: the key that locks every backup. A Fly secret and written down offline. Never in a committed file.</summary>
    public string Passphrase { get; set; } = "";
    /// <summary>
    /// "folder" (the default): a local folder. Point <see cref="Folder"/> at a folder your OneDrive/Dropbox/Google Drive app syncs and it
    /// becomes the off-site copy, when Homey runs on your PC. Or "onedrive": upload straight to OneDrive (needs the Azure app, and is the
    /// choice for Fly, whose volume is not synced anywhere).
    /// </summary>
    public string Store { get; set; } = "folder";
    public string Folder { get; set; } = "backups";
    /// <summary>Backups older than this are deleted, but the newest <see cref="MinKeep"/> are always kept.</summary>
    public int KeepDays { get; set; } = 14;
    public int MinKeep { get; set; } = 3;
    public string PgDumpPath { get; set; } = "pg_dump";
    /// <summary>For a local Postgres container (the Aspire setup): run pg_dump inside this container instead of needing the client tools on the PC.</summary>
    public string DockerContainer { get; set; } = "";
    public GraphOptions Graph { get; set; } = new();
}

public sealed class GraphOptions
{
    /// <summary>The Azure app registration's client id (not a secret).</summary>
    public string ClientId { get; set; } = "";
    /// <summary>"consumers" for a personal Microsoft account, "organizations" or a tenant id for a work account.</summary>
    public string Tenant { get; set; } = "consumers";
    /// <summary>Where the rotating sign-in token is kept between runs (the data volume).</summary>
    public string TokenFile { get; set; } = "backup-token.json";
}

public sealed record StoredBackup(string Name, DateTimeOffset Created, long Size);

public interface IBackupStore
{
    Task UploadAsync(string name, byte[] content, CancellationToken ct = default);
    Task<byte[]> DownloadAsync(string name, CancellationToken ct = default);
    Task<IReadOnlyList<StoredBackup>> ListAsync(CancellationToken ct = default);
    Task DeleteAsync(string name, CancellationToken ct = default);
}

/// <summary>Produces a PostgreSQL custom-format dump of the database.</summary>
public interface IDumpSource
{
    Task<byte[]> DumpAsync(CancellationToken ct = default);
}

public enum BackupOutcome { Succeeded, Failed }

public sealed record BackupResult(BackupOutcome Outcome, string? Name, long Bytes, int Pruned, string? Message);

/// <summary>Names backups so the date is in the name: homey-20261209-150000.hybk (UTC).</summary>
public static class BackupNames
{
    public const string Prefix = "homey-";
    public const string Extension = ".hybk";

    public static string For(DateTimeOffset at) => $"{Prefix}{at.UtcDateTime:yyyyMMdd-HHmmss}{Extension}";

    public static bool TryParse(string name, out DateTimeOffset created)
    {
        created = default;
        if (!name.StartsWith(Prefix, StringComparison.Ordinal) || !name.EndsWith(Extension, StringComparison.Ordinal)) return false;
        var stamp = name[Prefix.Length..^Extension.Length];
        if (!DateTime.TryParseExact(stamp, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dt)) return false;
        created = new DateTimeOffset(dt, TimeSpan.Zero);
        return true;
    }
}

/// <summary>
/// Dump, encrypt, upload, then download and decrypt the upload again to prove it is usable, then prune old ones.
/// A backup counts as done only after that check. Nothing is pruned unless the new backup verified.
/// </summary>
public sealed class BackupService(IDumpSource dump, IBackupStore store, BackupOptions options, TimeProvider clock)
{
    /// <summary>The first bytes of a pg_dump custom-format file. Anything else is not a dump and is never uploaded.</summary>
    private static readonly byte[] DumpMagic = "PGDMP"u8.ToArray();

    public async Task<BackupResult> RunAsync(CancellationToken ct = default)
    {
        try
        {
            // Check the passphrase before doing any work, so a missing secret fails at once and clearly.
            _ = BackupCrypto.Encrypt([], options.Passphrase);

            var plain = await dump.DumpAsync(ct);
            if (plain.Length < DumpMagic.Length || !plain.AsSpan(0, DumpMagic.Length).SequenceEqual(DumpMagic))
                return Fail("The database dump did not look like a PostgreSQL dump, so nothing was uploaded.");

            var name = BackupNames.For(clock.GetUtcNow());
            var encrypted = BackupCrypto.Encrypt(plain, options.Passphrase);
            await store.UploadAsync(name, encrypted, ct);

            // Prove the uploaded copy is the one we meant to store, and that the passphrase opens it.
            try
            {
                var back = await store.DownloadAsync(name, ct);
                var opened = BackupCrypto.Decrypt(back, options.Passphrase);
                if (!opened.AsSpan().SequenceEqual(plain)) throw new BackupCryptoException("The uploaded copy does not match what was backed up.");
            }
            catch (Exception ex) when (ex is BackupCryptoException or IOException or HttpRequestException or InvalidOperationException)
            {
                await TryDeleteAsync(name, ct);
                return Fail($"The backup was uploaded but could not be read back ({ex.Message}). It was removed so it cannot be mistaken for a good one.");
            }

            var pruned = await PruneAsync(name, ct);
            return new BackupResult(BackupOutcome.Succeeded, name, encrypted.Length, pruned, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail(Describe(ex));
        }
    }

    /// <summary>Deletes backups older than the retention window, always keeping the newest few and the one just made.</summary>
    private async Task<int> PruneAsync(string justMade, CancellationToken ct)
    {
        try
        {
            var all = (await store.ListAsync(ct)).Where(b => BackupNames.TryParse(b.Name, out _)).OrderByDescending(b => b.Created).ToList();
            var cutoff = clock.GetUtcNow() - TimeSpan.FromDays(options.KeepDays);
            var doomed = all.Skip(Math.Max(options.MinKeep, 1)).Where(b => b.Created < cutoff && b.Name != justMade).ToList();
            var deleted = 0;
            foreach (var old in doomed)
            {
                await store.DeleteAsync(old.Name, ct);
                deleted++;
            }
            return deleted;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return 0; // failing to tidy up never undoes a good backup
        }
    }

    private async Task TryDeleteAsync(string name, CancellationToken ct)
    {
        try { await store.DeleteAsync(name, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { }
    }

    private static BackupResult Fail(string message) => new(BackupOutcome.Failed, null, 0, 0, message);

    /// <summary>A short message safe to store and show: the type and message, never a passphrase or token.</summary>
    private static string Describe(Exception ex)
    {
        var text = ex is BackupCryptoException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}";
        return text.Length <= 400 ? text : text[..400];
    }
}
