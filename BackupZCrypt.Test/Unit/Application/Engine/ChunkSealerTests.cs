using System.Security.Cryptography;

using BackupZCrypt.Application.Engine;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Infrastructure.Algorithms.Compression;
using BackupZCrypt.Infrastructure.Algorithms.Encryption;
using BackupZCrypt.Infrastructure.Algorithms.Hashing;
using BackupZCrypt.Test.Common;
using BackupZCrypt.Test.Tools;

namespace BackupZCrypt.Test.Unit.Application.Engine;

/// <summary>
/// Unit tests for <see cref="ChunkSealer"/>, the single implementation of the stored chunk layout
/// shared by the writer, the reader, and the benchmark.
/// </summary>
/// <remarks>
/// The committed format fixtures pin what the reader accepts; the known-answer case here pins what
/// the writer produces, recomputed independently with libsodium's AEGIS-256 under the nonce the
/// stored chunk carries. The remaining cases pin the guards around the layout: what a reader refuses
/// before it decrypts, what it refuses after it authenticates, and that nothing is handed over from a
/// chunk that fails any check. Wiping of the buffers the sealer works in is pinned by
/// <see cref="Algorithms.PooledBufferTests"/>.
/// </remarks>
public sealed class ChunkSealerTests : IDisposable
{
    /// <summary>
    /// The plaintext length of the sample chunk, small enough to keep the tests fast and large
    /// enough to compress.
    /// </summary>
    private const int SampleSize = 64 * 1024;

    /// <summary>
    /// The largest compressed chunk the writer may seal, which the reader accepts once the nonce and
    /// the tag are added.
    /// </summary>
    private const int LargestSealableCompressedSize = EngineLimits.MaximumCompressedChunkSize;

    /// <summary>
    /// The nonce size of AEGIS-256, the cipher the sealers in these tests encrypt with.
    /// </summary>
    private static readonly int NonceSize = EncryptionConstants.GetNonceSize(EncryptionAlgorithm.Aegis256);

    /// <summary>
    /// The bytes AEGIS-256 adds to every stored chunk: its nonce and its tag.
    /// </summary>
    private static readonly int SealOverhead = ChunkCrypto.GetSealOverhead(EncryptionAlgorithm.Aegis256);

    /// <summary>
    /// The largest stored chunk the reader accepts from a compressing AEGIS-256 sealer.
    /// </summary>
    private static readonly int MaximumStoredChunkSize = EngineLimits.MaximumCompressedChunkSize + SealOverhead;

    /// <summary>
    /// The keys the helpers created for the test, disposed of once it ends.
    /// </summary>
    private readonly List<IEncryptionKey> ownedKeys = [];

    /// <summary>
    /// The random chunk hash key the sealers in these tests hash chunks under, disposed of once the
    /// test ends.
    /// </summary>
    private readonly IChunkHashKey hashKey = TestKeys.RandomChunkHashKey();

    /// <summary>
    /// The chunk hash strategy the sealers in these tests hash chunks with.
    /// </summary>
    private readonly Blake2bChunkHashStrategy hashStrategy = new();

    /// <summary>
    /// Gets both storage modes, so every round-trip case runs with and without compression.
    /// </summary>
    public static TheoryData<bool> CompressionModes => new(false, true);

    /// <summary>
    /// Disposes of every key the helpers created for the test.
    /// </summary>
    public void Dispose()
    {
        foreach (var key in this.ownedKeys)
        {
            key.Dispose();
        }

        this.hashKey.Dispose();
    }

    [Fact]
    internal void Hash_IsTheKeyedBlake2b256OfTheChunkUnderTheHashKey()
    {
        var rawKey = CreateFixedKey(0x40);
        var chunk = OnDiskFormatFixtures.GoldenChunkContent;
        using var hashKey = TestKeys.ImportChunkHashKey(rawKey);
        ChunkSealer sealer = new(
            this.CreateRandomKey(),
            new Aegis256EncryptionStrategy(),
            new ZstdCompressionStrategy(),
            hashKey,
            this.hashStrategy
        );

        using var oracleKey = NSec.Cryptography.Key.Import(
            NSec.Cryptography.MacAlgorithm.Blake2b_256,
            rawKey,
            NSec.Cryptography.KeyBlobFormat.RawSymmetricKey
        );

        Assert.Equal(NSec.Cryptography.MacAlgorithm.Blake2b_256.Mac(oracleKey, chunk), sealer.Hash(chunk));
    }

    [Theory]
    [MemberData(nameof(CompressionModes))]
    internal void Open_ChunkHashedUnderAnotherHashKey_IsRejected(bool compressed)
    {
        var encryptionKey = this.CreateRandomKey();
        using var otherHashKey = TestKeys.RandomChunkHashKey();
        ChunkSealer writer = new(
            encryptionKey,
            new Aegis256EncryptionStrategy(),
            new ZstdCompressionStrategy(),
            otherHashKey,
            this.hashStrategy
        );
        ChunkSealer reader = new(
            encryptionKey,
            new Aegis256EncryptionStrategy(),
            new ZstdCompressionStrategy(),
            this.hashKey,
            this.hashStrategy
        );
        var chunk = CreateSample();
        var chunkHash = writer.Hash(chunk);
        var stored = Seal(writer, chunk, chunkHash, compressed);

        var exception = Assert.Throws<CryptographicException>(
            () => reader.Open(stored, chunkHash, chunk.Length, compressed)
        );

        Assert.Multiple(
            () => Assert.Equal("Chunk hash does not match the manifest.", exception.Message),
            () => Assert.NotEqual(chunkHash, reader.Hash(chunk))
        );
    }

    [Fact]
    internal void Seal_Uncompressed_MatchesAnIndependentlyComputedCiphertext()
    {
        var key = CreateFixedKey(0x10);
        var chunk = OnDiskFormatFixtures.GoldenChunkContent;
        var chunkHash = this.HashOf(chunk);
        using var sealerKey = TestKeys.Import(EncryptionAlgorithm.Aegis256, key);
        ChunkSealer sealer = new(sealerKey, new Aegis256EncryptionStrategy(), new ZstdCompressionStrategy(), this.hashKey, this.hashStrategy);

        var stored = Seal(sealer, chunk, chunkHash, false);

        var nonce = stored[..NonceSize];
        using var oracleKey = NSec.Cryptography.Key.Import(
            NSec.Cryptography.AeadAlgorithm.Aegis256,
            key,
            NSec.Cryptography.KeyBlobFormat.RawSymmetricKey
        );
        var sealedContent = NSec.Cryptography.AeadAlgorithm.Aegis256.Encrypt(oracleKey, nonce, chunkHash, chunk);

        Assert.Equal([.. nonce, .. sealedContent], stored);
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256, false, 1000 + 32 + 32)]
    [InlineData(EncryptionAlgorithm.Aegis256, true, EngineLimits.MaximumCompressedChunkSize + 32 + 32)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, false, 1000 + 24 + 16)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, true, EngineLimits.MaximumCompressedChunkSize + 24 + 16)]
    internal void MaximumStoredSize_AddsTheNonceAndTagOfTheSealersCipher(
        EncryptionAlgorithm algorithm,
        bool compressed,
        int expected
    )
    {
        IEncryptionAlgorithmStrategy encryption = algorithm is EncryptionAlgorithm.Aegis256
            ? new Aegis256EncryptionStrategy()
            : new XChaCha20Poly1305EncryptionStrategy();
        using var key = TestKeys.Random(algorithm);
        ChunkSealer sealer = new(key, encryption, new ZstdCompressionStrategy(), this.hashKey, this.hashStrategy);
        var overhead = ChunkCrypto.GetSealOverhead(algorithm);

        Assert.Multiple(
            () => Assert.Equal(expected, sealer.MaximumStoredSize(1000, compressed)),
            () => Assert.True(sealer.IsPlausibleStoredSize(expected, 1000, compressed)),
            () => Assert.False(sealer.IsPlausibleStoredSize(expected + 1L, 1000, compressed)),
            () => Assert.Equal(compressed, sealer.IsPlausibleStoredSize(overhead, 1000, compressed)),
            () => Assert.False(sealer.IsPlausibleStoredSize(overhead - 1L, 1000, compressed))
        );
    }

    [Theory]
    [MemberData(nameof(CompressionModes))]
    internal void SealThenOpen_ReturnsTheOriginalPlaintext(bool compressed)
    {
        var sealer = this.CreateSealer();
        var chunk = CreateSample();
        var chunkHash = this.HashOf(chunk);

        var stored = Seal(sealer, chunk, chunkHash, compressed);

        Assert.Equal(chunk, Open(sealer, stored, chunkHash, chunk.Length, compressed));
        Assert.True(sealer.IsPlausibleStoredSize(stored.Length, chunk.Length, compressed));
    }

    [Theory]
    [MemberData(nameof(CompressionModes))]
    internal void Open_AuthenticChunkWhosePlaintextIsNotTheHashedContent_IsRejected(bool compressed)
    {
        var sealer = this.CreateSealer();
        var chunk = CreateSample();
        var otherHash = this.HashOf([1, 2, 3]);
        var stored = Seal(sealer, chunk, otherHash, compressed);

        var exception = Assert.Throws<CryptographicException>(
            () => sealer.Open(stored, otherHash, chunk.Length, compressed)
        );

        Assert.Equal("Chunk hash does not match the manifest.", exception.Message);
    }

    [Theory]
    [MemberData(nameof(CompressionModes))]
    internal void Reseal_SealsTheSameContentAgainUnderAFreshNonce(bool compressed)
    {
        var sealer = this.CreateSealer();
        var chunk = CreateSample();
        var chunkHash = this.HashOf(chunk);
        var stored = Seal(sealer, chunk, chunkHash, compressed);

        using var resealedBuffer = sealer.Reseal(stored, chunkHash);
        var resealed = resealedBuffer.Span.ToArray();

        Assert.Multiple(
            () => Assert.Equal(stored.Length, resealed.Length),
            () => Assert.NotEqual(stored[..NonceSize], resealed[..NonceSize]),
            () => Assert.NotEqual(stored[NonceSize..], resealed[NonceSize..])
        );
        Assert.Equal(chunk, Open(sealer, resealed, chunkHash, chunk.Length, compressed));
    }

    [Fact]
    internal void Reseal_TamperedChunk_FailsAuthenticationWithoutSealingAgain()
    {
        RecordingEncryption encryption = new();
        ChunkSealer sealer = new(this.CreateRandomKey(), encryption, new ZstdCompressionStrategy(), this.hashKey, this.hashStrategy);
        var chunk = CreateSample();
        var chunkHash = this.HashOf(chunk);
        var stored = Seal(sealer, chunk, chunkHash, false);
        stored[^1] ^= 0x01;

        _ = Assert.ThrowsAny<CryptographicException>(() => sealer.Reseal(stored, chunkHash));

        Assert.Multiple(
            () => Assert.Equal(1, encryption.Decryptions),
            () => Assert.Single(encryption.Encryptions)
        );
    }

    [Fact]
    internal void Reseal_StoredChunkShorterThanANonceAndATag_IsRefusedBeforeDecrypting()
    {
        RecordingEncryption encryption = new();
        ChunkSealer sealer = new(this.CreateRandomKey(), encryption, new ZstdCompressionStrategy(), this.hashKey, this.hashStrategy);

        _ = Assert.Throws<CryptographicException>(() => sealer.Reseal(new byte[SealOverhead - 1], this.HashOf([1])));

        Assert.Equal(0, encryption.Decryptions);
    }

    [Theory]
    [MemberData(nameof(CompressionModes))]
    internal void Seal_SameChunkTwice_NeverReusesANonce(bool compressed)
    {
        var sealer = this.CreateSealer();
        var chunk = CreateSample();
        var chunkHash = this.HashOf(chunk);

        var first = Seal(sealer, chunk, chunkHash, compressed);
        var second = Seal(sealer, chunk, chunkHash, compressed);

        Assert.Equal(first.Length, second.Length);
        Assert.NotEqual(first[..NonceSize], second[..NonceSize]);
        Assert.Equal(chunk, Open(sealer, first, chunkHash, chunk.Length, compressed));
        Assert.Equal(chunk, Open(sealer, second, chunkHash, chunk.Length, compressed));
    }

    [Fact]
    internal void Seal_CompressorYieldingOtherBytesForTheSameChunk_IsSealedUnderAnotherNonce()
    {
        var key = this.CreateRandomKey();
        var chunk = CreateSample();
        var chunkHash = this.HashOf(chunk);
        ChunkSealer before = new(key, new Aegis256EncryptionStrategy(), new FixedCompression([1, 2, 3, 4]), this.hashKey, this.hashStrategy);
        ChunkSealer after = new(key, new Aegis256EncryptionStrategy(), new FixedCompression([4, 3, 2, 1]), this.hashKey, this.hashStrategy);

        var first = Seal(before, chunk, chunkHash, true);
        var second = Seal(after, chunk, chunkHash, true);

        Assert.NotEqual(first[..NonceSize], second[..NonceSize]);
    }

    [Fact]
    internal void Seal_Uncompressed_StoresExactlyThePlaintextPlusTheNonceAndTheTag()
    {
        var sealer = this.CreateSealer();
        var chunk = CreateSample();

        var stored = Seal(sealer, chunk, this.HashOf(chunk), false);

        Assert.Equal(chunk.Length + SealOverhead, stored.Length);
        Assert.Equal(stored.Length, sealer.MaximumStoredSize(chunk.Length, false));
    }

    [Fact]
    internal void Seal_Compressed_StoresLessThanThePlaintextOfCompressibleData()
    {
        var sealer = this.CreateSealer();
        var chunk = CreateSample();

        var stored = Seal(sealer, chunk, this.HashOf(chunk), true);

        Assert.True(stored.Length < chunk.Length);
        Assert.Equal(MaximumStoredChunkSize, sealer.MaximumStoredSize(chunk.Length, true));
    }

    [Theory]
    [MemberData(nameof(CompressionModes))]
    internal void Open_TamperedChunk_FailsAuthentication(bool compressed)
    {
        var sealer = this.CreateSealer();
        var chunk = CreateSample();
        var chunkHash = this.HashOf(chunk);
        var stored = Seal(sealer, chunk, chunkHash, compressed);
        stored[stored.Length / 2] ^= 0x01;

        _ = Assert.ThrowsAny<CryptographicException>(() => sealer.Open(stored, chunkHash, chunk.Length, compressed));
    }

    [Theory]
    [MemberData(nameof(CompressionModes))]
    internal void Open_HashOfAnotherChunk_FailsAuthentication(bool compressed)
    {
        var sealer = this.CreateSealer();
        var chunk = CreateSample();
        var stored = Seal(sealer, chunk, this.HashOf(chunk), compressed);
        var otherHash = this.HashOf([1, 2, 3]);

        _ = Assert.ThrowsAny<CryptographicException>(() => sealer.Open(stored, otherHash, chunk.Length, compressed));
    }

    [Theory]
    [MemberData(nameof(CompressionModes))]
    internal void Open_DeclaredSizeLargerThanThePlaintext_IsRejected(bool compressed)
    {
        var sealer = this.CreateSealer();
        var chunk = CreateSample();
        var chunkHash = this.HashOf(chunk);
        var stored = Seal(sealer, chunk, chunkHash, compressed);

        _ = Assert.Throws<CryptographicException>(() => sealer.Open(stored, chunkHash, chunk.Length + 1, compressed));
    }

    [Fact]
    internal void Open_Uncompressed_DeclaredSizeSmallerThanThePlaintext_IsRejectedBeforeDecrypting()
    {
        RecordingEncryption encryption = new();
        ChunkSealer sealer = new(this.CreateRandomKey(), encryption, new ZstdCompressionStrategy(), this.hashKey, this.hashStrategy);
        var chunk = CreateSample();
        var chunkHash = this.HashOf(chunk);
        var stored = Seal(sealer, chunk, chunkHash, false);

        var exception = Assert.Throws<CryptographicException>(
            () => sealer.Open(stored, chunkHash, chunk.Length - 1, false)
        );

        Assert.Multiple(
            () => Assert.Equal("Chunk size does not match the manifest.", exception.Message),
            () => Assert.Equal(0, encryption.Decryptions)
        );
    }

    [Fact]
    internal void Open_Compressed_ExpandingPastTheDeclaredSize_StopsDecompression()
    {
        var sealer = this.CreateSealer();
        var chunk = CreateSample();
        var chunkHash = this.HashOf(chunk);
        var stored = Seal(sealer, chunk, chunkHash, true);

        _ = Assert.Throws<InvalidDataException>(() => sealer.Open(stored, chunkHash, chunk.Length - 1, true));
    }

    [Fact]
    internal void IsPlausibleStoredSize_Uncompressed_AcceptsOnlyTheExactLength()
    {
        var sealer = this.CreateSealer();
        var exact = SampleSize + SealOverhead;

        Assert.True(sealer.IsPlausibleStoredSize(exact, SampleSize, false));
        Assert.False(sealer.IsPlausibleStoredSize(exact - 1, SampleSize, false));
        Assert.False(sealer.IsPlausibleStoredSize(exact + 1, SampleSize, false));
    }

    [Fact]
    internal void IsPlausibleStoredSize_Compressed_AcceptsAnyLengthBetweenTheNonceAndTagAndTheLimit()
    {
        var sealer = this.CreateSealer();

        Assert.False(sealer.IsPlausibleStoredSize(SealOverhead - 1, SampleSize, true));
        Assert.True(sealer.IsPlausibleStoredSize(SealOverhead, SampleSize, true));
        Assert.True(sealer.IsPlausibleStoredSize(MaximumStoredChunkSize, SampleSize, true));
        Assert.False(sealer.IsPlausibleStoredSize(MaximumStoredChunkSize + 1L, SampleSize, true));
    }

    [Fact]
    internal void MaximumStoredSize_Uncompressed_ChunkSizeAtTheIntegerLimit_Overflows()
    {
        var sealer = this.CreateSealer();

        _ = Assert.Throws<OverflowException>(() => sealer.MaximumStoredSize(int.MaxValue, false));
    }

    [Fact]
    internal void Seal_CompressionAtExactlyTheLimit_IsSealedAndAcceptedByTheReader()
    {
        ChunkSealer sealer = new(
            this.CreateRandomKey(),
            new Aegis256EncryptionStrategy(),
            new FixedCompression(new byte[LargestSealableCompressedSize]),
            this.hashKey,
            this.hashStrategy
        );
        var chunk = CreateSample();

        var stored = Seal(sealer, chunk, this.HashOf(chunk), true);

        Assert.Equal(MaximumStoredChunkSize, stored.Length);
        Assert.True(sealer.IsPlausibleStoredSize(stored.Length, chunk.Length, true));
    }

    [Fact]
    internal void Seal_CompressionLargerThanTheReaderAccepts_IsRefused()
    {
        ChunkSealer sealer = new(
            this.CreateRandomKey(),
            new Aegis256EncryptionStrategy(),
            new FixedCompression(new byte[LargestSealableCompressedSize + 1]),
            this.hashKey,
            this.hashStrategy
        );
        var chunk = CreateSample();

        _ = Assert.Throws<InvalidDataException>(() => Seal(sealer, chunk, this.HashOf(chunk), true));
    }

    [Fact]
    internal void Seal_Compressed_EncryptsExactlyTheCompressorsOutput()
    {
        byte[] compressedBytes = [9, 8, 7, 6, 5, 4, 3, 2, 1];
        ChunkSealer sealer = new(this.CreateRandomKey(), new Aegis256EncryptionStrategy(), new FixedCompression(compressedBytes), this.hashKey, this.hashStrategy);
        var chunk = CreateSample();

        var stored = Seal(sealer, chunk, this.HashOf(chunk), true);

        Assert.Equal(compressedBytes.Length + SealOverhead, stored.Length);
    }

    [Fact]
    internal void Seal_BindsTheChunkHashAsAssociatedDataUnderTheNonceItStores()
    {
        RecordingEncryption encryption = new();
        ChunkSealer sealer = new(this.CreateRandomKey(), encryption, new ZstdCompressionStrategy(), this.hashKey, this.hashStrategy);
        var chunk = CreateSample();
        var chunkHash = this.HashOf(chunk);

        var stored = Seal(sealer, chunk, chunkHash, false);

        var (nonce, associatedData) = Assert.Single(encryption.Encryptions);
        Assert.Equal(stored[..NonceSize], nonce);
        Assert.Equal(chunkHash, associatedData);
    }

    [Fact]
    internal void Open_StoredChunkShorterThanANonceAndATag_IsRefusedBeforeDecrypting()
    {
        RecordingEncryption encryption = new();
        ChunkSealer sealer = new(this.CreateRandomKey(), encryption, new ZstdCompressionStrategy(), this.hashKey, this.hashStrategy);

        _ = Assert.Throws<CryptographicException>(
            () => sealer.Open(new byte[SealOverhead - 1], this.HashOf([1]), 1, false)
        );

        Assert.Equal(0, encryption.Decryptions);
    }

    [Fact]
    internal void Seal_CompressionThatFails_PropagatesItsError()
    {
        ChunkSealer sealer = new(this.CreateRandomKey(), new Aegis256EncryptionStrategy(), new FailingCompression(), this.hashKey, this.hashStrategy);
        var chunk = CreateSample();

        var exception = Assert.Throws<InvalidDataException>(() => Seal(sealer, chunk, this.HashOf(chunk), true));

        Assert.Equal("compressor failed", exception.Message);
    }

    [Fact]
    internal void Seal_EncryptionThatFails_PropagatesItsError()
    {
        RecordingEncryption encryption = new() { FailEncryption = true };
        ChunkSealer sealer = new(this.CreateRandomKey(), encryption, new ZstdCompressionStrategy(), this.hashKey, this.hashStrategy);
        var chunk = CreateSample();

        _ = Assert.Throws<CryptographicException>(() => Seal(sealer, chunk, this.HashOf(chunk), false));
    }

    [Fact]
    internal void Seal_Never_StoresThePlaintextWithoutCallingTheCompressor()
    {
        FixedCompression compression = new([1]);
        ChunkSealer sealer = new(this.CreateRandomKey(), new Aegis256EncryptionStrategy(), compression, this.hashKey, this.hashStrategy);
        var chunk = CreateSample();

        var (stored, compressed) = sealer.Seal(chunk, this.HashOf(chunk), ChunkCompression.Never);

        using (stored)
        {
            Assert.Multiple(
                () => Assert.False(compressed),
                () => Assert.Equal(chunk.Length + SealOverhead, stored.Length),
                () => Assert.Equal(0, compression.Calls)
            );
        }
    }

    [Fact]
    internal void Seal_Always_IncompressibleChunk_IsStillStoredCompressed()
    {
        var sealer = this.CreateSealer();
        var chunk = CreateIncompressibleSample();
        var chunkHash = this.HashOf(chunk);

        var (storedBuffer, compressed) = sealer.Seal(chunk, chunkHash, ChunkCompression.Always);
        var stored = storedBuffer.Span.ToArray();
        storedBuffer.Dispose();

        Assert.Multiple(
            () => Assert.True(compressed),
            () => Assert.True(stored.Length > chunk.Length + SealOverhead, "Zstandard shrank random data.")
        );
        Assert.Equal(chunk, Open(sealer, stored, chunkHash, chunk.Length, compressed: true));
    }

    [Theory]
    [MemberData(nameof(CompressionModes))]
    internal void Open_WithTheOtherCompressionFlag_RejectsTheChunk(bool compressed)
    {
        var sealer = this.CreateSealer();
        var chunk = CreateSample();
        var chunkHash = this.HashOf(chunk);
        var stored = Seal(sealer, chunk, chunkHash, compressed);

        _ = Assert.ThrowsAny<Exception>(() => sealer.Open(stored, chunkHash, chunk.Length, !compressed));
    }

    /// <summary>
    /// Opens a stored chunk and returns a copy of the plaintext it handed over.
    /// </summary>
    /// <param name="sealer">The sealer the chunk was sealed with.</param>
    /// <param name="stored">The stored bytes of the chunk.</param>
    /// <param name="chunkHash">The keyed hash of the chunk.</param>
    /// <param name="chunkSize">The plaintext length of the chunk.</param>
    /// <param name="compressed">Whether the chunk is stored compressed.</param>
    /// <returns>The plaintext.</returns>
    private static byte[] Open(ChunkSealer sealer, byte[] stored, byte[] chunkHash, int chunkSize, bool compressed)
    {
        using var plaintext = sealer.Open(stored, chunkHash, chunkSize, compressed);

        return plaintext.Span.ToArray();
    }

    /// <summary>
    /// Seals a chunk always compressed or never, checks the sealer reports what it did, and returns a
    /// copy of the stored bytes.
    /// </summary>
    /// <param name="sealer">The sealer under test.</param>
    /// <param name="chunk">The plaintext of the chunk.</param>
    /// <param name="chunkHash">The keyed hash the chunk is sealed under.</param>
    /// <param name="compressed">Whether the chunk is compressed before it is encrypted.</param>
    /// <returns>The stored bytes.</returns>
    private static byte[] Seal(ChunkSealer sealer, byte[] chunk, byte[] chunkHash, bool compressed)
    {
        var (stored, storedCompressed) = sealer.Seal(
            chunk,
            chunkHash,
            compressed ? ChunkCompression.Always : ChunkCompression.Never
        );

        using (stored)
        {
            Assert.Equal(compressed, storedCompressed);

            return stored.Span.ToArray();
        }
    }

    /// <summary>
    /// Builds a sealer over AEGIS-256 with a fresh random key and the Zstandard compressor; whether a
    /// chunk is compressed is chosen when it is sealed.
    /// </summary>
    /// <returns>The sealer.</returns>
    private ChunkSealer CreateSealer()
    {
        return new ChunkSealer(
            this.CreateRandomKey(),
            new Aegis256EncryptionStrategy(),
            new ZstdCompressionStrategy(),
            this.hashKey,
            this.hashStrategy
        );
    }

    /// <summary>
    /// Computes the keyed hash of a chunk under the hash key the sealers in these tests share.
    /// </summary>
    /// <param name="chunk">The plaintext of the chunk.</param>
    /// <returns>The hash.</returns>
    private byte[] HashOf(byte[] chunk)
    {
        var hash = new byte[EncryptionConstants.ChunkHashSize];
        this.hashStrategy.ComputeHash(chunk, this.hashKey, hash);
        return hash;
    }

    /// <summary>
    /// Creates a random AEGIS-256 key of the production key size, disposed of once the test ends.
    /// </summary>
    /// <returns>The key.</returns>
    private IEncryptionKey CreateRandomKey()
    {
        var key = TestKeys.Random(EncryptionAlgorithm.Aegis256);
        this.ownedKeys.Add(key);
        return key;
    }

    /// <summary>
    /// Creates a fixed key of the production key size whose bytes count up from a seed.
    /// </summary>
    /// <param name="seed">The value of the first byte.</param>
    /// <returns>The key.</returns>
    private static byte[] CreateFixedKey(byte seed)
    {
        var key = new byte[EncryptionConstants.KeySize / 8];

        for (var i = 0; i < key.Length; i++)
        {
            key[i] = (byte)(seed + i);
        }

        return key;
    }

    /// <summary>
    /// Creates a deterministic, partially compressible sample chunk.
    /// </summary>
    /// <returns>The sample.</returns>
    private static byte[] CreateSample()
    {
        var sample = new byte[SampleSize];

        for (var i = 0; i < sample.Length; i++)
        {
            sample[i] = (byte)(i % 251 < 128 ? i % 7 : i % 251);
        }

        return sample;
    }

    /// <summary>
    /// Creates a deterministic sample chunk of pseudo-random bytes, which Zstandard cannot shrink.
    /// </summary>
    /// <returns>The sample.</returns>
    private static byte[] CreateIncompressibleSample()
    {
        var sample = new byte[SampleSize];
        new Random(4242).NextBytes(sample);

        return sample;
    }

    /// <summary>
    /// A compressor that ignores its input and writes fixed bytes, counting how often it is called.
    /// </summary>
    /// <param name="output">The bytes every compression writes.</param>
    private sealed class FixedCompression(byte[] output) : ICompressionStrategy
    {
        /// <summary>
        /// Gets the number of times <see cref="Compress"/> was called.
        /// </summary>
        public int Calls { get; private set; }

        /// <inheritdoc/>
        public int GetMaximumCompressedLength(int length)
        {
            return Math.Max(output.Length, length);
        }

        /// <inheritdoc/>
        public int Compress(ReadOnlySpan<byte> source, Span<byte> destination)
        {
            this.Calls++;
            output.CopyTo(destination);
            return output.Length;
        }

        /// <inheritdoc/>
        public int Decompress(ReadOnlySpan<byte> source, Span<byte> destination)
        {
            throw new NotSupportedException();
        }
    }

    /// <summary>
    /// A compressor whose compression always fails.
    /// </summary>
    private sealed class FailingCompression : ICompressionStrategy
    {
        /// <inheritdoc/>
        public int GetMaximumCompressedLength(int length)
        {
            return length;
        }

        /// <inheritdoc/>
        public int Compress(ReadOnlySpan<byte> source, Span<byte> destination)
        {
            throw new InvalidDataException("compressor failed");
        }

        /// <inheritdoc/>
        public int Decompress(ReadOnlySpan<byte> source, Span<byte> destination)
        {
            throw new NotSupportedException();
        }
    }

    /// <summary>
    /// An AEGIS-256 strategy that keeps a copy of the nonce and associated data of every encryption
    /// and counts decryptions, so a test can check what a chunk was sealed under and whether it was
    /// decrypted at all.
    /// </summary>
    private sealed class RecordingEncryption : IEncryptionAlgorithmStrategy
    {
        /// <summary>
        /// The real cipher the calls are forwarded to.
        /// </summary>
        private readonly Aegis256EncryptionStrategy inner = new();

        /// <summary>
        /// Gets a copy of the nonce and the associated data of every encryption.
        /// </summary>
        public List<(byte[] Nonce, byte[] AssociatedData)> Encryptions { get; } = [];

        /// <summary>
        /// Gets the number of decryptions attempted.
        /// </summary>
        public int Decryptions { get; private set; }

        /// <summary>
        /// Gets or sets a value indicating whether every encryption fails.
        /// </summary>
        public bool FailEncryption { get; set; }

        /// <inheritdoc/>
        public EncryptionAlgorithm Id => this.inner.Id;

        /// <inheritdoc/>
        public IEncryptionKey ExpandKey(ReadOnlySpan<byte> masterKey, ReadOnlySpan<byte> context)
        {
            return this.inner.ExpandKey(masterKey, context);
        }

        /// <inheritdoc/>
        public void EncryptChunk(
            ReadOnlySpan<byte> plaintext,
            IEncryptionKey key,
            ReadOnlySpan<byte> nonce,
            ReadOnlySpan<byte> associatedData,
            Span<byte> destination
        )
        {
            if (this.FailEncryption)
            {
                throw new CryptographicException("encryption failed");
            }

            this.Encryptions.Add(([.. nonce], [.. associatedData]));
            this.inner.EncryptChunk(plaintext, key, nonce, associatedData, destination);
        }

        /// <inheritdoc/>
        public void DecryptChunk(
            ReadOnlySpan<byte> ciphertext,
            IEncryptionKey key,
            ReadOnlySpan<byte> nonce,
            ReadOnlySpan<byte> associatedData,
            Span<byte> destination
        )
        {
            this.Decryptions++;
            this.inner.DecryptChunk(ciphertext, key, nonce, associatedData, destination);
        }
    }
}
