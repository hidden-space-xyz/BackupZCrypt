using System.Collections.Concurrent;

using BackupZCrypt.Application.FileSystem;

namespace BackupZCrypt.TestUtilities.Fakes;

/// <summary>
/// A read-only random-access file over a block of memory, which records its reads and when it is disposed.
/// </summary>
/// <param name="content">The file's content.</param>
/// <param name="fault">
/// Given the offset and length of each read, returns the exception it fails with, or <see langword="null"/>
/// to let it through.
/// </param>
public sealed class MemoryRandomAccessFile(ReadOnlyMemory<byte> content, Func<long, int, Exception?>? fault = null)
    : IRandomAccessFile
{
    private readonly ConcurrentQueue<(long Offset, int Length)> reads = new();

    /// <inheritdoc />
    public long Length => content.Length;

    /// <summary>
    /// Gets the offset and length of every read asked for so far, failed ones included.
    /// </summary>
    public IReadOnlyList<(long Offset, int Length)> Reads => [.. this.reads];

    /// <summary>
    /// Gets a value indicating whether the file has been disposed.
    /// </summary>
    public bool IsDisposed { get; private set; }

    /// <inheritdoc />
    public ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(this.IsDisposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        cancellationToken.ThrowIfCancellationRequested();
        this.reads.Enqueue((offset, buffer.Length));

        if (fault?.Invoke(offset, buffer.Length) is { } exception)
        {
            throw exception;
        }

        if (offset >= content.Length)
        {
            return ValueTask.FromResult(0);
        }

        var count = (int)Math.Min(buffer.Length, content.Length - offset);
        content.Slice((int)offset, count).CopyTo(buffer);
        return ValueTask.FromResult(count);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        this.IsDisposed = true;
    }
}
