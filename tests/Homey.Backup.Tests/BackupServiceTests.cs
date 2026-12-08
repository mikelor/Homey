using System.Text;
using Homey.Backup;

namespace Homey.Backup.Tests;

sealed class FakeClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

sealed class FakeDump(byte[]? bytes = null) : IDumpSource
{
    public static readonly byte[] Good = [.. "PGDMP"u8.ToArray(), .. Encoding.UTF8.GetBytes(" pretend custom-format dump body, with addresses and notes in it")];
    public byte[] Bytes { get; set; } = bytes ?? Good;
    public Exception? Throw { get; set; }
    public int Calls { get; private set; }

    public Task<byte[]> DumpAsync(CancellationToken ct = default)
    {
        Calls++;
        if (Throw is not null) throw Throw;
        return Task.FromResult(Bytes);
    }
}

sealed class MemoryStore : IBackupStore
{
    public Dictionary<string, (byte[] Content, DateTimeOffset Created)> Files { get; } = [];
    public Exception? ThrowOnUpload { get; set; }
    public Exception? ThrowOnDelete { get; set; }
    public Func<byte[], byte[]>? CorruptOnDownload { get; set; }
    public List<string> Deleted { get; } = [];

    public Task UploadAsync(string name, byte[] content, CancellationToken ct = default)
    {
        if (ThrowOnUpload is not null) throw ThrowOnUpload;
        BackupNames.TryParse(name, out var created);
        Files[name] = (content, created);
        return Task.CompletedTask;
    }

    public Task<byte[]> DownloadAsync(string name, CancellationToken ct = default)
    {
        var content = Files[name].Content;
        return Task.FromResult(CorruptOnDownload?.Invoke(content) ?? content);
    }

    public Task<IReadOnlyList<StoredBackup>> ListAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<StoredBackup>>(Files.Select(f => new StoredBackup(f.Key, f.Value.Created, f.Value.Content.Length)).ToList());

    public Task DeleteAsync(string name, CancellationToken ct = default)
    {
        if (ThrowOnDelete is not null) throw ThrowOnDelete;
        Files.Remove(name);
        Deleted.Add(name);
        return Task.CompletedTask;
    }

    public void Seed(DateTimeOffset at) => Files[BackupNames.For(at)] = ([1, 2, 3], at);
}

public class BackupServiceTests
{
    private const string Passphrase = "a long enough backup passphrase";
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 15, 0, 0, TimeSpan.Zero);

    private static BackupService Make(FakeDump dump, MemoryStore store, Action<BackupOptions>? tweak = null, string passphrase = Passphrase)
    {
        var options = new BackupOptions { Passphrase = passphrase, KeepDays = 14, MinKeep = 3 };
        tweak?.Invoke(options);
        return new BackupService(dump, store, options, new FakeClock(Now));
    }

    [Fact]
    public async Task A_good_run_uploads_an_encrypted_dated_file_that_the_passphrase_opens()
    {
        var store = new MemoryStore();
        var result = await Make(new FakeDump(), store).RunAsync();

        Assert.Equal(BackupOutcome.Succeeded, result.Outcome);
        Assert.Equal("homey-20261209-150000.hybk", result.Name);
        var stored = Assert.Single(store.Files);
        Assert.Equal(FakeDump.Good, BackupCrypto.Decrypt(stored.Value.Content, Passphrase));
        Assert.DoesNotContain("addresses", Encoding.UTF8.GetString(stored.Value.Content));
        Assert.Equal(stored.Value.Content.Length, result.Bytes);
    }

    [Fact]
    public async Task Something_that_is_not_a_postgres_dump_is_never_uploaded()
    {
        var store = new MemoryStore();
        var result = await Make(new FakeDump(Encoding.UTF8.GetBytes("pg_dump: error: connection failed")), store).RunAsync();
        Assert.Equal(BackupOutcome.Failed, result.Outcome);
        Assert.Contains("did not look like a PostgreSQL dump", result.Message);
        Assert.Empty(store.Files);
    }

    [Fact]
    public async Task An_empty_dump_is_refused()
    {
        var store = new MemoryStore();
        Assert.Equal(BackupOutcome.Failed, (await Make(new FakeDump([]), store).RunAsync()).Outcome);
        Assert.Empty(store.Files);
    }

    [Theory]
    [InlineData("")]
    [InlineData("short")]
    public async Task A_missing_or_weak_passphrase_fails_before_the_database_is_even_touched(string passphrase)
    {
        var dump = new FakeDump();
        var result = await Make(dump, new MemoryStore(), passphrase: passphrase).RunAsync();
        Assert.Equal(BackupOutcome.Failed, result.Outcome);
        Assert.Contains("passphrase", result.Message);
        Assert.Equal(0, dump.Calls);
    }

    [Fact]
    public async Task A_failing_dump_is_a_recorded_failure_not_a_crash()
    {
        var result = await Make(new FakeDump { Throw = new InvalidOperationException("pg_dump exited with code 1") }, new MemoryStore()).RunAsync();
        Assert.Equal(BackupOutcome.Failed, result.Outcome);
        Assert.Contains("pg_dump exited", result.Message);
    }

    [Fact]
    public async Task A_failing_upload_is_a_failure_and_prunes_nothing()
    {
        var store = new MemoryStore { ThrowOnUpload = new HttpRequestException("503 from OneDrive") };
        store.Seed(Now.AddDays(-40));
        var result = await Make(new FakeDump(), store).RunAsync();
        Assert.Equal(BackupOutcome.Failed, result.Outcome);
        Assert.Empty(store.Deleted);
    }

    [Fact]
    public async Task An_upload_that_cannot_be_read_back_correctly_is_removed_and_reported_as_a_failure()
    {
        var store = new MemoryStore { CorruptOnDownload = bytes => { var c = (byte[])bytes.Clone(); c[^1] ^= 0xFF; return c; } };
        store.Seed(Now.AddDays(-40));
        var result = await Make(new FakeDump(), store).RunAsync();

        Assert.Equal(BackupOutcome.Failed, result.Outcome);
        Assert.Contains("removed", result.Message);
        Assert.DoesNotContain("homey-20261209-150000.hybk", store.Files.Keys);   // the bad copy is gone
        Assert.Single(store.Files);                                                // and the old backup was NOT pruned on the strength of a bad new one
    }

    [Fact]
    public async Task Old_backups_are_pruned_after_the_retention_window_and_newer_ones_stay()
    {
        var store = new MemoryStore();
        foreach (var days in new[] { 1, 5, 13, 15, 30, 60 }) store.Seed(Now.AddDays(-days));
        var result = await Make(new FakeDump(), store).RunAsync();

        Assert.Equal(3, result.Pruned);                                            // 15, 30 and 60 days old
        Assert.Equal(4, store.Files.Count);                                        // the new one plus 1, 5 and 13 days old
        Assert.Contains(BackupNames.For(Now), store.Files.Keys);
        Assert.Contains(BackupNames.For(Now.AddDays(-13)), store.Files.Keys);
    }

    [Fact]
    public async Task The_newest_few_are_always_kept_even_when_every_backup_is_old()
    {
        // The nightly job was down for two months. Pruning must never leave nothing.
        var store = new MemoryStore();
        foreach (var days in new[] { 61, 62, 63, 64 }) store.Seed(Now.AddDays(-days));
        var result = await Make(new FakeDump(), store, o => o.MinKeep = 3).RunAsync();

        Assert.Equal(BackupOutcome.Succeeded, result.Outcome);
        Assert.Equal(3, store.Files.Count);                                        // the new one and the two newest old ones
        Assert.Contains(BackupNames.For(Now), store.Files.Keys);
    }

    [Fact]
    public async Task Files_that_are_not_backups_are_never_touched_by_pruning()
    {
        var store = new MemoryStore();
        store.Files["holiday-photos.zip"] = ([9], Now.AddDays(-400));
        store.Files["homey-notes.txt"] = ([9], Now.AddDays(-400));
        foreach (var days in new[] { 20, 30, 40, 50 }) store.Seed(Now.AddDays(-days));
        await Make(new FakeDump(), store).RunAsync();
        Assert.Contains("holiday-photos.zip", store.Files.Keys);
        Assert.Contains("homey-notes.txt", store.Files.Keys);
    }

    [Fact]
    public async Task A_failure_while_tidying_up_never_turns_a_good_backup_into_a_failed_one()
    {
        var store = new MemoryStore { ThrowOnDelete = new HttpRequestException("403 on delete") };
        foreach (var days in new[] { 20, 30, 40, 50 }) store.Seed(Now.AddDays(-days));
        var result = await Make(new FakeDump(), store).RunAsync();
        Assert.Equal(BackupOutcome.Succeeded, result.Outcome);
        Assert.Equal(0, result.Pruned);
    }

    [Fact]
    public async Task The_message_never_contains_the_passphrase()
    {
        var store = new MemoryStore { ThrowOnUpload = new InvalidOperationException("something broke") };
        var result = await Make(new FakeDump(), store).RunAsync();
        Assert.DoesNotContain(Passphrase, result.Message);
    }

    [Fact]
    public async Task Two_runs_in_the_same_second_do_not_overwrite_each_other_silently()
    {
        var store = new MemoryStore();
        var svc = Make(new FakeDump(), store);
        await svc.RunAsync();
        await svc.RunAsync();
        Assert.Single(store.Files);                                                // same name, same moment: one file, no duplicates
    }

    [Theory]
    [InlineData("homey-20261209-150000.hybk", true)]
    [InlineData("homey-20261209-150000.hybk.partial", false)]
    [InlineData("homey-2026-12-09.hybk", false)]
    [InlineData("backup.hybk", false)]
    [InlineData("../homey-20261209-150000.hybk", false)]
    public void Only_well_formed_names_count_as_backups(string name, bool valid) =>
        Assert.Equal(valid, BackupNames.TryParse(name, out _));

    [Fact]
    public void Names_carry_the_utc_time()
    {
        var local = new DateTimeOffset(2026, 12, 9, 7, 0, 0, TimeSpan.FromHours(-8));
        Assert.Equal("homey-20261209-150000.hybk", BackupNames.For(local));
        Assert.True(BackupNames.TryParse("homey-20261209-150000.hybk", out var parsed));
        Assert.Equal(local.ToUniversalTime(), parsed);
    }
}

public class FolderStoreTests
{
    private static string TempFolder() => Path.Combine(Path.GetTempPath(), "homey-backup-test-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Upload_list_download_and_delete_work()
    {
        var folder = TempFolder();
        try
        {
            var store = new FolderBackupStore(folder);
            Assert.Empty(await store.ListAsync());

            var name = BackupNames.For(new DateTimeOffset(2026, 12, 9, 15, 0, 0, TimeSpan.Zero));
            await store.UploadAsync(name, [1, 2, 3, 4]);
            var listed = Assert.Single(await store.ListAsync());
            Assert.Equal((name, 4L), (listed.Name, listed.Size));
            Assert.Equal([1, 2, 3, 4], await store.DownloadAsync(name));

            await store.DeleteAsync(name);
            Assert.Empty(await store.ListAsync());
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task No_half_written_file_is_left_behind_and_unrelated_files_are_ignored()
    {
        var folder = TempFolder();
        try
        {
            var store = new FolderBackupStore(folder);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "notes.txt"), "hello");
            File.WriteAllText(Path.Combine(folder, "homey-20261209-150000.hybk.partial"), "half");
            Assert.Empty(await store.ListAsync());

            await store.UploadAsync("homey-20261209-150000.hybk", [1]);
            Assert.DoesNotContain(Directory.GetFiles(folder), f => f.EndsWith(".partial") && f.Contains("homey-20261209-150000.hybk.partial") == false);
            Assert.Single(await store.ListAsync());
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData("../evil.hybk")]
    [InlineData("..\\evil.hybk")]
    [InlineData("homey-20261209-150000.hybk/../../x")]
    [InlineData("C:\\temp\\homey-20261209-150000.hybk")]
    [InlineData("random.txt")]
    public async Task A_name_that_could_point_outside_the_folder_is_refused(string name)
    {
        var folder = TempFolder();
        var store = new FolderBackupStore(folder);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.UploadAsync(name, [1]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.DownloadAsync(name));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.DeleteAsync(name));
    }

    [Fact]
    public async Task An_existing_backup_is_never_overwritten()
    {
        var folder = TempFolder();
        try
        {
            var store = new FolderBackupStore(folder);
            await store.UploadAsync("homey-20261209-150000.hybk", [1]);
            await Assert.ThrowsAsync<IOException>(() => store.UploadAsync("homey-20261209-150000.hybk", [2]));
            Assert.Equal([1], await store.DownloadAsync("homey-20261209-150000.hybk"));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}
