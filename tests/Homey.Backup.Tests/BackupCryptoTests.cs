using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Homey.Backup;

namespace Homey.Backup.Tests;

public class BackupCryptoTests
{
    private const string Passphrase = "correct horse battery staple 42";
    private static readonly byte[] Plain = Encoding.UTF8.GetBytes("pretend this is a pg_dump of the Homey database, with addresses and notes in it");

    [Fact]
    public void Encrypting_then_decrypting_gives_back_exactly_what_went_in()
    {
        var file = BackupCrypto.Encrypt(Plain, Passphrase);
        Assert.Equal(Plain, BackupCrypto.Decrypt(file, Passphrase));
    }

    [Fact]
    public void The_encrypted_file_does_not_contain_the_plain_text()
    {
        var file = BackupCrypto.Encrypt(Plain, Passphrase);
        Assert.DoesNotContain("Homey database", Encoding.UTF8.GetString(file));
        Assert.DoesNotContain("addresses", Encoding.UTF8.GetString(file));
    }

    [Fact]
    public void Two_encryptions_of_the_same_data_differ_because_salt_and_nonce_are_random()
    {
        Assert.NotEqual(BackupCrypto.Encrypt(Plain, Passphrase), BackupCrypto.Encrypt(Plain, Passphrase));
    }

    [Fact]
    public void An_empty_dump_and_a_large_dump_both_round_trip()
    {
        Assert.Empty(BackupCrypto.Decrypt(BackupCrypto.Encrypt([], Passphrase), Passphrase));
        var big = RandomNumberGenerator.GetBytes(6 * 1024 * 1024);
        Assert.Equal(big, BackupCrypto.Decrypt(BackupCrypto.Encrypt(big, Passphrase), Passphrase));
    }

    [Fact]
    public void The_wrong_passphrase_is_refused_with_a_clear_message_and_returns_nothing()
    {
        var file = BackupCrypto.Encrypt(Plain, Passphrase);
        var ex = Assert.Throws<BackupCryptoException>(() => BackupCrypto.Decrypt(file, "a different passphrase entirely"));
        Assert.Contains("passphrase", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Changing_any_single_byte_anywhere_is_detected()
    {
        var file = BackupCrypto.Encrypt(Plain, Passphrase);
        // every position: the format marker, the header numbers, the salt, the nonce, the data and the tag
        for (var i = 0; i < file.Length; i++)
        {
            var damaged = (byte[])file.Clone();
            damaged[i] ^= 0x01;
            Assert.Throws<BackupCryptoException>(() => BackupCrypto.Decrypt(damaged, Passphrase));
        }
    }

    [Fact]
    public void A_truncated_file_is_detected_whatever_length_it_is_cut_to()
    {
        var file = BackupCrypto.Encrypt(Plain, Passphrase);
        foreach (var length in new[] { 0, 1, 4, 10, 20, 40, file.Length - 17, file.Length - 1 })
            Assert.Throws<BackupCryptoException>(() => BackupCrypto.Decrypt(file[..length], Passphrase));
    }

    [Fact]
    public void Extra_bytes_added_to_the_end_are_detected()
    {
        var file = BackupCrypto.Encrypt(Plain, Passphrase);
        Assert.Throws<BackupCryptoException>(() => BackupCrypto.Decrypt([.. file, 0x00], Passphrase));
    }

    [Fact]
    public void A_file_that_is_not_a_homey_backup_is_refused_as_such()
    {
        var ex = Assert.Throws<BackupCryptoException>(() => BackupCrypto.Decrypt(Encoding.UTF8.GetBytes("this is just a text file, not a backup at all"), Passphrase));
        Assert.Contains("not a Homey backup", ex.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("short")]
    [InlineData("exactly11ch")]
    public void A_weak_passphrase_is_refused_before_anything_is_encrypted(string passphrase) =>
        Assert.Throws<BackupCryptoException>(() => BackupCrypto.Encrypt(Plain, passphrase));

    [Fact]
    public void The_file_starts_with_the_marker_and_records_the_key_stretching_it_used()
    {
        var file = BackupCrypto.Encrypt(Plain, Passphrase);
        Assert.Equal("HYBK1", Encoding.ASCII.GetString(file[..5]));
        Assert.Equal(BackupCrypto.Iterations, BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(5, 4)));
        Assert.True(BackupCrypto.Iterations >= 600_000, "key stretching should be at least the current recommendation for PBKDF2-SHA256");
    }

    [Fact]
    public void A_file_asking_for_absurd_key_stretching_is_refused_rather_than_obeyed()
    {
        var file = BackupCrypto.Encrypt(Plain, Passphrase);
        var hostile = (byte[])file.Clone();
        BinaryPrimitives.WriteInt32BigEndian(hostile.AsSpan(5, 4), int.MaxValue);   // would make decrypting take hours
        Assert.Throws<BackupCryptoException>(() => BackupCrypto.Decrypt(hostile, Passphrase));
        BinaryPrimitives.WriteInt32BigEndian(hostile.AsSpan(5, 4), 1);              // would make a weak key
        Assert.Throws<BackupCryptoException>(() => BackupCrypto.Decrypt(hostile, Passphrase));
    }

    [Fact]
    public void Passphrases_are_compared_exactly_not_case_insensitively_or_trimmed()
    {
        var file = BackupCrypto.Encrypt(Plain, Passphrase);
        Assert.Throws<BackupCryptoException>(() => BackupCrypto.Decrypt(file, Passphrase.ToUpperInvariant()));
        Assert.Throws<BackupCryptoException>(() => BackupCrypto.Decrypt(file, Passphrase + " "));
    }

    [Fact]
    public void Unicode_passphrases_work()
    {
        const string phrase = "pässwörd-日本語-🔑-long-enough";
        Assert.Equal(Plain, BackupCrypto.Decrypt(BackupCrypto.Encrypt(Plain, phrase), phrase));
    }
}
