using System.Security.Cryptography;
using System.Text;

using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Infrastructure.Algorithms.Hashing;

using KeyBlobFormat = NSec.Cryptography.KeyBlobFormat;
using MacAlgorithm = NSec.Cryptography.MacAlgorithm;
using NSecHashAlgorithm = NSec.Cryptography.HashAlgorithm;
using NSecKey = NSec.Cryptography.Key;

namespace BackupZCrypt.UnitTests.Infrastructure.Algorithms.Hashing;

/// <summary>
/// Tests the keyed BLAKE2b-256 hash that identifies every chunk: how its key is expanded, that only
/// the key's holder can reproduce it, and the refusal of keys and buffers it cannot use.
/// </summary>
public sealed class Blake2bChunkHashStrategyTests
{
    private static readonly byte[] MasterKey = [.. Enumerable.Range(0, 32).Select(static i => (byte)(255 - i))];

    private static readonly byte[] Context = Encoding.UTF8.GetBytes("BackupZCrypt/v1/blake2b-256/chunk-hash");

    private readonly Blake2bChunkHashStrategy strategy = new();

    [Fact]
    internal void ComputeHash_IsKeyedBlake2b256UnderTheHkdfSha256ExpansionOfTheMasterKey()
    {
        var chunk = Encoding.UTF8.GetBytes("chunk contents");
        using var key = this.strategy.ExpandKey(MasterKey, Context);
        using var reference = NSecKey.Import(
            MacAlgorithm.Blake2b_256,
            HKDF.Expand(HashAlgorithmName.SHA256, MasterKey, 32, Context),
            KeyBlobFormat.RawSymmetricKey
        );

        var hash = this.Hash(chunk, key);

        Assert.Equal(EncryptionConstants.ChunkHashSize, hash.Length);
        Assert.Equal(MacAlgorithm.Blake2b_256.Mac(reference, chunk), hash);
    }

    [Fact]
    internal void ComputeHash_IsReproducibleOnlyUnderTheSameKey()
    {
        var chunk = Encoding.UTF8.GetBytes("chunk contents");
        using var key = this.strategy.ExpandKey(MasterKey, Context);
        using var sameKey = this.strategy.ExpandKey(MasterKey, Context);
        using var otherContextKey = this.strategy.ExpandKey(MasterKey, "other"u8);
        using var otherMasterKey = this.strategy.ExpandKey([.. MasterKey[1..], 0], Context);

        var hash = this.Hash(chunk, key);

        Assert.Equal(hash, this.Hash(chunk, sameKey));
        Assert.NotEqual(hash, this.Hash(chunk, otherContextKey));
        Assert.NotEqual(hash, this.Hash(chunk, otherMasterKey));
        Assert.NotEqual(hash, this.Hash([.. chunk[..^1], (byte)(chunk[^1] ^ 1)], key));
        Assert.NotEqual(NSecHashAlgorithm.Blake2b_256.Hash(chunk), hash);
    }

    [Fact]
    internal void ComputeHash_OfAnEmptyChunk_IsTheKeyedHashOfNothing()
    {
        using var key = this.strategy.ExpandKey(MasterKey, Context);
        using var reference = NSecKey.Import(
            MacAlgorithm.Blake2b_256,
            HKDF.Expand(HashAlgorithmName.SHA256, MasterKey, 32, Context),
            KeyBlobFormat.RawSymmetricKey
        );

        Assert.Equal(MacAlgorithm.Blake2b_256.Mac(reference, []), this.Hash([], key));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(31)]
    [InlineData(33)]
    [InlineData(64)]
    internal void ComputeHash_IntoADestinationOfAnotherLength_Throws(int length)
    {
        using var key = this.strategy.ExpandKey(MasterKey, Context);

        var exception = Assert.Throws<ArgumentException>(() => this.strategy.ComputeHash([1, 2, 3], key, new byte[length]));

        Assert.Equal("destination", exception.ParamName);
    }

    [Fact]
    internal void ComputeHash_WithAKeyItDidNotCreate_Throws()
    {
        using var foreignKey = new ForeignKey();

        var exception = Assert.Throws<ArgumentException>(
            () => this.strategy.ComputeHash([1], foreignKey, new byte[EncryptionConstants.ChunkHashSize])
        );

        Assert.Equal("key", exception.ParamName);
    }

    [Fact]
    internal void ComputeHash_WithoutAKey_Throws()
    {
        var exception = Assert.Throws<ArgumentNullException>(
            () => this.strategy.ComputeHash([1], null!, new byte[EncryptionConstants.ChunkHashSize])
        );

        Assert.Equal("key", exception.ParamName);
    }

    [Fact]
    internal void ComputeHash_WithADisposedKey_Throws()
    {
        var key = this.strategy.ExpandKey(MasterKey, Context);
        key.Dispose();

        _ = Assert.Throws<ObjectDisposedException>(
            () => this.strategy.ComputeHash([1], key, new byte[EncryptionConstants.ChunkHashSize])
        );
    }

    [Fact]
    internal void ExpandKey_FromAMasterKeyShorterThan256Bits_Throws()
    {
        _ = Assert.Throws<ArgumentException>(() => this.strategy.ExpandKey(MasterKey.AsSpan(0, 31), Context));
    }

    private byte[] Hash(byte[] chunk, IChunkHashKey key)
    {
        var hash = new byte[EncryptionConstants.ChunkHashSize];
        this.strategy.ComputeHash(chunk, key, hash);
        return hash;
    }

    /// <summary>
    /// A chunk hash key of another implementation, which the strategy must refuse.
    /// </summary>
    private sealed class ForeignKey : IChunkHashKey
    {
        public void Dispose()
        {
        }
    }
}
