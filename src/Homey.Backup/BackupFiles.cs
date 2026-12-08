namespace Homey.Backup;

public static class BackupFiles
{
    /// <summary>
    /// Opens an encrypted backup and writes the plain dump to <paramref name="outputPath"/>. It never overwrites an existing file,
    /// and a wrong passphrase or a damaged backup leaves no output behind (not even an empty file).
    /// </summary>
    public static async Task DecryptFileAsync(string inputPath, string outputPath, string passphrase, CancellationToken ct = default)
    {
        if (!File.Exists(inputPath)) throw new FileNotFoundException("The backup file was not found.", inputPath);
        if (File.Exists(outputPath)) throw new IOException("The output file already exists. Choose another name; nothing was overwritten.");

        var plain = BackupCrypto.Decrypt(await File.ReadAllBytesAsync(inputPath, ct), passphrase);   // throws first, so no file is created on failure
        var temp = outputPath + ".partial";
        await File.WriteAllBytesAsync(temp, plain, ct);
        File.Move(temp, outputPath, overwrite: false);
    }
}
