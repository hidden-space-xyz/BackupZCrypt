using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.FileSystem;

using ZstdSharp;

namespace BackupZCrypt.Infrastructure.Algorithms.Compression;

/// <summary>
/// Zstandard compression via ZstdSharp at level 3, the library's own default and the best balance of
/// ratio and speed: higher levels shrink typical backup data only a few percent more while compressing
/// several times slower, and lower ones save little time.
/// </summary>
internal sealed class ZstdCompressionStrategy : ICompressionStrategy
{
    /// <summary>
    /// The Zstandard level every chunk is compressed at.
    /// </summary>
    internal const int CompressionLevel = 3;

    /// <summary>
    /// Compresses the input stream with zstd and returns a rewound stream positioned at the
    /// start of the compressed data. Compression is performed entirely in memory because chunk
    /// sizes are bounded by the chunking strategy; spilling plaintext-derived data to temporary
    /// files would leak unencrypted content to disk.
    /// </summary>
    /// <param name="inputStream">The data to compress.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A stream over the compressed data, positioned at offset zero.</returns>
    public async Task<Stream> CompressAsync(
        Stream inputStream,
        CancellationToken cancellationToken = default
    )
    {
        MemoryStream output = new();

        await using (CompressionStream zstd = new(output, CompressionLevel))
        {
            await inputStream.CopyToAsync(zstd, StreamConstants.CopyBufferSize, cancellationToken);
        }

        output.Position = 0;
        return output;
    }

    /// <summary>
    /// Wraps the compressed input stream in a zstd decompression stream that decompresses lazily as
    /// it is read. A zstd frame does not depend on the level it was written with, so this reads a
    /// frame written at any level.
    /// </summary>
    /// <param name="inputStream">The compressed data to read from.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A stream that yields the decompressed data as it is read.</returns>
    public Task<Stream> DecompressAsync(
        Stream inputStream,
        CancellationToken cancellationToken = default
    )
    {
        return Task.FromResult<Stream>(new DecompressionStream(inputStream));
    }
}
