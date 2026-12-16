using System.Security.Cryptography;

using BackupZCrypt.Application.Engine;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.UnitTests.Application.Support;

namespace BackupZCrypt.UnitTests.Application.Engine;

/// <summary>
/// Tests for <see cref="ChunkSealer"/>, the one path to the stored chunk layout and the chunk hash.
/// </summary>
public sealed class ChunkSealerTests
{
    private static readonly byte[] Compressible = DeterministicData.CompressibleBytes(8 * 1024, 1);

    private static readonly byte[] Random = DeterministicData.RandomBytes(4 * 1024, 2);

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305)]
    internal void AnUncompressedChunkIsStoredAsItsPlaintextPlusNonceAndTagAndOpensBack(EncryptionAlgorithm algorithm)
    {
        using var cipher = new TestCipher(algorithm);
        var hash = cipher.Sealer.Hash(Compressible);

        var (stored, compressed) = cipher.Sealer.Seal(Compressible, hash, ChunkCompression.Never);
        using (stored)
        {
            using var opened = cipher.Sealer.Open(stored.Span, hash, Compressible.Length, compressed);

            Assert.False(compressed);
            Assert.Equal(Compressible.Length + ChunkCrypto.GetSealOverhead(algorithm), stored.Length);
            Assert.Equal(Compressible, opened.Span.ToArray());
        }
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305)]
    internal void ACompressedChunkIsStoredSmallerAndOpensBack(EncryptionAlgorithm algorithm)
    {
        using var cipher = new TestCipher(algorithm);
        var hash = cipher.Sealer.Hash(Compressible);

        var (stored, compressed) = cipher.Sealer.Seal(Compressible, hash, ChunkCompression.Always);
        using (stored)
        {
            using var opened = cipher.Sealer.Open(stored.Span, hash, Compressible.Length, compressed);

            Assert.True(compressed);
            Assert.True(stored.Length < Compressible.Length / 2);
            Assert.Equal(Compressible, opened.Span.ToArray());
        }
    }

    [Fact]
    internal void IncompressibleContentIsStillStoredCompressedWhenAsked()
    {
        using var cipher = new TestCipher();

        var stored = cipher.Seal(Random, ChunkCompression.Always, out var compressed);

        Assert.True(compressed);
        Assert.True(cipher.Sealer.IsPlausibleStoredSize(stored.Length, Random.Length, compressed: true));
    }

    [Fact]
    internal void SealingTheSameChunkTwiceNeverStoresTheSameBytes()
    {
        using var cipher = new TestCipher();

        var first = cipher.Seal(Compressible, ChunkCompression.Never, out _);
        var second = cipher.Seal(Compressible, ChunkCompression.Never, out _);

        Assert.Equal(first.Length, second.Length);
        Assert.NotEqual(first, second);
    }

    [Fact]
    internal void TheChunkHashIsKeyedAndDeterministic()
    {
        using var cipher = new TestCipher(seed: 1);
        using var sameKey = new TestCipher(seed: 1);
        using var otherKey = new TestCipher(seed: 2);

        var hash = cipher.Sealer.Hash(Compressible);

        Assert.Equal(EncryptionConstants.ChunkHashSize, hash.Length);
        Assert.Equal(hash, sameKey.Sealer.Hash(Compressible));
        Assert.NotEqual(hash, otherKey.Sealer.Hash(Compressible));
        Assert.NotEqual(hash, cipher.Sealer.Hash(Random));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    [InlineData(-1)]
    internal void AStoredChunkWithAnyByteChangedFailsAuthentication(int position)
    {
        using var cipher = new TestCipher();
        var stored = cipher.Seal(Compressible, ChunkCompression.Always, out var compressed);
        stored[position < 0 ? stored.Length - 1 : position] ^= 0x01;

        _ = Assert.Throws<CryptographicException>(
            () => cipher.Sealer.Open(stored, cipher.Sealer.Hash(Compressible), Compressible.Length, compressed)
        );
    }

    [Fact]
    internal void AChunkOpenedUnderAnotherChunksHashFailsAuthentication()
    {
        using var cipher = new TestCipher();
        var stored = cipher.Seal(Compressible, ChunkCompression.Never, out _);

        _ = Assert.Throws<CryptographicException>(
            () => cipher.Sealer.Open(stored, cipher.Sealer.Hash(Random), Compressible.Length, compressed: false)
        );
    }

    [Fact]
    internal void AChunkSealedByOtherKeysFailsAuthentication()
    {
        using var cipher = new TestCipher(seed: 1);
        using var other = new TestCipher(seed: 2);
        var stored = other.Seal(Compressible, ChunkCompression.Never, out _);

        _ = Assert.Throws<CryptographicException>(
            () => cipher.Sealer.Open(stored, other.Sealer.Hash(Compressible), Compressible.Length, compressed: false)
        );
    }

    [Fact]
    internal void AChunkWhosePlaintextDoesNotMatchItsRecordedHashIsRefused()
    {
        using var cipher = new TestCipher();
        var foreignHash = cipher.Sealer.Hash(Random);
        var (stored, _) = cipher.Sealer.Seal(Compressible, foreignHash, ChunkCompression.Never);

        using (stored)
        {
            var exception = Assert.Throws<CryptographicException>(
                () => cipher.Sealer.Open(stored.Span, foreignHash, Compressible.Length, compressed: false)
            );

            Assert.Contains("hash", exception.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    internal void AnUncompressedChunkOfAnotherSizeThanRecordedIsRefusedBeforeDecrypting(int delta)
    {
        using var cipher = new TestCipher();
        var stored = cipher.Seal(Compressible, ChunkCompression.Never, out _);

        _ = Assert.Throws<CryptographicException>(
            () => cipher.Sealer.Open(stored, cipher.Sealer.Hash(Compressible), Compressible.Length + delta, compressed: false)
        );
    }

    [Fact]
    internal void ACompressedChunkThatDecompressesShortOfItsRecordedSizeIsRefused()
    {
        using var cipher = new TestCipher();
        var stored = cipher.Seal(Compressible, ChunkCompression.Always, out _);

        _ = Assert.Throws<CryptographicException>(
            () => cipher.Sealer.Open(stored, cipher.Sealer.Hash(Compressible), Compressible.Length + 1, compressed: true)
        );
    }

    [Fact]
    internal void ACompressedChunkCannotExpandPastItsRecordedSize()
    {
        using var cipher = new TestCipher();
        var stored = cipher.Seal(Compressible, ChunkCompression.Always, out _);

        _ = Assert.Throws<InvalidDataException>(
            () => cipher.Sealer.Open(stored, cipher.Sealer.Hash(Compressible), Compressible.Length - 1, compressed: true)
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    internal void AStoredChunkTooShortForANonceAndATagIsRefused(bool compressed)
    {
        using var cipher = new TestCipher();
        var stored = new byte[cipher.Overhead - 1];

        _ = Assert.Throws<CryptographicException>(() => cipher.Sealer.Open(stored, new byte[32], 0, compressed));
        _ = Assert.Throws<CryptographicException>(() => cipher.Sealer.Reseal(stored, new byte[32]));
    }

    [Theory]
    [InlineData(ChunkCompression.Never)]
    [InlineData(ChunkCompression.Always)]
    internal void ResealingKeepsTheLengthAndTheContentButChangesEveryStoredByte(ChunkCompression compression)
    {
        using var cipher = new TestCipher();
        var hash = cipher.Sealer.Hash(Compressible);
        var stored = cipher.Seal(Compressible, compression, out var compressed);

        using var resealed = cipher.Sealer.Reseal(stored, hash);
        using var opened = cipher.Sealer.Open(resealed.Span, hash, Compressible.Length, compressed);

        Assert.Equal(stored.Length, resealed.Length);
        Assert.NotEqual(stored, resealed.Span.ToArray());
        Assert.Equal(Compressible, opened.Span.ToArray());
    }

    [Fact]
    internal void ResealingATamperedChunkFails()
    {
        using var cipher = new TestCipher();
        var stored = cipher.Seal(Compressible, ChunkCompression.Never, out _);
        stored[^1] ^= 0xFF;

        _ = Assert.Throws<CryptographicException>(() => cipher.Sealer.Reseal(stored, cipher.Sealer.Hash(Compressible)));
    }

    [Fact]
    internal void ACompressorThatWouldExceedTheLargestStoredChunkIsRefused()
    {
        using var keys = TestCrypto.CreateKeys(EncryptionAlgorithm.XChaCha20Poly1305, 1);
        var sealer = new ChunkSealer(
            keys.ChunkEncryptionKey,
            TestCrypto.Encryption(EncryptionAlgorithm.XChaCha20Poly1305),
            new OversizedCompression(),
            keys.ChunkHashKey,
            TestCrypto.ChunkHash
        );

        _ = Assert.Throws<InvalidDataException>(() => sealer.Seal(Compressible, new byte[32], ChunkCompression.Always));
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305)]
    internal void TheLargestStoredSizeDependsOnWhetherTheChunkIsCompressed(EncryptionAlgorithm algorithm)
    {
        using var cipher = new TestCipher(algorithm);
        var overhead = ChunkCrypto.GetSealOverhead(algorithm);

        Assert.Equal(1000 + overhead, cipher.Sealer.MaximumStoredSize(1000, compressed: false));
        Assert.Equal(EngineLimits.MaximumCompressedChunkSize + overhead, cipher.Sealer.MaximumStoredSize(1000, compressed: true));
        _ = Assert.Throws<OverflowException>(() => cipher.Sealer.MaximumStoredSize(int.MaxValue, compressed: false));
    }

    [Theory]
    [InlineData(0, false, true)]
    [InlineData(-1, false, false)]
    [InlineData(1, false, false)]
    [InlineData(-1000, true, true)]
    [InlineData(-1001, true, false)]
    [InlineData(-2000, true, false)]
    internal void OnlyAStoredLengthTheChunkCouldHaveIsPlausible(int deltaFromUncompressed, bool compressed, bool expected)
    {
        using var cipher = new TestCipher();
        const int size = 1000;
        var storedSize = (long)size + cipher.Overhead + deltaFromUncompressed;

        Assert.Equal(expected, cipher.Sealer.IsPlausibleStoredSize(storedSize, size, compressed));
    }

    [Fact]
    internal void ACompressedChunkMayBeAsLargeAsTheLargestCompressedChunk()
    {
        using var cipher = new TestCipher();
        var largest = (long)EngineLimits.MaximumCompressedChunkSize + cipher.Overhead;

        Assert.True(cipher.Sealer.IsPlausibleStoredSize(largest, 10, compressed: true));
        Assert.False(cipher.Sealer.IsPlausibleStoredSize(largest + 1, 10, compressed: true));
    }

    private sealed class OversizedCompression : ICompressionStrategy
    {
        public int GetMaximumCompressedLength(int length)
        {
            return EngineLimits.MaximumCompressedChunkSize + 1;
        }

        public int Compress(ReadOnlySpan<byte> source, Span<byte> destination)
        {
            return destination.Length;
        }

        public int Decompress(ReadOnlySpan<byte> source, Span<byte> destination)
        {
            throw new NotSupportedException();
        }
    }
}
