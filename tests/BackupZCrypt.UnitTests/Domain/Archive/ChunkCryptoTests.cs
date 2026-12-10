using System.Security.Cryptography;

using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.UnitTests.Domain.Support;

namespace BackupZCrypt.UnitTests.Domain.Archive;

/// <summary>
/// Tests the stored chunk layout: sealing under a fresh nonce, binding the chunk hash, and refusing
/// any stored chunk that was tampered with, truncated, or belongs to another chunk or key.
/// </summary>
public sealed class ChunkCryptoTests
{
    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256, 64)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, 40)]
    internal void GetSealOverhead_IsTheNonceAndTagSizeOfTheCipher(EncryptionAlgorithm algorithm, int expected)
    {
        Assert.Equal(expected, ChunkCrypto.GetSealOverhead(algorithm));
    }

    [Fact]
    internal void GetSealOverhead_WithUndefinedCipher_Throws()
    {
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => ChunkCrypto.GetSealOverhead((EncryptionAlgorithm)2));
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256, 1064, 1000)]
    [InlineData(EncryptionAlgorithm.Aegis256, 64, 0)]
    [InlineData(EncryptionAlgorithm.Aegis256, 63, -1)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, 1040, 1000)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, 40, 0)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, 0, -40)]
    internal void GetContentLength_SubtractsTheNonceAndTag(EncryptionAlgorithm algorithm, int storedLength, int expected)
    {
        Assert.Equal(expected, ChunkCrypto.GetContentLength(storedLength, algorithm));
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256, 0)]
    [InlineData(EncryptionAlgorithm.Aegis256, 1)]
    [InlineData(EncryptionAlgorithm.Aegis256, 4096)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, 0)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, 1)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, 4096)]
    internal void SealThenOpen_RestoresTheContent(EncryptionAlgorithm algorithm, int length)
    {
        using var key = TestCrypto.Key(algorithm);
        var content = TestCrypto.Bytes(length, 7);
        var hash = TestCrypto.Bytes(EncryptionConstants.ChunkHashSize, 1);
        var stored = Seal(content, hash, key, algorithm);

        var opened = new byte[ChunkCrypto.GetContentLength(stored.Length, algorithm)];
        ChunkCrypto.Open(stored, hash, key, TestCrypto.Encryption(algorithm), opened);

        Assert.Equal(content.Length + ChunkCrypto.GetSealOverhead(algorithm), stored.Length);
        Assert.Equal(content, opened);
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305)]
    internal void Seal_StoresTheNonceInFrontOfTheCiphertextAndTagAuthenticatedUnderTheChunkHash(
        EncryptionAlgorithm algorithm
    )
    {
        using var key = TestCrypto.Key(algorithm);
        var content = TestCrypto.Bytes(300, 3);
        var hash = TestCrypto.Bytes(EncryptionConstants.ChunkHashSize, 4);
        var nonceSize = EncryptionConstants.GetNonceSize(algorithm);

        var stored = Seal(content, hash, key, algorithm);

        var decrypted = new byte[content.Length];
        TestCrypto.Encryption(algorithm).DecryptChunk(stored.AsSpan(nonceSize), key, stored.AsSpan(0, nonceSize), hash, decrypted);
        Assert.Equal(content, decrypted);
        Assert.False(stored.AsSpan(nonceSize, content.Length).SequenceEqual(content));
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305)]
    internal void Seal_TheSameContentTwice_DrawsADifferentNonceEachTime(EncryptionAlgorithm algorithm)
    {
        using var key = TestCrypto.Key(algorithm);
        var content = TestCrypto.Bytes(64, 5);
        var hash = TestCrypto.Bytes(EncryptionConstants.ChunkHashSize, 6);
        var nonceSize = EncryptionConstants.GetNonceSize(algorithm);

        var first = Seal(content, hash, key, algorithm);
        var second = Seal(content, hash, key, algorithm);

        Assert.False(first.AsSpan(0, nonceSize).SequenceEqual(second.AsSpan(0, nonceSize)));
        Assert.False(first.AsSpan(nonceSize).SequenceEqual(second.AsSpan(nonceSize)));
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256, -1)]
    [InlineData(EncryptionAlgorithm.Aegis256, 1)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, -1)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, 1)]
    internal void Seal_IntoDestinationOfWrongLength_ThrowsWithoutWritingIt(EncryptionAlgorithm algorithm, int delta)
    {
        using var key = TestCrypto.Key(algorithm);
        var content = TestCrypto.Bytes(32, 1);
        var destination = new byte[content.Length + ChunkCrypto.GetSealOverhead(algorithm) + delta];

        var exception = Assert.Throws<ArgumentException>(
            () => ChunkCrypto.Seal(
                content,
                new byte[EncryptionConstants.ChunkHashSize],
                key,
                TestCrypto.Encryption(algorithm),
                destination
            )
        );

        Assert.Equal("destination", exception.ParamName);
        Assert.True(TestCrypto.IsZero(destination));
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256, "nonce")]
    [InlineData(EncryptionAlgorithm.Aegis256, "ciphertext")]
    [InlineData(EncryptionAlgorithm.Aegis256, "tag")]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, "nonce")]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, "ciphertext")]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, "tag")]
    internal void Open_StoredChunkWithAFlippedBit_FailsAuthenticationAndLeavesNoPlaintext(
        EncryptionAlgorithm algorithm,
        string region
    )
    {
        using var key = TestCrypto.Key(algorithm);
        var content = TestCrypto.Bytes(200, 8);
        var hash = TestCrypto.Bytes(EncryptionConstants.ChunkHashSize, 9);
        var stored = Seal(content, hash, key, algorithm);
        var offset = region switch
        {
            "nonce" => 0,
            "ciphertext" => EncryptionConstants.GetNonceSize(algorithm) + 100,
            _ => stored.Length - 1,
        };
        stored[offset] ^= 0x01;
        var destination = new byte[content.Length];
        destination.AsSpan().Fill(0xCC);

        _ = Assert.Throws<CryptographicException>(
            () => ChunkCrypto.Open(stored, hash, key, TestCrypto.Encryption(algorithm), destination)
        );

        Assert.True(TestCrypto.IsZero(destination));
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305)]
    internal void Open_UnderTheHashOfAnotherChunk_FailsAuthentication(EncryptionAlgorithm algorithm)
    {
        using var key = TestCrypto.Key(algorithm);
        var content = TestCrypto.Bytes(50, 1);
        var hash = TestCrypto.Bytes(EncryptionConstants.ChunkHashSize, 2);
        var otherHash = (byte[])hash.Clone();
        otherHash[^1] ^= 0x80;
        var stored = Seal(content, hash, key, algorithm);

        _ = Assert.Throws<CryptographicException>(
            () => ChunkCrypto.Open(stored, otherHash, key, TestCrypto.Encryption(algorithm), new byte[content.Length])
        );
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305)]
    internal void Open_WithAnotherKey_FailsAuthentication(EncryptionAlgorithm algorithm)
    {
        using var key = TestCrypto.Key(algorithm, seed: 1);
        using var otherKey = TestCrypto.Key(algorithm, seed: 2);
        var content = TestCrypto.Bytes(50, 1);
        var hash = TestCrypto.Bytes(EncryptionConstants.ChunkHashSize, 2);
        var stored = Seal(content, hash, key, algorithm);

        _ = Assert.Throws<CryptographicException>(
            () => ChunkCrypto.Open(stored, hash, otherKey, TestCrypto.Encryption(algorithm), new byte[content.Length])
        );
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305)]
    internal void Open_StoredChunkMissingItsLastByte_FailsAuthentication(EncryptionAlgorithm algorithm)
    {
        using var key = TestCrypto.Key(algorithm);
        var content = TestCrypto.Bytes(50, 1);
        var hash = TestCrypto.Bytes(EncryptionConstants.ChunkHashSize, 2);
        var stored = Seal(content, hash, key, algorithm);

        _ = Assert.Throws<CryptographicException>(
            () => ChunkCrypto.Open(stored.AsSpan(0, stored.Length - 1), hash, key, TestCrypto.Encryption(algorithm), new byte[content.Length - 1])
        );
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256, 0)]
    [InlineData(EncryptionAlgorithm.Aegis256, 63)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, 39)]
    internal void Open_StoredChunkTooShortForANonceAndTag_Throws(EncryptionAlgorithm algorithm, int storedLength)
    {
        using var key = TestCrypto.Key(algorithm);

        _ = Assert.Throws<CryptographicException>(
            () => ChunkCrypto.Open(
                new byte[storedLength],
                new byte[EncryptionConstants.ChunkHashSize],
                key,
                TestCrypto.Encryption(algorithm),
                []
            )
        );
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256, -1)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, 1)]
    internal void Open_IntoDestinationOfWrongLength_Throws(EncryptionAlgorithm algorithm, int delta)
    {
        using var key = TestCrypto.Key(algorithm);
        var hash = TestCrypto.Bytes(EncryptionConstants.ChunkHashSize, 2);
        var stored = Seal(TestCrypto.Bytes(10, 1), hash, key, algorithm);

        var exception = Assert.Throws<ArgumentException>(
            () => ChunkCrypto.Open(stored, hash, key, TestCrypto.Encryption(algorithm), new byte[10 + delta])
        );

        Assert.Equal("destination", exception.ParamName);
    }

    [Fact]
    internal void SealAndOpen_WithAnUndefinedCipher_Throw()
    {
        using var key = new FakeEncryptionKey((EncryptionAlgorithm)5);
        var encryption = new FakeEncryptionStrategy((EncryptionAlgorithm)5);
        var hash = new byte[EncryptionConstants.ChunkHashSize];

        _ = Assert.Throws<ArgumentOutOfRangeException>(() => ChunkCrypto.Seal([1], hash, key, encryption, new byte[100]));
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => ChunkCrypto.Open(new byte[100], hash, key, encryption, new byte[10]));
    }

    [Theory]
    [InlineData("chunkHash")]
    [InlineData("encryptionKey")]
    [InlineData("encryption")]
    internal void SealAndOpen_WithNullArgument_Throw(string nullArgument)
    {
        using var realKey = TestCrypto.Key(EncryptionAlgorithm.Aegis256);
        var hash = nullArgument is "chunkHash" ? null! : new byte[EncryptionConstants.ChunkHashSize];
        var key = nullArgument is "encryptionKey" ? null! : realKey;
        var encryption = nullArgument is "encryption" ? null! : TestCrypto.Encryption(EncryptionAlgorithm.Aegis256);

        Assert.Equal(
            nullArgument,
            Assert.Throws<ArgumentNullException>(() => ChunkCrypto.Seal([1], hash, key, encryption, new byte[65])).ParamName
        );
        Assert.Equal(
            nullArgument,
            Assert.Throws<ArgumentNullException>(() => ChunkCrypto.Open(new byte[65], hash, key, encryption, new byte[1])).ParamName
        );
    }

    private static byte[] Seal(byte[] content, byte[] hash, IEncryptionKey key, EncryptionAlgorithm algorithm)
    {
        var stored = new byte[content.Length + ChunkCrypto.GetSealOverhead(algorithm)];
        ChunkCrypto.Seal(content, hash, key, TestCrypto.Encryption(algorithm), stored);
        return stored;
    }
}
