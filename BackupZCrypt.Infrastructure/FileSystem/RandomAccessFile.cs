using BackupZCrypt.Application.FileSystem;

using Microsoft.Win32.SafeHandles;

namespace BackupZCrypt.Infrastructure.FileSystem;

/// <summary>
/// A file opened for asynchronous reads at any offset through <see cref="RandomAccess"/>, which
/// carries the offset with every read and so lets concurrent reads share the handle.
/// </summary>
/// <param name="handle">The open handle, owned and closed by this instance.</param>
internal sealed class RandomAccessFile(SafeFileHandle handle) : IRandomAccessFile
{
    /// <inheritdoc/>
    public long Length { get; } = RandomAccess.GetLength(handle);

    /// <inheritdoc/>
    public ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        return RandomAccess.ReadAsync(handle, buffer, offset, cancellationToken);
    }

    /// <summary>
    /// Closes the handle.
    /// </summary>
    public void Dispose()
    {
        handle.Dispose();
    }
}
