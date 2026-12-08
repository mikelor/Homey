using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Homey.Backup;

/// <summary>Something the person can act on: a wrong passphrase, a damaged or foreign file. Never contains the passphrase or any data.</summary>
public sealed class BackupCryptoException(string message) : Exception(message);

/// <summary>
/// Encrypts a database dump before it leaves the machine. The dump holds addresses, notes and the household's decisions, so it is
/// encrypted with a passphrase only the owner knows (kept as a Fly secret and written down offline; lose both and the backups
/// cannot be read by anyone).
///
/// File layout:  "HYBK1" | iterations (int32, big endian) | salt (16) | nonce (12) | ciphertext | tag (16)
/// Key:          PBKDF2-SHA256 of the passphrase, 32 bytes. AES-256-GCM, with the whole header as authenticated data, so a
///               change to any byte (including the header) is detected, as is truncation.
/// The dump is a few megabytes, so it is encrypted in one piece in memory. Larger than <see cref="MaxBytes"/> is refused.
/// </summary>
public static class BackupCrypto
{
    public const int Iterations = 600_000;
    public const int MaxBytes = 256 * 1024 * 1024;
    private const int MinIterations = 100_000;
    private const int MaxIterations = 5_000_000;
    private const int MinPassphraseLength = 12;
    private static readonly byte[] Magic = "HYBK1"u8.ToArray();
    private const int SaltSize = 16, NonceSize = 12, TagSize = 16;
    private const int HeaderSize = 5 + 4 + SaltSize + NonceSize;

    public static byte[] Encrypt(ReadOnlySpan<byte> plain, string passphrase)
    {
        RequirePassphrase(passphrase);
        if (plain.Length > MaxBytes) throw new BackupCryptoException("The dump is too large to encrypt in one piece.");

        var output = new byte[HeaderSize + plain.Length + TagSize];
        Magic.CopyTo(output, 0);
        BinaryPrimitives.WriteInt32BigEndian(output.AsSpan(5, 4), Iterations);
        RandomNumberGenerator.Fill(output.AsSpan(9, SaltSize));
        RandomNumberGenerator.Fill(output.AsSpan(9 + SaltSize, NonceSize));

        var key = DeriveKey(passphrase, output.AsSpan(9, SaltSize), Iterations);
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(output.AsSpan(9 + SaltSize, NonceSize), plain,
                output.AsSpan(HeaderSize, plain.Length), output.AsSpan(HeaderSize + plain.Length, TagSize), associatedData: output.AsSpan(0, HeaderSize));
        }
        finally { CryptographicOperations.ZeroMemory(key); }
        return output;
    }

    public static byte[] Decrypt(ReadOnlySpan<byte> file, string passphrase)
    {
        if (file.Length < HeaderSize + TagSize || !file[..5].SequenceEqual(Magic))
            throw new BackupCryptoException("This is not a Homey backup file, or it is damaged.");

        var iterations = BinaryPrimitives.ReadInt32BigEndian(file.Slice(5, 4));
        if (iterations is < MinIterations or > MaxIterations)
            throw new BackupCryptoException("This is not a Homey backup file, or it is damaged.");

        var cipherLength = file.Length - HeaderSize - TagSize;
        var plain = new byte[cipherLength];
        var key = DeriveKey(passphrase ?? "", file.Slice(9, SaltSize), iterations);
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(file.Slice(9 + SaltSize, NonceSize), file.Slice(HeaderSize, cipherLength), file.Slice(HeaderSize + cipherLength, TagSize), plain, associatedData: file[..HeaderSize]);
        }
        catch (CryptographicException)
        {
            CryptographicOperations.ZeroMemory(plain);
            throw new BackupCryptoException("Could not open the backup: the passphrase is wrong, or the file has been changed or cut short.");
        }
        finally { CryptographicOperations.ZeroMemory(key); }
        return plain;
    }

    private static void RequirePassphrase(string passphrase)
    {
        if (string.IsNullOrWhiteSpace(passphrase) || passphrase.Length < MinPassphraseLength)
            throw new BackupCryptoException($"The backup passphrase must be at least {MinPassphraseLength} characters.");
    }

    private static byte[] DeriveKey(string passphrase, ReadOnlySpan<byte> salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(passphrase), salt, iterations, HashAlgorithmName.SHA256, 32);
}
