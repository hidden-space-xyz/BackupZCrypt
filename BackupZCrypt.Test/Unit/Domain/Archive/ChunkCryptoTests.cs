using System.Security.Cryptography;

using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Infrastructure.Algorithms.Encryption;

using AeadAlgorithm = NSec.Cryptography.AeadAlgorithm;
using Key = NSec.Cryptography.Key;
using KeyBlobFormat = NSec.Cryptography.KeyBlobFormat;

namespace BackupZCrypt.Test.Unit.Domain.Archive;

/// <summary>
/// Unit tests for the stored chunk layout and the keyed chunk file name. Both are part of the on-disk
/// format rather than an implementation detail: a stored chunk is the nonce it was sealed under
/// followed by the ciphertext and its tag, authenticated under the chunk's content hash; the nonce
/// and tag sizes are the ones the cipher defines; the nonce must be fresh for every sealing, so
/// sealing a chunk again never reuses one whatever bytes are encrypted the second time; and the file
/// name must depend on the naming key so it reveals nothing about the chunk's content.
/// </summary>
public sealed class ChunkCryptoTests
{
    /// <summary>
    /// Gets every production cipher as a theory case, so the stored layout holds for each of them.
    /// </summary>
    public static TheoryData<EncryptionAlgorithm> Ciphers =>
        [EncryptionAlgorithm.Aegis256, EncryptionAlgorithm.XChaCha20Poly1305];

    /// <summary>
    /// Gets every production cipher with a stored length that is one byte short of holding its nonce
    /// and tag, and the empty length.
    /// </summary>
    public static TheoryData<EncryptionAlgorithm, int> UndersizedStoredChunks =>
        new()
        {
            { EncryptionAlgorithm.Aegis256, 0 },
            { EncryptionAlgorithm.Aegis256, 32 + 32 - 1 },
            { EncryptionAlgorithm.XChaCha20Poly1305, 0 },
            { EncryptionAlgorithm.XChaCha20Poly1305, 24 + 16 - 1 },
        };

    /// <summary>
    /// Creates the production strategy that implements a cipher.
    /// </summary>
    /// <param name="algorithm">The cipher.</param>
    /// <returns>The strategy.</returns>
    private static IEncryptionAlgorithmStrategy StrategyFor(EncryptionAlgorithm algorithm)
    {
        return algorithm switch
        {
            EncryptionAlgorithm.Aegis256 => new Aegis256EncryptionStrategy(),
            EncryptionAlgorithm.XChaCha20Poly1305 => new XChaCha20Poly1305EncryptionStrategy(),
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm)),
        };
    }

    /// <summary>
    /// Gets the libsodium cipher a strategy is expected to run, used as an independent oracle of the
    /// stored bytes.
    /// </summary>
    /// <param name="algorithm">The cipher.</param>
    /// <returns>The NSec cipher.</returns>
    private static AeadAlgorithm OracleFor(EncryptionAlgorithm algorithm)
    {
        return algorithm switch
        {
            EncryptionAlgorithm.Aegis256 => AeadAlgorithm.Aegis256,
            EncryptionAlgorithm.XChaCha20Poly1305 => AeadAlgorithm.XChaCha20Poly1305,
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm)),
        };
    }

    [Theory]
    [MemberData(nameof(Ciphers))]
    internal void Seal_StoresTheNonceInFrontOfTheCiphertextItWasEncryptedUnder(EncryptionAlgorithm algorithm)
    {
        var key = SHA256.HashData("chunk-encryption-sub-key"u8);
        var content = "chunk plaintext"u8.ToArray();
        var chunkHash = SHA256.HashData(content);
        var nonceSize = EncryptionConstants.GetNonceSize(algorithm);

        var stored = ChunkCrypto.Seal(content, chunkHash, key, StrategyFor(algorithm));

        var nonce = stored[..nonceSize];
        var oracle = OracleFor(algorithm);
        using var oracleKey = Key.Import(oracle, key, KeyBlobFormat.RawSymmetricKey);
        var expectedSealedContent = oracle.Encrypt(oracleKey, nonce, chunkHash, content);

        Assert.Multiple(
            () => Assert.Equal(content.Length + ChunkCrypto.GetSealOverhead(algorithm), stored.Length),
            () => Assert.Equal([.. nonce, .. expectedSealedContent], stored)
        );
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256, 64)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, 40)]
    internal void GetSealOverhead_IsTheNonceAndTagOfTheCipher(EncryptionAlgorithm algorithm, int expected)
    {
        Assert.Multiple(
            () => Assert.Equal(expected, ChunkCrypto.GetSealOverhead(algorithm)),
            () => Assert.Equal(
                EncryptionConstants.GetNonceSize(algorithm) + EncryptionConstants.GetTagSize(algorithm),
                ChunkCrypto.GetSealOverhead(algorithm)
            )
        );
    }

    [Fact]
    internal void GetSealOverhead_OfAnUndefinedCipher_IsRefused()
    {
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => ChunkCrypto.GetSealOverhead((EncryptionAlgorithm)99));
    }

    [Theory]
    [MemberData(nameof(Ciphers))]
    internal void Seal_SameContentTwice_DrawsAFreshNonceEachTime(EncryptionAlgorithm algorithm)
    {
        var key = SHA256.HashData("chunk-encryption-sub-key"u8);
        var content = "chunk plaintext"u8.ToArray();
        var chunkHash = SHA256.HashData(content);
        var strategy = StrategyFor(algorithm);
        var nonceSize = EncryptionConstants.GetNonceSize(algorithm);

        var first = ChunkCrypto.Seal(content, chunkHash, key, strategy);
        var second = ChunkCrypto.Seal(content, chunkHash, key, strategy);

        Assert.NotEqual(first[..nonceSize], second[..nonceSize]);
    }

    [Theory]
    [MemberData(nameof(Ciphers))]
    internal void Seal_TwoFormsOfOneChunk_NeverShareANonceAndEachOpensToItsOwnForm(EncryptionAlgorithm algorithm)
    {
        var key = SHA256.HashData("chunk-encryption-sub-key"u8);
        var chunkHash = SHA256.HashData("chunk plaintext"u8);
        var oneCompressedForm = "bytes one compressor version produced"u8.ToArray();
        var anotherCompressedForm = "bytes a later compressor version produced"u8.ToArray();
        var strategy = StrategyFor(algorithm);
        var nonceSize = EncryptionConstants.GetNonceSize(algorithm);

        var first = ChunkCrypto.Seal(oneCompressedForm, chunkHash, key, strategy);
        var second = ChunkCrypto.Seal(anotherCompressedForm, chunkHash, key, strategy);

        Assert.Multiple(
            () => Assert.NotEqual(first[..nonceSize], second[..nonceSize]),
            () => Assert.Equal(oneCompressedForm, ChunkCrypto.Open(first, chunkHash, key, strategy)),
            () => Assert.Equal(anotherCompressedForm, ChunkCrypto.Open(second, chunkHash, key, strategy))
        );
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256, 0)]
    [InlineData(EncryptionAlgorithm.Aegis256, 1)]
    [InlineData(EncryptionAlgorithm.Aegis256, 4096)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, 0)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, 1)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, 4096)]
    internal void SealThenOpen_ReturnsTheContent(EncryptionAlgorithm algorithm, int length)
    {
        var key = SHA256.HashData("chunk-encryption-sub-key"u8);
        var content = RandomNumberGenerator.GetBytes(length);
        var chunkHash = SHA256.HashData(content);
        var strategy = StrategyFor(algorithm);

        var opened = ChunkCrypto.Open(ChunkCrypto.Seal(content, chunkHash, key, strategy), chunkHash, key, strategy);

        Assert.Equal(content, opened);
    }

    [Theory]
    [MemberData(nameof(Ciphers))]
    internal void Open_NonceCiphertextOrTagTampered_FailsAuthentication(EncryptionAlgorithm algorithm)
    {
        var key = SHA256.HashData("chunk-encryption-sub-key"u8);
        var content = "chunk plaintext"u8.ToArray();
        var chunkHash = SHA256.HashData(content);
        var strategy = StrategyFor(algorithm);
        var nonceSize = EncryptionConstants.GetNonceSize(algorithm);
        int[] offsets = [0, nonceSize - 1, nonceSize, -1];

        Assert.All(
            offsets,
            offset =>
            {
                var stored = ChunkCrypto.Seal(content, chunkHash, key, strategy);
                stored[offset < 0 ? stored.Length + offset : offset] ^= 0x01;

                _ = Assert.ThrowsAny<CryptographicException>(() => ChunkCrypto.Open(stored, chunkHash, key, strategy));
            }
        );
    }

    [Theory]
    [MemberData(nameof(Ciphers))]
    internal void Open_UnderTheHashOfAnotherChunk_FailsAuthentication(EncryptionAlgorithm algorithm)
    {
        var key = SHA256.HashData("chunk-encryption-sub-key"u8);
        var content = "chunk plaintext"u8.ToArray();
        var strategy = StrategyFor(algorithm);
        var stored = ChunkCrypto.Seal(content, SHA256.HashData(content), key, strategy);
        var otherHash = SHA256.HashData("another chunk"u8);

        _ = Assert.ThrowsAny<CryptographicException>(() => ChunkCrypto.Open(stored, otherHash, key, strategy));
    }

    [Fact]
    internal void Open_ChunkSealedWithTheOtherCipher_FailsInsteadOfYieldingContent()
    {
        var key = SHA256.HashData("chunk-encryption-sub-key"u8);
        var content = "chunk plaintext"u8.ToArray();
        var chunkHash = SHA256.HashData(content);
        var aegis = StrategyFor(EncryptionAlgorithm.Aegis256);
        var xchacha = StrategyFor(EncryptionAlgorithm.XChaCha20Poly1305);

        Assert.Multiple(
            () => Assert.ThrowsAny<CryptographicException>(
                () => ChunkCrypto.Open(ChunkCrypto.Seal(content, chunkHash, key, aegis), chunkHash, key, xchacha)
            ),
            () => Assert.ThrowsAny<CryptographicException>(
                () => ChunkCrypto.Open(ChunkCrypto.Seal(content, chunkHash, key, xchacha), chunkHash, key, aegis)
            )
        );
    }

    [Theory]
    [MemberData(nameof(UndersizedStoredChunks))]
    internal void Open_ShorterThanANonceAndATag_IsRefused(EncryptionAlgorithm algorithm, int length)
    {
        var key = SHA256.HashData("chunk-encryption-sub-key"u8);
        var chunkHash = SHA256.HashData("chunk plaintext"u8);
        var stored = new byte[length];

        _ = Assert.Throws<CryptographicException>(
            () => ChunkCrypto.Open(stored, chunkHash, key, StrategyFor(algorithm))
        );
    }

    [Fact]
    internal void ComputeChunkFileName_IsAKeyedNameTheLayoutRecognizesAsAChunk()
    {
        var chunkHash = SHA256.HashData("chunk plaintext"u8);

        var fileName = ChunkCrypto.ComputeChunkFileName(SHA256.HashData("naming-key-a"u8), chunkHash);
        var otherKeyName = ChunkCrypto.ComputeChunkFileName(SHA256.HashData("naming-key-b"u8), chunkHash);

        Assert.Multiple(
            () => Assert.True(BackupLayout.IsChunkFileName(fileName)),
            () => Assert.NotEqual(fileName, otherKeyName),
            () => Assert.DoesNotContain(Convert.ToHexStringLower(chunkHash), fileName, StringComparison.Ordinal)
        );
    }
}
