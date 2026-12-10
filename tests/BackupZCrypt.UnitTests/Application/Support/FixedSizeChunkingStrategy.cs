using System.Buffers;
using System.Runtime.CompilerServices;

using BackupZCrypt.Application.Algorithms;

namespace BackupZCrypt.UnitTests.Application.Support;

/// <summary>
/// Splits a stream into chunks of a fixed size, the last one shorter, so a test decides exactly where
/// chunk boundaries fall instead of depending on content-defined chunking.
/// </summary>
/// <param name="chunkSize">The size of every chunk but the last.</param>
internal sealed class FixedSizeChunkingStrategy(int chunkSize) : IChunkingStrategy
{
    private int chunksHandedOut;

    public Func<int, Exception?>? FailBeforeChunk { get; set; }

    public int ChunksHandedOut => Volatile.Read(ref this.chunksHandedOut);

    public async IAsyncEnumerable<IMemoryOwner<byte>> ChunkAsync(
        Stream source,
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(source);

        for (var index = 0; ; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (this.FailBeforeChunk?.Invoke(index) is { } failure)
            {
                throw failure;
            }

            var buffer = PooledBuffer.Rent(chunkSize);
            var read = 0;

            while (read < chunkSize)
            {
                var count = await source.ReadAsync(buffer.Memory[read..], cancellationToken);

                if (count is 0)
                {
                    break;
                }

                read += count;
            }

            if (read is 0)
            {
                buffer.Dispose();
                yield break;
            }

            buffer.Shrink(read);
            _ = Interlocked.Increment(ref this.chunksHandedOut);
            yield return buffer;
        }
    }
}
