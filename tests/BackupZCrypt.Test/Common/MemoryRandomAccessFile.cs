using BackupZCrypt.Application.FileSystem;

namespace BackupZCrypt.Test.Common;

/// <summary>
/// A random-access file over bytes in memory, standing in for a pack file a test controls: it can
/// announce a length other than the bytes it serves, and it records its reads and its disposal.
/// </summary>
/// <param name="content">The bytes the file serves.</param>
/// <param name="length">The length the file announces, or <see langword="null"/> for the length of <paramref name="content"/>.</param>
internal sealed class MemoryRandomAccessFile(byte[] content, long? length = null) : IRandomAccessFile
{
    /// <summary>
    /// The number of reads served so far.
    /// </summary>
    private int reads;

    /// <inheritdoc/>
    public long Length { get; } = length ?? content.Length;

    /// <summary>
    /// Gets the number of reads served so far.
    /// </summary>
    public int Reads => Volatile.Read(ref this.reads);

    /// <summary>
    /// Gets a value indicating whether the file has been disposed of.
    /// </summary>
    public bool IsDisposed { get; private set; }

    /// <inheritdoc/>
    public ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(this.IsDisposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        _ = Interlocked.Increment(ref this.reads);

        var count = (int)Math.Clamp(content.Length - offset, 0, buffer.Length);
        content.AsSpan((int)Math.Min(offset, content.Length), count).CopyTo(buffer.Span);

        return ValueTask.FromResult(count);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        this.IsDisposed = true;
    }
}
