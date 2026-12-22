using System.Security.Cryptography;
using System.Text;

using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Infrastructure.Algorithms.Encryption;

using AeadAlgorithm = NSec.Cryptography.AeadAlgorithm;
using KeyBlobFormat = NSec.Cryptography.KeyBlobFormat;
using NSecKey = NSec.Cryptography.Key;

namespace BackupZCrypt.UnitTests.Infrastructure.Algorithms.Encryption;

/// <summary>
/// Tests the AEGIS-256 and XChaCha20-Poly1305 strategies: their key expansion, their sizes, and the
/// refusal of every ciphertext that was tampered with or opened under the wrong key, nonce, or data.
/// </summary>
public sealed class NSecAeadEncryptionStrategyBaseTests
{
    private static readonly byte[] MasterKey = [.. Enumerable.Range(0, 32).Select(static i => (byte)(i * 3))];

    private static readonly byte[] AssociatedData = Encoding.ASCII.GetBytes("chunk hash");

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305)]
    internal void ExpandKey_DerivesTheCipherKeyAsHkdfSha256ExpandOfTheMasterKeyUnderTheContext(
        EncryptionAlgorithm algorithm
    )
    {
        var strategy = Strategy(algorithm);
        var context = Encoding.UTF8.GetBytes("BackupZCrypt/v1/test/chunk-encryption");
        var nonce = Nonce(algorithm, 0x42);
        var plaintext = Encoding.UTF8.GetBytes("The quick brown fox jumps over the lazy dog");
        using var key = strategy.ExpandKey(MasterKey, context);
        using var reference = NSecKey.Import(
            NSecAlgorithm(algorithm),
            HKDF.Expand(HashAlgorithmName.SHA256, MasterKey, 32, context),
            KeyBlobFormat.RawSymmetricKey
        );

        var ciphertext = new byte[plaintext.Length + EncryptionConstants.GetTagSize(algorithm)];
        strategy.EncryptChunk(plaintext, key, nonce, AssociatedData, ciphertext);

        Assert.Equal(strategy.Id, Assert.IsType<NSecEncryptionKey>(key).Algorithm);
        Assert.Equal(algorithm, strategy.Id);
        Assert.Equal(NSecAlgorithm(algorithm).Encrypt(reference, nonce, AssociatedData, plaintext), ciphertext);
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305)]
    internal void NonceAndTagSizes_AreTheOnesTheFormatRecordsForTheCipher(EncryptionAlgorithm algorithm)
    {
        Assert.Equal(EncryptionConstants.GetNonceSize(algorithm), NSecAlgorithm(algorithm).NonceSize);
        Assert.Equal(EncryptionConstants.GetTagSize(algorithm), NSecAlgorithm(algorithm).TagSize);
        Assert.Equal(EncryptionConstants.KeySize / 8, NSecAlgorithm(algorithm).KeySize);
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256, 0)]
    [InlineData(EncryptionAlgorithm.Aegis256, 1)]
    [InlineData(EncryptionAlgorithm.Aegis256, 5000)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, 0)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, 1)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, 5000)]
    internal void EncryptThenDecrypt_RestoresThePlaintext(EncryptionAlgorithm algorithm, int length)
    {
        var strategy = Strategy(algorithm);
        using var key = strategy.ExpandKey(MasterKey, "context"u8);
        var plaintext = Pattern(length);
        var nonce = Nonce(algorithm, 1);

        var ciphertext = Encrypt(strategy, key, nonce, plaintext);
        var decrypted = new byte[length];
        strategy.DecryptChunk(ciphertext, key, nonce, AssociatedData, decrypted);

        Assert.Equal(length + EncryptionConstants.GetTagSize(algorithm), ciphertext.Length);
        Assert.Equal(plaintext, decrypted);
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305)]
    internal void ExpandKey_IsDeterministicAndSeparatesContextsAndMasterKeys(EncryptionAlgorithm algorithm)
    {
        var strategy = Strategy(algorithm);
        using var key = strategy.ExpandKey(MasterKey, "first"u8);
        using var sameKey = strategy.ExpandKey(MasterKey, "first"u8);
        using var otherContextKey = strategy.ExpandKey(MasterKey, "second"u8);
        using var otherMasterKey = strategy.ExpandKey([.. MasterKey[..^1], 0xFF], "first"u8);
        var nonce = Nonce(algorithm, 2);
        var ciphertext = Encrypt(strategy, key, nonce, Pattern(100));
        var decrypted = new byte[100];

        strategy.DecryptChunk(ciphertext, sameKey, nonce, AssociatedData, decrypted);

        Assert.Equal(Pattern(100), decrypted);
        _ = Assert.Throws<CryptographicException>(
            () => strategy.DecryptChunk(ciphertext, otherContextKey, nonce, AssociatedData, new byte[100])
        );
        _ = Assert.Throws<CryptographicException>(
            () => strategy.DecryptChunk(ciphertext, otherMasterKey, nonce, AssociatedData, new byte[100])
        );
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305)]
    internal void ExpandKey_FromAMasterKeyShorterThan256Bits_Throws(EncryptionAlgorithm algorithm)
    {
        _ = Assert.Throws<ArgumentException>(() => Strategy(algorithm).ExpandKey(MasterKey.AsSpan(0, 31), "context"u8));
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256, "nonce")]
    [InlineData(EncryptionAlgorithm.Aegis256, "associated data")]
    [InlineData(EncryptionAlgorithm.Aegis256, "missing associated data")]
    [InlineData(EncryptionAlgorithm.Aegis256, "ciphertext")]
    [InlineData(EncryptionAlgorithm.Aegis256, "tag")]
    [InlineData(EncryptionAlgorithm.Aegis256, "key")]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, "nonce")]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, "associated data")]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, "missing associated data")]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, "ciphertext")]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, "tag")]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, "key")]
    internal void DecryptChunk_WithAnyInputChanged_FailsAuthenticationAndZeroesTheDestination(
        EncryptionAlgorithm algorithm,
        string changed
    )
    {
        var strategy = Strategy(algorithm);
        using var key = strategy.ExpandKey(MasterKey, "context"u8);
        using var otherKey = strategy.ExpandKey(MasterKey, "other"u8);
        var nonce = Nonce(algorithm, 3);
        var ciphertext = Encrypt(strategy, key, nonce, Pattern(256));
        byte[] associatedData = changed switch
        {
            "associated data" => [.. AssociatedData[..^1], (byte)(AssociatedData[^1] ^ 1)],
            "missing associated data" => [],
            _ => AssociatedData,
        };
        switch (changed)
        {
            case "nonce":
                nonce[^1] ^= 0x01;
                break;
            case "ciphertext":
                ciphertext[0] ^= 0x01;
                break;
            case "tag":
                ciphertext[^1] ^= 0x80;
                break;
        }

        var destination = new byte[256];
        destination.AsSpan().Fill(0xCC);

        _ = Assert.Throws<CryptographicException>(
            () => strategy.DecryptChunk(ciphertext, changed is "key" ? otherKey : key, nonce, associatedData, destination)
        );
        Assert.DoesNotContain(destination, static b => b != 0);
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305)]
    internal void DecryptChunk_OfACiphertextShorterThanTheTag_Throws(EncryptionAlgorithm algorithm)
    {
        var strategy = Strategy(algorithm);
        using var key = strategy.ExpandKey(MasterKey, "context"u8);

        _ = Assert.Throws<CryptographicException>(
            () => strategy.DecryptChunk(
                new byte[EncryptionConstants.GetTagSize(algorithm) - 1],
                key,
                Nonce(algorithm, 0),
                AssociatedData,
                []
            )
        );
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256, -1)]
    [InlineData(EncryptionAlgorithm.Aegis256, 1)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, -1)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, 1)]
    internal void EncryptAndDecrypt_WithANonceOfTheWrongSize_Throw(EncryptionAlgorithm algorithm, int delta)
    {
        var strategy = Strategy(algorithm);
        using var key = strategy.ExpandKey(MasterKey, "context"u8);
        var nonce = new byte[EncryptionConstants.GetNonceSize(algorithm) + delta];
        var ciphertext = new byte[10 + EncryptionConstants.GetTagSize(algorithm)];
        ciphertext.AsSpan().Fill(0xCC);

        _ = Assert.Throws<ArgumentException>(() => strategy.EncryptChunk(new byte[10], key, nonce, AssociatedData, ciphertext));
        var exception = Assert.Throws<ArgumentException>(
            () => strategy.DecryptChunk(ciphertext, key, nonce, AssociatedData, new byte[10])
        );

        Assert.Equal("nonce", exception.ParamName);
        Assert.DoesNotContain(ciphertext, static b => b != 0);
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256, -1)]
    [InlineData(EncryptionAlgorithm.Aegis256, 1)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, -1)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, 1)]
    internal void EncryptAndDecrypt_IntoADestinationOfTheWrongLength_Throw(EncryptionAlgorithm algorithm, int delta)
    {
        var strategy = Strategy(algorithm);
        using var key = strategy.ExpandKey(MasterKey, "context"u8);
        var nonce = Nonce(algorithm, 4);
        var ciphertext = Encrypt(strategy, key, nonce, Pattern(10));

        Assert.Equal(
            "destination",
            Assert.Throws<ArgumentException>(
                () => strategy.EncryptChunk(Pattern(10), key, nonce, AssociatedData, new byte[ciphertext.Length + delta])
            ).ParamName
        );
        Assert.Equal(
            "destination",
            Assert.Throws<ArgumentException>(
                () => strategy.DecryptChunk(ciphertext, key, nonce, AssociatedData, new byte[10 + delta])
            ).ParamName
        );
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256, "other cipher")]
    [InlineData(EncryptionAlgorithm.Aegis256, "foreign implementation")]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, "other cipher")]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, "foreign implementation")]
    internal void EncryptAndDecrypt_WithAKeyThisStrategyDidNotCreate_Throw(EncryptionAlgorithm algorithm, string origin)
    {
        var strategy = Strategy(algorithm);
        var otherAlgorithm = algorithm is EncryptionAlgorithm.Aegis256
            ? EncryptionAlgorithm.XChaCha20Poly1305
            : EncryptionAlgorithm.Aegis256;
        using var key = origin is "other cipher"
            ? Strategy(otherAlgorithm).ExpandKey(MasterKey, "context"u8)
            : new ForeignKey();
        var nonce = Nonce(algorithm, 5);
        var ciphertext = new byte[EncryptionConstants.GetTagSize(algorithm) + 4];

        Assert.Equal(
            "key",
            Assert.Throws<ArgumentException>(() => strategy.EncryptChunk(new byte[4], key, nonce, AssociatedData, ciphertext)).ParamName
        );
        Assert.Equal(
            "key",
            Assert.Throws<ArgumentException>(() => strategy.DecryptChunk(ciphertext, key, nonce, AssociatedData, new byte[4])).ParamName
        );
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305)]
    internal void EncryptAndDecrypt_WithoutAKey_Throw(EncryptionAlgorithm algorithm)
    {
        var strategy = Strategy(algorithm);
        var nonce = Nonce(algorithm, 6);
        var ciphertext = new byte[EncryptionConstants.GetTagSize(algorithm) + 4];

        Assert.Equal(
            "key",
            Assert.Throws<ArgumentNullException>(() => strategy.EncryptChunk(new byte[4], null!, nonce, AssociatedData, ciphertext)).ParamName
        );
        Assert.Equal(
            "key",
            Assert.Throws<ArgumentNullException>(() => strategy.DecryptChunk(ciphertext, null!, nonce, AssociatedData, new byte[4])).ParamName
        );
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305)]
    internal void EncryptAndDecrypt_WithADisposedKey_Throw(EncryptionAlgorithm algorithm)
    {
        var strategy = Strategy(algorithm);
        var key = strategy.ExpandKey(MasterKey, "context"u8);
        var nonce = Nonce(algorithm, 7);
        var ciphertext = Encrypt(strategy, key, nonce, Pattern(4));

        key.Dispose();

        _ = Assert.Throws<ObjectDisposedException>(
            () => strategy.EncryptChunk(Pattern(4), key, nonce, AssociatedData, new byte[ciphertext.Length])
        );
        _ = Assert.Throws<ObjectDisposedException>(
            () => strategy.DecryptChunk(ciphertext, key, nonce, AssociatedData, new byte[4])
        );
    }

    private static NSecAeadEncryptionStrategyBase Strategy(EncryptionAlgorithm algorithm)
    {
        return algorithm is EncryptionAlgorithm.Aegis256
            ? new Aegis256EncryptionStrategy()
            : new XChaCha20Poly1305EncryptionStrategy();
    }

    private static AeadAlgorithm NSecAlgorithm(EncryptionAlgorithm algorithm)
    {
        return algorithm is EncryptionAlgorithm.Aegis256 ? AeadAlgorithm.Aegis256 : AeadAlgorithm.XChaCha20Poly1305;
    }

    private static byte[] Nonce(EncryptionAlgorithm algorithm, byte seed)
    {
        return [.. Enumerable.Range(seed, EncryptionConstants.GetNonceSize(algorithm)).Select(static i => (byte)i)];
    }

    private static byte[] Pattern(int length)
    {
        return [.. Enumerable.Range(0, length).Select(static i => (byte)(i * 7))];
    }

    private static byte[] Encrypt(NSecAeadEncryptionStrategyBase strategy, IEncryptionKey key, byte[] nonce, byte[] plaintext)
    {
        var ciphertext = new byte[plaintext.Length + EncryptionConstants.GetTagSize(strategy.Id)];
        strategy.EncryptChunk(plaintext, key, nonce, AssociatedData, ciphertext);
        return ciphertext;
    }

    /// <summary>
    /// An encryption key of another implementation, which the strategies must refuse.
    /// </summary>
    private sealed class ForeignKey : IEncryptionKey
    {
        public void Dispose()
        {
        }
    }
}
