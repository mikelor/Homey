namespace Homey.Backup;

/// <summary>A folder on disk. Used for tests, for a manual copy to a USB drive, and as the PC-side fallback.</summary>
public sealed class FolderBackupStore(string folder) : IBackupStore
{
    public async Task UploadAsync(string name, byte[] content, CancellationToken ct = default)
    {
        Directory.CreateDirectory(folder);
        // Write to a temporary name first, so a crash can never leave a half-written file that looks like a backup.
        var final = PathFor(name);
        var temp = final + ".partial";
        await File.WriteAllBytesAsync(temp, content, ct);
        File.Move(temp, final, overwrite: false);
    }

    public Task<byte[]> DownloadAsync(string name, CancellationToken ct = default) => File.ReadAllBytesAsync(PathFor(name), ct);

    public Task<IReadOnlyList<StoredBackup>> ListAsync(CancellationToken ct = default)
    {
        if (!Directory.Exists(folder)) return Task.FromResult<IReadOnlyList<StoredBackup>>([]);
        var found = Directory.GetFiles(folder)
            .Select(f => new FileInfo(f))
            .Where(f => BackupNames.TryParse(f.Name, out _))
            .Select(f => { BackupNames.TryParse(f.Name, out var created); return new StoredBackup(f.Name, created, f.Length); })
            .ToList();
        return Task.FromResult<IReadOnlyList<StoredBackup>>(found);
    }

    public Task DeleteAsync(string name, CancellationToken ct = default)
    {
        var path = PathFor(name);
        if (File.Exists(path)) File.Delete(path);
        return Task.CompletedTask;
    }

    /// <summary>Only plain backup file names are allowed, so a name can never point outside the folder.</summary>
    private string PathFor(string name)
    {
        if (!BackupNames.TryParse(name, out _) || name != Path.GetFileName(name))
            throw new InvalidOperationException("Not a valid backup file name.");
        return Path.Combine(folder, name);
    }
}
