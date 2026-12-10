using BackupZCrypt.Application.FileSystem;

namespace BackupZCrypt.TestUtilities.Fakes;

/// <summary>
/// A read-only random-access file over a block of memory, which records when it is disposed.
/// </summary>
/// <param name="content">The file's content.</param>
public sealed class MemoryRandomAccessFile(ReadOnlyMemory<byte> content) : IRandomAccessFile
{
    private int readCount;

    /// <inheritdoc />
    public long Length => content.Length;

    /// <summary>
    /// Gets a value indicating whether the file has been disposed.
    /// </summary>
    public bool IsDisposed { get; private set; }

    /// <summary>
    /// Gets how many reads were made.
    /// </summary>
    public int ReadCount => Volatile.Read(ref this.readCount);

    /// <inheritdoc />
    public ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(this.IsDisposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        cancellationToken.ThrowIfCancellationRequested();

        _ = Interlocked.Increment(ref this.readCount);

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
