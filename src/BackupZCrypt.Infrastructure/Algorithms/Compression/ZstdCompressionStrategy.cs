using System.Buffers;
using System.Collections.Concurrent;
using System.IO.Compression;

using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.Infrastructure.Algorithms.Compression;

/// <summary>
/// Zstandard compression via the implementation built into .NET at level 3, Zstandard's own default and
/// the best balance of ratio and speed: higher levels shrink typical backup data only a few percent more
/// while compressing several times slower, and lower ones save little time.
/// </summary>
/// <remarks>
/// Every call compresses or decompresses one whole buffer in a single pass, with no stream and no
/// intermediate copy. The compression contexts are expensive to create and cannot be shared between
/// threads, so each call borrows one from a pool and hands it back once done; the pool never holds more
/// contexts than were ever in use at the same time. A decompression context is cheap enough to be
/// created for every call.
/// </remarks>
internal sealed class ZstdCompressionStrategy : ICompressionStrategy
{
    /// <summary>
    /// The Zstandard level every chunk is compressed at.
    /// </summary>
    internal const int CompressionLevel = 3;

    /// <summary>
    /// The compression contexts not in use, each ready to start a new frame.
    /// </summary>
    private readonly ConcurrentBag<ZstandardEncoder> encoders = [];

    /// <inheritdoc/>
    public int GetMaximumCompressedLength(int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);

        return checked((int)ZstandardEncoder.GetMaxCompressedLength(length));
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
        var encoder = this.encoders.TryTake(out var pooled) ? pooled : new ZstandardEncoder(CompressionLevel);

        try
        {
            var status = encoder.Compress(source, destination, out _, out var bytesWritten, isFinalBlock: true);

            return status is OperationStatus.Done
                ? bytesWritten
                : throw new ArgumentException(
                    "The destination is too short for the compressed frame.",
                    nameof(destination)
                );
        }
        finally
        {
            encoder.Reset();
            this.encoders.Add(encoder);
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
    /// <paramref name="source"/> is empty, damaged or truncated, or it decompresses to more bytes than
    /// <paramref name="destination"/> holds.
    /// </exception>
    public int Decompress(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        return ZstandardDecoder.TryDecompress(source, destination, out var bytesWritten)
            ? bytesWritten
            : throw new InvalidDataException("The compressed data is damaged or decompresses to more bytes than expected.");
    }
}
