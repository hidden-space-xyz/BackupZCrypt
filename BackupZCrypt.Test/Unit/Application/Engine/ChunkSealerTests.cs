using System.Buffers;
using System.Security.Cryptography;

using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.Engine;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Infrastructure.Algorithms.Compression;
using BackupZCrypt.Infrastructure.Algorithms.Encryption;
using BackupZCrypt.Test.Common;
using BackupZCrypt.Test.Tools;

using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace BackupZCrypt.Test.Unit.Application.Engine;

/// <summary>
/// Unit tests for <see cref="ChunkSealer"/>, the single implementation of the stored chunk layout
/// shared by the writer, the reader, and the benchmark.
/// </summary>
/// <remarks>
/// The committed format fixtures pin what the reader accepts; the known-answer case here pins what
/// the writer produces, recomputed independently with libsodium's AEGIS-256 under the nonce the
/// stored chunk carries. The remaining cases pin the guards around the layout: what a reader refuses
/// before it allocates, what it refuses after it authenticates, that nothing reaches the destination
/// from a chunk that fails authentication, and that the intermediate copies are wiped.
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
    }

    [Fact]
    internal async Task Seal_Uncompressed_MatchesAnIndependentlyComputedCiphertext()
    {
        var key = CreateFixedKey(0x10);
        var chunk = OnDiskFormatFixtures.GoldenChunkContent;
        var chunkHash = SHA256.HashData(chunk);
        using var sealerKey = TestKeys.Import(EncryptionAlgorithm.Aegis256, key);
        ChunkSealer sealer = new(sealerKey, new Aegis256EncryptionStrategy(), new ZstdCompressionStrategy());

        var stored = await SealAsync(sealer, chunk, chunkHash, false);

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
        ChunkSealer sealer = new(key, encryption, new ZstdCompressionStrategy());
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
    internal async Task SealThenOpen_ReturnsTheOriginalPlaintext(bool compressed)
    {
        var sealer = this.CreateSealer();
        var chunk = CreateSample();
        var chunkHash = SHA256.HashData(chunk);

        var stored = await SealAsync(sealer, chunk, chunkHash, compressed);

        await using MemoryStream destination = new();
        var opened = await sealer.OpenAsync(
            stored,
            chunkHash,
            chunk.Length,
            compressed,
            destination,
            CancellationToken.None
        );

        Assert.Equal(chunk.Length, opened);
        Assert.Equal(chunk, destination.ToArray());
        Assert.True(sealer.IsPlausibleStoredSize(stored.Length, chunk.Length, compressed));
    }

    [Theory]
    [MemberData(nameof(CompressionModes))]
    internal async Task Open_AuthenticChunkWhosePlaintextIsNotTheHashedContent_IsRejected(bool compressed)
    {
        var sealer = this.CreateSealer();
        var chunk = CreateSample();
        var otherHash = SHA256.HashData([1, 2, 3]);
        var stored = await SealAsync(sealer, chunk, otherHash, compressed);

        await using MemoryStream destination = new();

        var exception = await Assert.ThrowsAsync<CryptographicException>(
            () => sealer.OpenAsync(stored, otherHash, chunk.Length, compressed, destination, CancellationToken.None)
        );

        Assert.Multiple(
            () => Assert.Equal("Chunk hash does not match the manifest.", exception.Message),
            () => Assert.True(compressed || destination.Length is 0, "An uncompressed chunk reached the destination before its hash was checked.")
        );
    }

    [Theory]
    [MemberData(nameof(CompressionModes))]
    internal async Task Reseal_SealsTheSameContentAgainUnderAFreshNonce(bool compressed)
    {
        var sealer = this.CreateSealer();
        var chunk = CreateSample();
        var chunkHash = SHA256.HashData(chunk);
        var stored = await SealAsync(sealer, chunk, chunkHash, compressed);

        var resealed = sealer.Reseal(stored, chunkHash);

        Assert.Multiple(
            () => Assert.Equal(stored.Length, resealed.Length),
            () => Assert.NotEqual(stored[..NonceSize], resealed[..NonceSize]),
            () => Assert.NotEqual(stored[NonceSize..], resealed[NonceSize..])
        );
        Assert.Equal(chunk, await OpenAsync(sealer, resealed, chunkHash, chunk.Length, compressed));
    }

    [Fact]
    internal async Task Reseal_TamperedChunk_FailsAuthenticationWithoutSealingAgain()
    {
        RecordingEncryption encryption = new();
        ChunkSealer sealer = new(this.CreateRandomKey(), encryption, new ZstdCompressionStrategy());
        var chunk = CreateSample();
        var chunkHash = SHA256.HashData(chunk);
        var stored = await SealAsync(sealer, chunk, chunkHash, false);
        stored[^1] ^= 0x01;

        _ = Assert.ThrowsAny<CryptographicException>(() => sealer.Reseal(stored, chunkHash));

        Assert.Multiple(
            () => Assert.Empty(encryption.Decrypted),
            () => Assert.Equal(2, encryption.Nonces.Count)
        );
    }

    [Fact]
    internal async Task Reseal_WipesTheDecryptedContent()
    {
        RecordingEncryption encryption = new();
        ChunkSealer sealer = new(this.CreateRandomKey(), encryption, new ZstdCompressionStrategy());
        var chunk = CreateSample();
        var chunkHash = SHA256.HashData(chunk);
        var stored = await SealAsync(sealer, chunk, chunkHash, false);

        _ = sealer.Reseal(stored, chunkHash);

        AssertAllWiped([Assert.Single(encryption.Decrypted)]);
    }

    [Theory]
    [MemberData(nameof(CompressionModes))]
    internal async Task Seal_SameChunkTwice_NeverReusesANonce(bool compressed)
    {
        var sealer = this.CreateSealer();
        var chunk = CreateSample();
        var chunkHash = SHA256.HashData(chunk);

        var first = await SealAsync(sealer, chunk, chunkHash, compressed);
        var second = await SealAsync(sealer, chunk, chunkHash, compressed);

        Assert.Equal(first.Length, second.Length);
        Assert.NotEqual(first[..NonceSize], second[..NonceSize]);
        Assert.Equal(chunk, await OpenAsync(sealer, first, chunkHash, chunk.Length, compressed));
        Assert.Equal(chunk, await OpenAsync(sealer, second, chunkHash, chunk.Length, compressed));
    }

    [Fact]
    internal async Task Seal_CompressorYieldingOtherBytesForTheSameChunk_IsSealedUnderAnotherNonce()
    {
        var key = this.CreateRandomKey();
        var chunk = CreateSample();
        var chunkHash = SHA256.HashData(chunk);
        ChunkSealer before = new(key, new Aegis256EncryptionStrategy(), SubstituteCompression([1, 2, 3, 4], asMemoryStream: true));
        ChunkSealer after = new(key, new Aegis256EncryptionStrategy(), SubstituteCompression([4, 3, 2, 1], asMemoryStream: true));

        var first = await SealAsync(before, chunk, chunkHash, true);
        var second = await SealAsync(after, chunk, chunkHash, true);

        Assert.NotEqual(first[..NonceSize], second[..NonceSize]);
    }

    [Fact]
    internal async Task Seal_Uncompressed_StoresExactlyThePlaintextPlusTheNonceAndTheTag()
    {
        var sealer = this.CreateSealer();
        var chunk = CreateSample();

        var stored = await SealAsync(sealer, chunk, SHA256.HashData(chunk), false);

        Assert.Equal(chunk.Length + SealOverhead, stored.Length);
        Assert.Equal(stored.Length, sealer.MaximumStoredSize(chunk.Length, false));
    }

    [Fact]
    internal async Task Seal_Compressed_StoresLessThanThePlaintextOfCompressibleData()
    {
        var sealer = this.CreateSealer();
        var chunk = CreateSample();

        var stored = await SealAsync(sealer, chunk, SHA256.HashData(chunk), true);

        Assert.True(stored.Length < chunk.Length);
        Assert.Equal(MaximumStoredChunkSize, sealer.MaximumStoredSize(chunk.Length, true));
    }

    [Theory]
    [MemberData(nameof(CompressionModes))]
    internal async Task Open_TamperedChunk_FailsAuthenticationAndWritesNothing(bool compressed)
    {
        var sealer = this.CreateSealer();
        var chunk = CreateSample();
        var chunkHash = SHA256.HashData(chunk);
        var stored = await SealAsync(sealer, chunk, chunkHash, compressed);
        stored[stored.Length / 2] ^= 0x01;

        await using MemoryStream destination = new();

        _ = await Assert.ThrowsAnyAsync<CryptographicException>(
            () => sealer.OpenAsync(stored, chunkHash, chunk.Length, compressed, destination, CancellationToken.None)
        );
        Assert.Equal(0, destination.Length);
    }

    [Theory]
    [MemberData(nameof(CompressionModes))]
    internal async Task Open_HashOfAnotherChunk_FailsAuthenticationAndWritesNothing(bool compressed)
    {
        var sealer = this.CreateSealer();
        var chunk = CreateSample();
        var stored = await SealAsync(sealer, chunk, SHA256.HashData(chunk), compressed);
        var otherHash = SHA256.HashData([1, 2, 3]);

        await using MemoryStream destination = new();

        _ = await Assert.ThrowsAnyAsync<CryptographicException>(
            () => sealer.OpenAsync(stored, otherHash, chunk.Length, compressed, destination, CancellationToken.None)
        );
        Assert.Equal(0, destination.Length);
    }

    [Theory]
    [MemberData(nameof(CompressionModes))]
    internal async Task Open_DeclaredSizeLargerThanThePlaintext_IsRejectedAfterAuthentication(bool compressed)
    {
        var sealer = this.CreateSealer();
        var chunk = CreateSample();
        var chunkHash = SHA256.HashData(chunk);
        var stored = await SealAsync(sealer, chunk, chunkHash, compressed);

        _ = await Assert.ThrowsAsync<CryptographicException>(
            () => sealer.OpenAsync(stored, chunkHash, chunk.Length + 1, compressed, Stream.Null, CancellationToken.None)
        );
    }

    [Fact]
    internal async Task Open_Uncompressed_DeclaredSizeSmallerThanThePlaintext_IsRejectedAfterAuthentication()
    {
        var sealer = this.CreateSealer();
        var chunk = CreateSample();
        var chunkHash = SHA256.HashData(chunk);
        var stored = await SealAsync(sealer, chunk, chunkHash, false);

        _ = await Assert.ThrowsAsync<CryptographicException>(
            () => sealer.OpenAsync(stored, chunkHash, chunk.Length - 1, false, Stream.Null, CancellationToken.None)
        );
    }

    [Fact]
    internal async Task Open_Compressed_ExpandingPastTheDeclaredSize_StopsDecompression()
    {
        var sealer = this.CreateSealer();
        var chunk = CreateSample();
        var chunkHash = SHA256.HashData(chunk);
        var stored = await SealAsync(sealer, chunk, chunkHash, true);

        _ = await Assert.ThrowsAsync<InvalidDataException>(
            () => sealer.OpenAsync(stored, chunkHash, chunk.Length - 1, true, Stream.Null, CancellationToken.None)
        );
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
    internal async Task Seal_CompressionAtExactlyTheLimit_IsSealedAndAcceptedByTheReader()
    {
        var compression = SubstituteCompression(new byte[LargestSealableCompressedSize], asMemoryStream: true);
        ChunkSealer sealer = new(this.CreateRandomKey(), new Aegis256EncryptionStrategy(), compression);
        var chunk = CreateSample();

        var stored = await SealAsync(sealer, chunk, SHA256.HashData(chunk), true);

        Assert.Equal(MaximumStoredChunkSize, stored.Length);
        Assert.True(sealer.IsPlausibleStoredSize(stored.Length, chunk.Length, true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    internal async Task Seal_CompressionLargerThanTheReaderAccepts_IsRefused(bool asMemoryStream)
    {
        var compression = SubstituteCompression(new byte[LargestSealableCompressedSize + 1], asMemoryStream);
        ChunkSealer sealer = new(this.CreateRandomKey(), new Aegis256EncryptionStrategy(), compression);
        var chunk = CreateSample();

        _ = await Assert.ThrowsAsync<InvalidDataException>(
            () => SealAsync(sealer, chunk, SHA256.HashData(chunk), true)
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    internal async Task Seal_CompressionReturningAnyStreamType_EncryptsItsWholeOutput(bool asMemoryStream)
    {
        byte[] compressedBytes = [9, 8, 7, 6, 5, 4, 3, 2, 1];
        var compression = SubstituteCompression(compressedBytes, asMemoryStream);
        ChunkSealer sealer = new(this.CreateRandomKey(), new Aegis256EncryptionStrategy(), compression);
        var chunk = CreateSample();

        var stored = await SealAsync(sealer, chunk, SHA256.HashData(chunk), true);

        Assert.Equal(compressedBytes.Length + SealOverhead, stored.Length);
    }

    [Fact]
    internal async Task Seal_BindsTheChunkHashAsAssociatedDataUnderTheNonceItStores()
    {
        RecordingEncryption encryption = new();
        ChunkSealer sealer = new(this.CreateRandomKey(), encryption, new ZstdCompressionStrategy());
        var chunk = CreateSample();
        var chunkHash = SHA256.HashData(chunk);

        var stored = await SealAsync(sealer, chunk, chunkHash, false);

        Assert.Equal(stored[..NonceSize], Assert.Single(encryption.Nonces));
        Assert.Equal(chunkHash, Assert.Single(encryption.AssociatedData));
    }

    [Fact]
    internal async Task Seal_WipesTheCompressionBuffer()
    {
        await using MemoryStream compressedOutput = new();
        compressedOutput.Write([1, 2, 3, 4, 5, 6, 7, 8]);
        compressedOutput.Position = 0;
        var compression = Substitute.For<ICompressionStrategy>();
        _ = compression
            .CompressAsync(Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<Stream>(compressedOutput));
        ChunkSealer sealer = new(this.CreateRandomKey(), new Aegis256EncryptionStrategy(), compression);
        var chunk = CreateSample();

        _ = await SealAsync(sealer, chunk, SHA256.HashData(chunk), true);

        Assert.All(compressedOutput.GetBuffer().AsSpan(0, 8).ToArray(), static b => Assert.Equal(0, b));
    }

    [Theory]
    [MemberData(nameof(CompressionModes))]
    internal async Task Open_Success_WipesTheDecryptedChunk(bool compressed)
    {
        RecordingEncryption encryption = new();
        ChunkSealer sealer = new(
            this.CreateRandomKey(),
            encryption,
            new ZstdCompressionStrategy()
        );
        var chunk = CreateSample();
        var chunkHash = SHA256.HashData(chunk);
        var stored = await SealAsync(sealer, chunk, chunkHash, compressed);

        _ = await sealer.OpenAsync(stored, chunkHash, chunk.Length, compressed, Stream.Null, CancellationToken.None);

        AssertAllWiped([Assert.Single(encryption.Decrypted)]);
    }

    [Fact]
    internal async Task Open_SizeMismatchAfterAuthentication_StillWipesTheDecryptedChunk()
    {
        RecordingEncryption encryption = new();
        ChunkSealer sealer = new(this.CreateRandomKey(), encryption, new ZstdCompressionStrategy());
        var chunk = CreateSample();
        var chunkHash = SHA256.HashData(chunk);
        var stored = await SealAsync(sealer, chunk, chunkHash, false);

        _ = await Assert.ThrowsAsync<CryptographicException>(
            () => sealer.OpenAsync(stored, chunkHash, chunk.Length - 1, false, Stream.Null, CancellationToken.None)
        );

        AssertAllWiped([Assert.Single(encryption.Decrypted)]);
    }

    [Fact]
    internal async Task Open_StoredChunkShorterThanANonceAndATag_IsRefusedBeforeDecrypting()
    {
        RecordingEncryption encryption = new();
        ChunkSealer sealer = new(this.CreateRandomKey(), encryption, new ZstdCompressionStrategy());
        var stored = new byte[SealOverhead - 1];

        _ = await Assert.ThrowsAsync<CryptographicException>(
            () => sealer.OpenAsync(stored, SHA256.HashData([1]), 1, false, Stream.Null, CancellationToken.None)
        );

        Assert.Empty(encryption.Nonces);
    }

    [Fact]
    internal async Task Seal_ChunkNotBackedByAnArray_OpensToTheSameBytesAsOneInAnArray()
    {
        var sealer = this.CreateSealer();
        var chunk = CreateSample();
        var chunkHash = SHA256.HashData(chunk);
        using NativeMemory native = new(chunk);

        var fromArray = await SealAsync(sealer, chunk, chunkHash, true);
        var fromNative = await SealAsync(sealer, native.Memory, chunkHash, true);

        Assert.Equal(fromArray.Length, fromNative.Length);
        Assert.Equal(chunk, await OpenAsync(sealer, fromNative, chunkHash, chunk.Length, true));
    }

    [Fact]
    internal async Task Seal_CompressionThatFails_PropagatesItsError()
    {
        var compression = Substitute.For<ICompressionStrategy>();
        _ = compression
            .CompressAsync(Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidDataException("compressor failed"));
        ChunkSealer sealer = new(this.CreateRandomKey(), new Aegis256EncryptionStrategy(), compression);
        var chunk = CreateSample();

        var exception = await Assert.ThrowsAsync<InvalidDataException>(
            () => SealAsync(sealer, chunk, SHA256.HashData(chunk), true)
        );
        Assert.Equal("compressor failed", exception.Message);
    }

    [Fact]
    internal async Task Seal_CompressedStreamFailingToClose_PropagatesItsErrorAndEncryptsNothing()
    {
        RecordingEncryption encryption = new();
        var compression = Substitute.For<ICompressionStrategy>();
        _ = compression
            .CompressAsync(Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<Stream>(new FailingDisposeStream([1, 2, 3])));
        ChunkSealer sealer = new(this.CreateRandomKey(), encryption, compression);
        var chunk = CreateSample();

        _ = await Assert.ThrowsAsync<IOException>(
            () => SealAsync(sealer, chunk, SHA256.HashData(chunk), true)
        );
        Assert.Empty(encryption.Nonces);
    }

    [Fact]
    internal async Task Seal_Never_StoresThePlaintextWithoutCallingTheCompressor()
    {
        var compression = Substitute.For<ICompressionStrategy>();
        ChunkSealer sealer = new(this.CreateRandomKey(), new Aegis256EncryptionStrategy(), compression);
        var chunk = CreateSample();

        var (stored, compressed) = await sealer.SealAsync(
            chunk,
            SHA256.HashData(chunk),
            ChunkCompression.Never,
            CancellationToken.None
        );

        Assert.Multiple(
            () => Assert.False(compressed),
            () => Assert.Equal(chunk.Length + SealOverhead, stored.Length),
            () => Assert.Empty(compression.ReceivedCalls())
        );
    }

    [Fact]
    internal async Task Seal_Always_IncompressibleChunk_IsStillStoredCompressed()
    {
        var sealer = this.CreateSealer();
        var chunk = CreateIncompressibleSample();
        var chunkHash = SHA256.HashData(chunk);

        var (stored, compressed) = await sealer.SealAsync(chunk, chunkHash, ChunkCompression.Always, CancellationToken.None);

        Assert.Multiple(
            () => Assert.True(compressed),
            () => Assert.True(stored.Length > chunk.Length + SealOverhead, "Zstandard shrank random data.")
        );
        Assert.Equal(chunk, await OpenAsync(sealer, stored, chunkHash, chunk.Length, compressed: true));
    }

    [Fact]
    internal async Task Seal_WhenWorthwhile_CompressibleChunk_IsStoredCompressed()
    {
        var sealer = this.CreateSealer();
        var chunk = CreateSample();
        var chunkHash = SHA256.HashData(chunk);

        var (stored, compressed) = await sealer.SealAsync(chunk, chunkHash, ChunkCompression.WhenWorthwhile, CancellationToken.None);

        Assert.Multiple(
            () => Assert.True(compressed),
            () => Assert.True(stored.Length < chunk.Length)
        );
        Assert.Equal(chunk, await OpenAsync(sealer, stored, chunkHash, chunk.Length, compressed: true));
    }

    [Fact]
    internal async Task Seal_WhenWorthwhile_IncompressibleChunk_IsStoredAsItsPlaintext()
    {
        var sealer = this.CreateSealer();
        var chunk = CreateIncompressibleSample();
        var chunkHash = SHA256.HashData(chunk);

        var (stored, compressed) = await sealer.SealAsync(chunk, chunkHash, ChunkCompression.WhenWorthwhile, CancellationToken.None);

        Assert.Multiple(
            () => Assert.False(compressed),
            () => Assert.Equal(chunk.Length + SealOverhead, stored.Length)
        );
        Assert.Equal(chunk, await OpenAsync(sealer, stored, chunkHash, chunk.Length, compressed: false));
    }

    [Theory]
    [InlineData(SampleSize - (SampleSize / CompressionPolicy.MinimumSavingDivisor), true)]
    [InlineData(SampleSize - (SampleSize / CompressionPolicy.MinimumSavingDivisor) + 1, false)]
    internal async Task Seal_WhenWorthwhile_KeepsTheCompressedFormOnlyWhenItSavesASixteenth(
        int compressedLength,
        bool expectCompressed
    )
    {
        var compressedBytes = new byte[compressedLength];
        compressedBytes.AsSpan().Fill(0x5A);
        RecordingEncryption encryption = new();
        ChunkSealer sealer = new(
            this.CreateRandomKey(),
            encryption,
            SubstituteCompression(compressedBytes, asMemoryStream: true)
        );
        var chunk = CreateSample();
        var chunkHash = SHA256.HashData(chunk);

        var (stored, compressed) = await sealer.SealAsync(chunk, chunkHash, ChunkCompression.WhenWorthwhile, CancellationToken.None);
        var content = ChunkCrypto.Open(stored, chunkHash, this.ownedKeys[^1], new Aegis256EncryptionStrategy());

        Assert.Multiple(
            () => Assert.Equal(expectCompressed, compressed),
            () => Assert.Equal(expectCompressed ? compressedBytes : chunk, content)
        );
    }

    [Fact]
    internal async Task Seal_WhenWorthwhile_CompressionLargerThanTheReaderAccepts_StoresThePlaintext()
    {
        var compression = SubstituteCompression(new byte[LargestSealableCompressedSize + 1], asMemoryStream: true);
        ChunkSealer sealer = new(this.CreateRandomKey(), new Aegis256EncryptionStrategy(), compression);
        var chunk = CreateSample();

        var (stored, compressed) = await sealer.SealAsync(
            chunk,
            SHA256.HashData(chunk),
            ChunkCompression.WhenWorthwhile,
            CancellationToken.None
        );

        Assert.Multiple(
            () => Assert.False(compressed),
            () => Assert.Equal(chunk.Length + SealOverhead, stored.Length)
        );
    }

    [Fact]
    internal async Task Seal_WhenWorthwhile_CompressedFormNotKept_StillWipesTheCompressionBuffer()
    {
        var notSmaller = new byte[SampleSize];
        Array.Fill(notSmaller, (byte)0x5A);
        await using MemoryStream compressedOutput = new();
        compressedOutput.Write(notSmaller);
        compressedOutput.Position = 0;
        var compression = Substitute.For<ICompressionStrategy>();
        _ = compression
            .CompressAsync(Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<Stream>(compressedOutput));
        ChunkSealer sealer = new(this.CreateRandomKey(), new Aegis256EncryptionStrategy(), compression);
        var chunk = CreateSample();

        var (_, compressed) = await sealer.SealAsync(
            chunk,
            SHA256.HashData(chunk),
            ChunkCompression.WhenWorthwhile,
            CancellationToken.None
        );

        Assert.Multiple(
            () => Assert.False(compressed),
            () => Assert.All(compressedOutput.GetBuffer().AsSpan(0, SampleSize).ToArray(), static b => Assert.Equal(0, b))
        );
    }

    [Theory]
    [MemberData(nameof(CompressionModes))]
    internal async Task Open_WithTheOtherCompressionFlag_RejectsTheChunkAndWritesNothingUsable(bool compressed)
    {
        var sealer = this.CreateSealer();
        var chunk = CreateSample();
        var chunkHash = SHA256.HashData(chunk);
        var stored = await SealAsync(sealer, chunk, chunkHash, compressed);

        await using MemoryStream destination = new();

        _ = await Assert.ThrowsAnyAsync<Exception>(
            () => sealer.OpenAsync(stored, chunkHash, chunk.Length, !compressed, destination, CancellationToken.None)
        );
        Assert.NotEqual(chunk, destination.ToArray());
    }

    /// <summary>
    /// Asserts that every recorded buffer holds only zero bytes.
    /// </summary>
    /// <param name="buffers">The recorded buffers.</param>
    private static void AssertAllWiped(IEnumerable<byte[]> buffers)
    {
        Assert.All(buffers, static buffer => Assert.All(buffer, static b => Assert.Equal(0, b)));
    }

    /// <summary>
    /// Opens a stored chunk and returns the plaintext it wrote.
    /// </summary>
    /// <param name="sealer">The sealer the chunk was sealed with.</param>
    /// <param name="stored">The stored bytes of the chunk.</param>
    /// <param name="chunkHash">The content hash of the chunk.</param>
    /// <param name="chunkSize">The plaintext length of the chunk.</param>
    /// <param name="compressed">Whether the chunk is stored compressed.</param>
    /// <returns>The plaintext.</returns>
    private static async Task<byte[]> OpenAsync(
        ChunkSealer sealer,
        byte[] stored,
        byte[] chunkHash,
        int chunkSize,
        bool compressed
    )
    {
        await using MemoryStream destination = new();

        _ = await sealer.OpenAsync(stored, chunkHash, chunkSize, compressed, destination, CancellationToken.None);

        return destination.ToArray();
    }

    /// <summary>
    /// Seals a chunk always compressed or never, and checks the sealer reports what it did.
    /// </summary>
    /// <param name="sealer">The sealer under test.</param>
    /// <param name="chunk">The plaintext of the chunk.</param>
    /// <param name="chunkHash">The content hash the chunk is sealed under.</param>
    /// <param name="compressed">Whether the chunk is compressed before it is encrypted.</param>
    /// <returns>The stored bytes.</returns>
    private static async Task<byte[]> SealAsync(
        ChunkSealer sealer,
        ReadOnlyMemory<byte> chunk,
        byte[] chunkHash,
        bool compressed
    )
    {
        var (stored, storedCompressed) = await sealer.SealAsync(
            chunk,
            chunkHash,
            compressed ? ChunkCompression.Always : ChunkCompression.Never,
            CancellationToken.None
        );

        Assert.Equal(compressed, storedCompressed);

        return stored;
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
            new ZstdCompressionStrategy()
        );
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
    /// Creates a compression strategy that ignores its input and yields fixed bytes, either as a
    /// <see cref="MemoryStream"/> or wrapped in another stream type.
    /// </summary>
    /// <param name="output">The bytes the strategy yields.</param>
    /// <param name="asMemoryStream">Whether the yielded stream is a <see cref="MemoryStream"/>.</param>
    /// <returns>The substitute strategy.</returns>
    private static ICompressionStrategy SubstituteCompression(byte[] output, bool asMemoryStream)
    {
        var compression = Substitute.For<ICompressionStrategy>();
        _ = compression
            .CompressAsync(Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(OpenFixedStream(output, asMemoryStream)));

        return compression;
    }

    /// <summary>
    /// Opens a read-only stream over a copy of fixed bytes, either as a <see cref="MemoryStream"/>
    /// or wrapped in another stream type.
    /// </summary>
    /// <param name="contents">The bytes the stream yields.</param>
    /// <param name="asMemoryStream">Whether the stream is a <see cref="MemoryStream"/>.</param>
    /// <returns>The stream, which the caller owns and disposes.</returns>
    private static Stream OpenFixedStream(byte[] contents, bool asMemoryStream)
    {
        MemoryStream memory = new(contents.ToArray(), writable: false);
        return asMemoryStream ? memory : new BufferedStream(memory);
    }

    /// <summary>
    /// A stream over fixed bytes whose asynchronous disposal fails, as a compression stream might
    /// when flushing its last block.
    /// </summary>
    /// <param name="contents">The bytes the stream yields.</param>
    private sealed class FailingDisposeStream(byte[] contents) : MemoryStream(contents, writable: false)
    {
        /// <inheritdoc/>
        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();

            throw new IOException("close failed");
        }
    }

    /// <summary>
    /// Memory that hides the array behind it, so the sealer has to treat it as memory it cannot
    /// wrap without copying.
    /// </summary>
    /// <param name="contents">The bytes exposed.</param>
    private sealed class NativeMemory(byte[] contents) : MemoryManager<byte>
    {
        /// <inheritdoc/>
        public override Span<byte> GetSpan()
        {
            return contents;
        }

        /// <inheritdoc/>
        public override MemoryHandle Pin(int elementIndex = 0)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc/>
        public override void Unpin()
        {
        }

        /// <inheritdoc/>
        protected override void Dispose(bool disposing)
        {
        }
    }

    /// <summary>
    /// An AEGIS-256 strategy that keeps a copy of every nonce and associated data it is handed, so a
    /// test can check what a chunk was sealed under, and a reference to every plaintext array it
    /// returns, so a test can check it was wiped afterwards.
    /// </summary>
    private sealed class RecordingEncryption : IEncryptionAlgorithmStrategy
    {
        /// <summary>
        /// The real cipher the calls are forwarded to.
        /// </summary>
        private readonly Aegis256EncryptionStrategy inner = new();

        /// <summary>
        /// Gets a copy of every nonce the sealer passed in.
        /// </summary>
        public List<byte[]> Nonces { get; } = [];

        /// <summary>
        /// Gets a copy of every associated data the sealer passed in.
        /// </summary>
        public List<byte[]> AssociatedData { get; } = [];

        /// <summary>
        /// Gets the plaintext arrays handed back to the sealer by decryption.
        /// </summary>
        public List<byte[]> Decrypted { get; } = [];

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
            this.Nonces.Add([.. nonce]);
            this.AssociatedData.Add([.. associatedData]);

            this.inner.EncryptChunk(plaintext, key, nonce, associatedData, destination);
        }

        /// <inheritdoc/>
        public byte[] DecryptChunk(
            ReadOnlySpan<byte> ciphertext,
            IEncryptionKey key,
            ReadOnlySpan<byte> nonce,
            ReadOnlySpan<byte> associatedData
        )
        {
            this.Nonces.Add([.. nonce]);
            this.AssociatedData.Add([.. associatedData]);

            var plaintext = this.inner.DecryptChunk(ciphertext, key, nonce, associatedData);
            this.Decrypted.Add(plaintext);

            return plaintext;
        }
    }
}
