namespace BackupZCrypt.Application.FileSystem;

/// <summary>
/// A file opened for reading at any offset, so many reads of one file share a single open handle
/// instead of each opening, measuring, and closing the file again.
/// </summary>
/// <remarks>
/// Reads carry their own offset, so concurrent reads of the same file do not interfere with each
/// other.
/// </remarks>
public interface IRandomAccessFile : IDisposable
{
    /// <summary>
    /// Gets the length of the file in bytes when it was opened.
    /// </summary>
    public long Length { get; }

    /// <summary>
    /// Reads bytes from the file at the given offset into a buffer.
    /// </summary>
    /// <param name="offset">The position in the file the read starts at.</param>
    /// <param name="buffer">The buffer the bytes are read into.</param>
    /// <param name="cancellationToken">A token to cancel the read.</param>
    /// <returns>The number of bytes read, which is zero at the end of the file and may be fewer than requested.</returns>
    public ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken cancellationToken);
}
