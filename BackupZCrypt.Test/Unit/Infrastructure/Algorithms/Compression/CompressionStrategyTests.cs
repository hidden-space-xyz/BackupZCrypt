using BackupZCrypt.Infrastructure.Algorithms.Compression;

using ZstdSharp;

namespace BackupZCrypt.Test.Unit.Infrastructure.Algorithms.Compression;

/// <summary>
/// Unit tests for <see cref="ZstdCompressionStrategy"/>, the one compressor every compressed chunk and
/// every manifest document is written and read with.
/// </summary>
/// <remarks>
/// Decompression runs on restore, so a damaged or truncated frame, or one that expands past the
/// buffer it is given, has to fail loudly rather than hand back a short or overflowing buffer that
/// would be written to disk as a silently corrupted file.
/// </remarks>
public sealed class CompressionStrategyTests
{
    [Fact]
    internal void CompressionLevel_IsZstandardsOwnDefault()
    {
        Assert.Equal(3, ZstdCompressionStrategy.CompressionLevel);
    }

    [Fact]
    internal void Roundtrip_RecoversCompressibleDataAfterShrinkingIt()
    {
        ZstdCompressionStrategy strategy = new();
        var original = CompressiblePattern(200 * 1024);

        var compressed = Compress(strategy, original);
        var restored = Decompress(strategy, compressed, original.Length);

        Assert.Multiple(
            () => Assert.Equal(original, restored),
            () => Assert.True(
                compressed.Length < original.Length / 16,
                $"Expected compressed length {compressed.Length} to be far below the original {original.Length}."
            )
        );
    }

    [Fact]
    internal void Roundtrip_IncompressibleData_RecoversItWithBoundedExpansion()
    {
        ZstdCompressionStrategy strategy = new();
        var original = RandomBytes(64 * 1024, seed: 2024);

        var compressed = Compress(strategy, original);
        var restored = Decompress(strategy, compressed, original.Length);

        Assert.Multiple(
            () => Assert.Equal(original, restored),
            () => Assert.True(
                compressed.Length <= original.Length + 1024,
                $"Incompressible input grew from {original.Length} to {compressed.Length} bytes. "
                    + "Full compression stores already-compressed chunks (media, archives) expanded "
                    + "rather than shrunk, so the overhead has to stay a small constant."
            ),
            () => Assert.True(compressed.Length <= strategy.GetMaximumCompressedLength(original.Length))
        );
    }

    [Fact]
    internal void Roundtrip_EmptyInput_RecoversNothing()
    {
        ZstdCompressionStrategy strategy = new();

        var compressed = Compress(strategy, []);

        Assert.Multiple(
            () => Assert.NotEmpty(compressed),
            () => Assert.Empty(Decompress(strategy, compressed, 0))
        );
    }

    [Theory]
    [InlineData(1)]
    [InlineData(19)]
    internal void Decompress_FrameWrittenAtAnotherLevel_RecoversOriginal(int level)
    {
        var original = CompressiblePattern(32 * 1024);
        using Compressor compressor = new(level);

        var restored = Decompress(new ZstdCompressionStrategy(), compressor.Wrap(original).ToArray(), original.Length);

        Assert.Equal(original, restored);
    }

    [Fact]
    internal void Decompress_FrameWrittenByAStreamWithoutItsContentSize_RecoversOriginal()
    {
        var original = CompressiblePattern(300 * 1024);
        using MemoryStream compressed = new();

        using (CompressionStream stream = new(compressed, ZstdCompressionStrategy.CompressionLevel))
        {
            stream.Write(original);
        }

        Assert.Equal(original, Decompress(new ZstdCompressionStrategy(), compressed.ToArray(), original.Length));
    }

    [Fact]
    internal void Decompress_CorruptOrTruncatedFrame_FailsInsteadOfReturningPartialData()
    {
        ZstdCompressionStrategy strategy = new();
        var compressed = Compress(strategy, CompressiblePattern(32 * 1024));
        var truncated = compressed[..(compressed.Length / 2)];
        var garbage = RandomBytes(1024, seed: 777);

        Assert.Multiple(
            () => Assert.Throws<InvalidDataException>(() => Decompress(strategy, truncated, 32 * 1024)),
            () => Assert.Throws<InvalidDataException>(() => Decompress(strategy, garbage, 32 * 1024))
        );
    }

    [Fact]
    internal void Decompress_FrameLargerThanTheDestination_FailsInsteadOfOverflowing()
    {
        ZstdCompressionStrategy strategy = new();
        var original = CompressiblePattern(32 * 1024);
        var compressed = Compress(strategy, original);

        _ = Assert.Throws<InvalidDataException>(() => Decompress(strategy, compressed, original.Length - 1));
    }

    [Fact]
    internal void Compress_DestinationTooShortForTheFrame_IsRefused()
    {
        ZstdCompressionStrategy strategy = new();
        var original = RandomBytes(4096, seed: 5);

        _ = Assert.Throws<ArgumentException>(() => strategy.Compress(original, new byte[16]));
    }

    [Fact]
    internal void GetMaximumCompressedLength_NegativeLength_IsRefused()
    {
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => new ZstdCompressionStrategy().GetMaximumCompressedLength(-1));
    }

    [Fact]
    internal async Task CompressAndDecompress_ManyAtOnce_EachRoundTripsItsOwnData()
    {
        ZstdCompressionStrategy strategy = new();

        var results = await Task.WhenAll(
            Enumerable.Range(0, 64).Select(seed => Task.Run(() =>
            {
                var original = seed % 2 is 0 ? RandomBytes(16 * 1024, seed) : CompressiblePattern((16 * 1024) + seed);
                var restored = Decompress(strategy, Compress(strategy, original), original.Length);
                return original.AsSpan().SequenceEqual(restored);
            }))
        );

        Assert.All(results, Assert.True);
    }

    /// <summary>
    /// Produces incompressible-looking bytes from a fixed seed so failures reproduce exactly.
    /// </summary>
    /// <param name="length">The number of bytes to produce.</param>
    /// <param name="seed">The seed that makes the sequence deterministic.</param>
    /// <returns>A buffer of pseudo-random bytes.</returns>
    private static byte[] RandomBytes(int length, int seed)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    /// <summary>
    /// Produces a repeating 16-byte ramp, a highly redundant pattern any level should shrink.
    /// </summary>
    /// <param name="length">The number of bytes to produce.</param>
    /// <returns>A buffer whose bytes cycle from 0 through 15.</returns>
    private static byte[] CompressiblePattern(int length)
    {
        var data = new byte[length];
        for (var i = 0; i < length; i++)
        {
            data[i] = (byte)(i % 16);
        }

        return data;
    }

    /// <summary>
    /// Compresses a buffer into a destination of the size the strategy asks for and returns the frame.
    /// </summary>
    /// <param name="strategy">The compression strategy to exercise.</param>
    /// <param name="input">The bytes to compress.</param>
    /// <returns>The compressed frame.</returns>
    private static byte[] Compress(ZstdCompressionStrategy strategy, byte[] input)
    {
        var destination = new byte[strategy.GetMaximumCompressedLength(input.Length)];
        var length = strategy.Compress(input, destination);
        return destination[..length];
    }

    /// <summary>
    /// Decompresses a frame into a destination of the given length and returns what was written.
    /// </summary>
    /// <param name="strategy">The compression strategy to exercise.</param>
    /// <param name="compressed">The compressed frame.</param>
    /// <param name="destinationLength">The length of the destination buffer.</param>
    /// <returns>The decompressed bytes.</returns>
    private static byte[] Decompress(ZstdCompressionStrategy strategy, byte[] compressed, int destinationLength)
    {
        var destination = new byte[destinationLength];
        var length = strategy.Decompress(compressed, destination);
        return destination[..length];
    }
}
