using System.Security.Cryptography;

using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Infrastructure.Algorithms.Hashing;
using BackupZCrypt.Test.Common;

using Key = NSec.Cryptography.Key;
using KeyBlobFormat = NSec.Cryptography.KeyBlobFormat;
using MacAlgorithm = NSec.Cryptography.MacAlgorithm;

namespace BackupZCrypt.Test.Unit.Infrastructure.Algorithms.Hashing;

/// <summary>
/// Unit tests for <see cref="Blake2bChunkHashStrategy"/>: the key is the HKDF-SHA256 expansion of
/// the master key under the context, the hash is keyed BLAKE2b-256 of the chunk under that key, and
/// a key or destination the strategy cannot use is refused.
/// </summary>
public sealed class Blake2bChunkHashStrategyTests
{
    /// <summary>
    /// The strategy under test, which holds no state of its own.
    /// </summary>
    private readonly Blake2bChunkHashStrategy sut = new();

    [Fact]
    internal void ComputeHash_IsKeyedBlake2b256OfTheChunk()
    {
        var rawKey = Bytes(EncryptionConstants.KeySize / 8, seed: 1);
        var chunk = Bytes(4096, seed: 2);
        using var key = TestKeys.ImportChunkHashKey(rawKey);
        using var oracleKey = Key.Import(MacAlgorithm.Blake2b_256, rawKey, KeyBlobFormat.RawSymmetricKey);

        Assert.Equal(MacAlgorithm.Blake2b_256.Mac(oracleKey, chunk), this.Hash(chunk, key));
    }

    [Fact]
    internal void ExpandKey_IsHkdfSha256ExpandOfTheMasterKeyUnderTheContext()
    {
        var masterKey = Bytes(EncryptionConstants.KeySize / 8, seed: 3);
        var expected = new byte[EncryptionConstants.KeySize / 8];
        HKDF.Expand(HashAlgorithmName.SHA256, masterKey, expected, "context"u8);
        var chunk = Bytes(512, seed: 4);

        using var expanded = this.sut.ExpandKey(masterKey, "context"u8);
        using var reference = TestKeys.ImportChunkHashKey(expected);

        Assert.Equal(this.Hash(chunk, reference), this.Hash(chunk, expanded));
    }

    [Fact]
    internal void ComputeHash_OtherKeyOrOtherChunk_GivesAnotherHash()
    {
        var masterKey = Bytes(EncryptionConstants.KeySize / 8, seed: 5);
        var chunk = Bytes(512, seed: 6);
        var otherChunk = (byte[])chunk.Clone();
        otherChunk[^1] ^= 0x01;

        using var key = this.sut.ExpandKey(masterKey, "context"u8);
        using var otherContextKey = this.sut.ExpandKey(masterKey, "other context"u8);

        Assert.Multiple(
            () => Assert.Equal(this.Hash(chunk, key), this.Hash(chunk, key)),
            () => Assert.NotEqual(this.Hash(chunk, key), this.Hash(chunk, otherContextKey)),
            () => Assert.NotEqual(this.Hash(chunk, key), this.Hash(otherChunk, key))
        );
    }

    [Fact]
    internal void ExpandKey_MasterKeyShorterThan32Bytes_Throws()
    {
        _ = Assert.Throws<ArgumentException>(() => this.sut.ExpandKey(new byte[31], "context"u8));
    }

    [Fact]
    internal void ComputeHash_NullKey_Throws()
    {
        _ = Assert.Throws<ArgumentNullException>(
            () => this.sut.ComputeHash([1, 2, 3], null!, new byte[EncryptionConstants.ChunkHashSize])
        );
    }

    [Fact]
    internal void ComputeHash_KeyNotCreatedByTheStrategy_Throws()
    {
        using RecordingChunkHashKey key = new();

        _ = Assert.Throws<ArgumentException>(
            () => this.sut.ComputeHash([1, 2, 3], key, new byte[EncryptionConstants.ChunkHashSize])
        );
    }

    [Theory]
    [InlineData(EncryptionConstants.ChunkHashSize - 1)]
    [InlineData(EncryptionConstants.ChunkHashSize + 1)]
    internal void ComputeHash_DestinationOfAnotherLength_Throws(int length)
    {
        using var key = TestKeys.RandomChunkHashKey();

        _ = Assert.Throws<ArgumentException>(() => this.sut.ComputeHash([1, 2, 3], key, new byte[length]));
    }

    [Fact]
    internal void ComputeHash_DisposedKey_Throws()
    {
        var key = this.sut.ExpandKey(new byte[EncryptionConstants.KeySize / 8], "context"u8);
        key.Dispose();

        _ = Assert.Throws<ObjectDisposedException>(
            () => this.sut.ComputeHash([1, 2, 3], key, new byte[EncryptionConstants.ChunkHashSize])
        );
    }

    /// <summary>
    /// Computes the hash of a chunk under a key into a new array.
    /// </summary>
    /// <param name="chunk">The chunk.</param>
    /// <param name="key">The key.</param>
    /// <returns>The hash.</returns>
    private byte[] Hash(byte[] chunk, IChunkHashKey key)
    {
        var hash = new byte[EncryptionConstants.ChunkHashSize];
        this.sut.ComputeHash(chunk, key, hash);
        return hash;
    }

    /// <summary>
    /// Creates deterministic bytes from a seed.
    /// </summary>
    /// <param name="length">The number of bytes.</param>
    /// <param name="seed">The seed of the generator.</param>
    /// <returns>The bytes.</returns>
    private static byte[] Bytes(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }
}
