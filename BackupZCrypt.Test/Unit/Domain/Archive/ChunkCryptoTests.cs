using System.Security.Cryptography;

using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Infrastructure.Algorithms.Encryption;

namespace BackupZCrypt.Test.Unit.Domain.Archive;

/// <summary>
/// Unit tests for the stored chunk layout and the keyed chunk file name. Both are part of the on-disk
/// format rather than an implementation detail: a stored chunk is the nonce it was sealed under
/// followed by the ciphertext and its tag, authenticated under the chunk's content hash; the nonce
/// must be fresh for every sealing, so sealing a chunk again never reuses one whatever bytes are
/// encrypted the second time; and the file name must depend on the naming key so it reveals nothing
/// about the chunk's content.
/// </summary>
public sealed class ChunkCryptoTests
{
    /// <summary>
    /// The AES strategy every chunk in these tests is sealed with.
    /// </summary>
    private readonly AesEncryptionStrategy aes = new();

    [Fact]
    internal void Seal_StoresTheNonceInFrontOfTheCiphertextItWasEncryptedUnder()
    {
        var key = SHA256.HashData("chunk-encryption-sub-key"u8);
        var content = "chunk plaintext"u8.ToArray();
        var chunkHash = SHA256.HashData(content);

        var stored = ChunkCrypto.Seal(content, chunkHash, key, this.aes);

        var nonce = stored[..EncryptionConstants.NonceSize];
        var ciphertext = new byte[content.Length];
        var tag = new byte[EncryptionConstants.TagSize];
        using (AesGcm platform = new(key, EncryptionConstants.TagSize))
        {
            platform.Encrypt(nonce, content, ciphertext, tag, chunkHash);
        }

        Assert.Multiple(
            () => Assert.Equal(content.Length + ChunkCrypto.SealOverhead, stored.Length),
            () => Assert.Equal([.. nonce, .. ciphertext, .. tag], stored)
        );
    }

    [Fact]
    internal void Seal_SameContentTwice_DrawsAFreshNonceEachTime()
    {
        var key = SHA256.HashData("chunk-encryption-sub-key"u8);
        var content = "chunk plaintext"u8.ToArray();
        var chunkHash = SHA256.HashData(content);

        var first = ChunkCrypto.Seal(content, chunkHash, key, this.aes);
        var second = ChunkCrypto.Seal(content, chunkHash, key, this.aes);

        Assert.NotEqual(first[..EncryptionConstants.NonceSize], second[..EncryptionConstants.NonceSize]);
    }

    [Fact]
    internal void Seal_TwoFormsOfOneChunk_NeverShareANonceAndEachOpensToItsOwnForm()
    {
        var key = SHA256.HashData("chunk-encryption-sub-key"u8);
        var chunkHash = SHA256.HashData("chunk plaintext"u8);
        var oneCompressedForm = "bytes one compressor version produced"u8.ToArray();
        var anotherCompressedForm = "bytes a later compressor version produced"u8.ToArray();

        var first = ChunkCrypto.Seal(oneCompressedForm, chunkHash, key, this.aes);
        var second = ChunkCrypto.Seal(anotherCompressedForm, chunkHash, key, this.aes);

        Assert.Multiple(
            () => Assert.NotEqual(first[..EncryptionConstants.NonceSize], second[..EncryptionConstants.NonceSize]),
            () => Assert.Equal(oneCompressedForm, ChunkCrypto.Open(first, chunkHash, key, this.aes)),
            () => Assert.Equal(anotherCompressedForm, ChunkCrypto.Open(second, chunkHash, key, this.aes))
        );
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4096)]
    internal void SealThenOpen_ReturnsTheContent(int length)
    {
        var key = SHA256.HashData("chunk-encryption-sub-key"u8);
        var content = RandomNumberGenerator.GetBytes(length);
        var chunkHash = SHA256.HashData(content);

        var opened = ChunkCrypto.Open(ChunkCrypto.Seal(content, chunkHash, key, this.aes), chunkHash, key, this.aes);

        Assert.Equal(content, opened);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(EncryptionConstants.NonceSize)]
    [InlineData(-1)]
    internal void Open_NonceCiphertextOrTagTampered_FailsAuthentication(int offset)
    {
        var key = SHA256.HashData("chunk-encryption-sub-key"u8);
        var content = "chunk plaintext"u8.ToArray();
        var chunkHash = SHA256.HashData(content);
        var stored = ChunkCrypto.Seal(content, chunkHash, key, this.aes);
        stored[offset < 0 ? stored.Length + offset : offset] ^= 0x01;

        _ = Assert.ThrowsAny<CryptographicException>(() => ChunkCrypto.Open(stored, chunkHash, key, this.aes));
    }

    [Fact]
    internal void Open_UnderTheHashOfAnotherChunk_FailsAuthentication()
    {
        var key = SHA256.HashData("chunk-encryption-sub-key"u8);
        var content = "chunk plaintext"u8.ToArray();
        var stored = ChunkCrypto.Seal(content, SHA256.HashData(content), key, this.aes);
        var otherHash = SHA256.HashData("another chunk"u8);

        _ = Assert.ThrowsAny<CryptographicException>(() => ChunkCrypto.Open(stored, otherHash, key, this.aes));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(ChunkCrypto.SealOverhead - 1)]
    internal void Open_ShorterThanANonceAndATag_IsRefused(int length)
    {
        var key = SHA256.HashData("chunk-encryption-sub-key"u8);
        var chunkHash = SHA256.HashData("chunk plaintext"u8);
        var stored = new byte[length];

        _ = Assert.Throws<CryptographicException>(() => ChunkCrypto.Open(stored, chunkHash, key, this.aes));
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
