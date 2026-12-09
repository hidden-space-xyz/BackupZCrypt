using System.Buffers;

namespace BackupZCrypt.Application.Algorithms;

/// <summary>
/// Splits a source stream into variable-sized chunks for independent processing.
/// </summary>
public interface IChunkingStrategy
{
    /// <summary>
    /// Reads the source stream and yields its content as a sequence of chunks.
    /// </summary>
    /// <remarks>
    /// Each chunk is handed over in a buffer the consumer owns and must dispose of once it has been
    /// processed; disposing of it wipes it, and it is independent of the enumerator and of every other
    /// chunk, so it may be processed after the enumeration has moved on.
    /// </remarks>
    /// <param name="source">The stream to split into chunks.</param>
    /// <param name="cancellationToken">A token to cancel the chunking enumeration.</param>
    /// <returns>An asynchronous sequence of chunk buffers in stream order.</returns>
    public IAsyncEnumerable<IMemoryOwner<byte>> ChunkAsync(
        Stream source,
        CancellationToken cancellationToken = default
    );
}
