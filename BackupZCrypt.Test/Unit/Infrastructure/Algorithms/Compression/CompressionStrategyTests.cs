using BackupZCrypt.Infrastructure.Algorithms.Compression;

using ZstdSharp;

namespace BackupZCrypt.Test.Unit.Infrastructure.Algorithms.Compression;

/// <summary>
/// Unit tests for <see cref="ZstdCompressionStrategy"/>, the one compressor every compressed chunk is
/// written and read with.
/// </summary>
/// <remarks>
/// Decompression runs on restore, so a damaged or truncated frame has to fail loudly rather than hand
/// back a short buffer that would be written to disk as a silently truncated file. The concrete
/// exception type belongs to the zstd binding, so only the failure itself is asserted.
/// </remarks>
public sealed class CompressionStrategyTests
{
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
    /// Compresses a buffer and drains the resulting stream so tests can assert on the raw bytes.
    /// </summary>
    /// <param name="strategy">The compression strategy to exercise.</param>
    /// <param name="input">The bytes to compress.</param>
    /// <returns>The compressed representation of <paramref name="input"/>.</returns>
    private static async Task<byte[]> CompressToBytesAsync(
        ZstdCompressionStrategy strategy,
        byte[] input
    )
    {
        await using MemoryStream source = new(input);
        await using var compressed = await strategy.CompressAsync(source);
        await using MemoryStream collected = new();
        await compressed.CopyToAsync(collected);
        return collected.ToArray();
    }

    /// <summary>
    /// Decompresses a buffer and drains the resulting stream so tests can compare it to the original.
    /// </summary>
    /// <param name="strategy">The compression strategy to exercise.</param>
    /// <param name="compressed">The bytes previously produced by <see cref="CompressToBytesAsync"/>.</param>
    /// <returns>The recovered plaintext bytes.</returns>
    private static async Task<byte[]> DecompressToBytesAsync(
        ZstdCompressionStrategy strategy,
        byte[] compressed
    )
    {
        await using var decompressed = await strategy.DecompressAsync(new MemoryStream(compressed));
        await using MemoryStream collected = new();
        await decompressed.CopyToAsync(collected);
        return collected.ToArray();
    }

    [Fact]
    internal void CompressionLevel_IsZstandardsOwnDefault()
    {
        Assert.Equal(3, ZstdCompressionStrategy.CompressionLevel);
    }

    [Fact]
    internal async Task Roundtrip_RecoversCompressibleDataAfterShrinkingIt()
    {
        ZstdCompressionStrategy strategy = new();
        var original = CompressiblePattern(200 * 1024);

        var compressed = await CompressToBytesAsync(strategy, original);
        var restored = await DecompressToBytesAsync(strategy, compressed);

        Assert.Multiple(
            () => Assert.Equal(original, restored),
            () => Assert.True(
                compressed.Length < original.Length / 16,
                $"Expected compressed length {compressed.Length} to be far below the original {original.Length}."
            )
        );
    }

    [Fact]
    internal async Task Roundtrip_IncompressibleData_RecoversItWithBoundedExpansion()
    {
        ZstdCompressionStrategy strategy = new();
        var original = RandomBytes(64 * 1024, seed: 2024);

        var compressed = await CompressToBytesAsync(strategy, original);
        var restored = await DecompressToBytesAsync(strategy, compressed);

        Assert.Multiple(
            () => Assert.Equal(original, restored),
            () =>
                Assert.True(
                    compressed.Length <= original.Length + 1024,
                    $"Incompressible input grew from {original.Length} to {compressed.Length} bytes. "
                        + "Full compression stores already-compressed chunks (media, archives) expanded "
                        + "rather than shrunk, so the overhead has to stay a small constant."
                )
        );
    }

    [Theory]
    [InlineData(1)]
    [InlineData(19)]
    internal async Task Decompress_FrameWrittenAtAnotherLevel_RecoversOriginal(int level)
    {
        var original = CompressiblePattern(32 * 1024);
        using Compressor compressor = new(level);

        var restored = await DecompressToBytesAsync(
            new ZstdCompressionStrategy(),
            compressor.Wrap(original).ToArray()
        );

        Assert.Equal(original, restored);
    }

    [Fact]
    internal async Task Decompress_CorruptOrTruncatedFrame_FailsInsteadOfReturningPartialData()
    {
        ZstdCompressionStrategy strategy = new();
        var compressed = await CompressToBytesAsync(strategy, CompressiblePattern(32 * 1024));
        var truncated = compressed[..(compressed.Length / 2)];
        var garbage = RandomBytes(1024, seed: 777);

        _ = await Assert.ThrowsAnyAsync<Exception>(
            async () => await DecompressToBytesAsync(strategy, truncated)
        );
        _ = await Assert.ThrowsAnyAsync<Exception>(
            async () => await DecompressToBytesAsync(strategy, garbage)
        );
    }
}
