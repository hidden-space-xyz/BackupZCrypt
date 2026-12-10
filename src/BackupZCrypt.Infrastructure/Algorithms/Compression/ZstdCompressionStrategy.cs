using System.Collections.Concurrent;

using BackupZCrypt.Domain.Algorithms;

using ZstdSharp;

namespace BackupZCrypt.Infrastructure.Algorithms.Compression;

/// <summary>
/// Zstandard compression via ZstdSharp at level 3, the library's own default and the best balance of
/// ratio and speed: higher levels shrink typical backup data only a few percent more while compressing
/// several times slower, and lower ones save little time.
/// </summary>
/// <remarks>
/// Every call compresses or decompresses one whole buffer in a single pass, with no stream and no
/// intermediate copy. The compression and decompression contexts are expensive to create and cannot
/// be shared between threads, so each call borrows one from a pool and hands it back once done; the
/// pool never holds more contexts than were ever in use at the same time.
/// </remarks>
internal sealed class ZstdCompressionStrategy : ICompressionStrategy
{
    /// <summary>
    /// The Zstandard level every chunk is compressed at.
    /// </summary>
    internal const int CompressionLevel = 3;

    /// <summary>
    /// The compression contexts not in use.
    /// </summary>
    private readonly ConcurrentBag<Compressor> compressors = [];

    /// <summary>
    /// The decompression contexts not in use.
    /// </summary>
    private readonly ConcurrentBag<Decompressor> decompressors = [];

    /// <inheritdoc/>
    public int GetMaximumCompressedLength(int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);

        return Compressor.GetCompressBound(length);
    }

    /// <summary>
    /// Compresses <paramref name="source"/> into a single Zstandard frame written to
    /// <paramref name="destination"/>.
    /// </summary>
    /// <param name="source">The bytes to compress.</param>
    /// <param name="destination">The buffer the frame is written to.</param>
    /// <returns>The number of bytes written to <paramref name="destination"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is too short for the frame.</exception>
    public int Compress(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        var compressor = this.compressors.TryTake(out var pooled) ? pooled : new Compressor(CompressionLevel);

        try
        {
            return compressor.Wrap(source, destination);
        }
        catch (ZstdException exception)
        {
            throw new ArgumentException(
                "The destination is too short for the compressed frame.",
                nameof(destination),
                exception
            );
        }
        finally
        {
            this.compressors.Add(compressor);
        }
    }

    /// <summary>
    /// Decompresses the Zstandard frames in <paramref name="source"/> into
    /// <paramref name="destination"/>. A frame does not depend on the level it was written with, so
    /// this reads a frame written at any level, by a single pass or by a stream.
    /// </summary>
    /// <param name="source">The compressed frames.</param>
    /// <param name="destination">The buffer the decompressed bytes are written to.</param>
    /// <returns>The number of bytes written to <paramref name="destination"/>.</returns>
    /// <exception cref="InvalidDataException">
    /// <paramref name="source"/> is damaged or truncated, or it decompresses to more bytes than
    /// <paramref name="destination"/> holds.
    /// </exception>
    public int Decompress(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        var decompressor = this.decompressors.TryTake(out var pooled) ? pooled : new Decompressor();

        try
        {
            return decompressor.Unwrap(source, destination);
        }
        catch (ZstdException exception)
        {
            throw new InvalidDataException(
                "The compressed data is damaged or decompresses to more bytes than expected.",
                exception
            );
        }
        finally
        {
            this.decompressors.Add(decompressor);
        }
    }
}
