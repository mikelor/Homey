using Homey.Backup;

namespace Homey.Backup.Tests;

public class BackupFilesTests : IDisposable
{
    private const string Passphrase = "a long enough backup passphrase";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "homey-restore-test-" + Guid.NewGuid().ToString("N"));
    public BackupFilesTests() => Directory.CreateDirectory(_folder);
    public void Dispose() { if (Directory.Exists(_folder)) Directory.Delete(_folder, true); }

    private string Path_(string name) => Path.Combine(_folder, name);

    private string MakeBackup(byte[]? plain = null)
    {
        var path = Path_("homey-20261209-150000.hybk");
        File.WriteAllBytes(path, BackupCrypto.Encrypt(plain ?? FakeDump.Good, Passphrase));
        return path;
    }

    [Fact]
    public async Task A_backup_opens_into_the_original_dump()
    {
        var input = MakeBackup();
        var output = Path_("restored.dump");
        await BackupFiles.DecryptFileAsync(input, output, Passphrase);
        Assert.Equal(FakeDump.Good, await File.ReadAllBytesAsync(output));
        Assert.False(File.Exists(output + ".partial"));
    }

    [Fact]
    public async Task The_wrong_passphrase_leaves_no_output_file_at_all()
    {
        var input = MakeBackup();
        var output = Path_("restored.dump");
        await Assert.ThrowsAsync<BackupCryptoException>(() => BackupFiles.DecryptFileAsync(input, output, "not the right passphrase"));
        Assert.False(File.Exists(output));
        Assert.False(File.Exists(output + ".partial"));
    }

    [Fact]
    public async Task A_damaged_backup_leaves_no_output_file_either()
    {
        var input = MakeBackup();
        var bytes = await File.ReadAllBytesAsync(input);
        bytes[^3] ^= 0xFF;
        await File.WriteAllBytesAsync(input, bytes);
        var output = Path_("restored.dump");
        await Assert.ThrowsAsync<BackupCryptoException>(() => BackupFiles.DecryptFileAsync(input, output, Passphrase));
        Assert.False(File.Exists(output));
    }

    [Fact]
    public async Task An_existing_output_file_is_never_overwritten()
    {
        var input = MakeBackup();
        var output = Path_("restored.dump");
        await File.WriteAllTextAsync(output, "precious");
        await Assert.ThrowsAsync<IOException>(() => BackupFiles.DecryptFileAsync(input, output, Passphrase));
        Assert.Equal("precious", await File.ReadAllTextAsync(output));
    }

    [Fact]
    public async Task A_missing_backup_file_says_so()
    {
        await Assert.ThrowsAsync<FileNotFoundException>(() => BackupFiles.DecryptFileAsync(Path_("nope.hybk"), Path_("out.dump"), Passphrase));
    }
}
