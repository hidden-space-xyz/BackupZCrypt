namespace BackupZCrypt.Application.FileSystem;

/// <summary>
/// Shared atomic byte-array writes plus best-effort housekeeping probes.
/// </summary>
/// <remarks>
/// Removing a temporary file and pruning an orphaned pack are housekeeping: the archive is already
/// consistent without them, so a locked or vanished file has to leave a harmless leftover rather than
/// fail a backup the user cannot cheaply retry. Centralizing the swallow here keeps that decision in
/// one reviewable place instead of scattering bare <see langword="catch"/> blocks through the engine,
/// and keeps <see cref="OutOfMemoryException"/> propagating, which no caller can meaningfully continue
/// past.
/// </remarks>
internal static class FileOperationsServiceExtensions
{
    /// <summary>
    /// Atomically writes a block of bytes to a file without following an existing temporary entry, and
    /// always flushes it to the storage device first, as the packs and the manifest of a backup need.
    /// </summary>
    /// <param name="fileOperationsService">The service that performs the file operations.</param>
    /// <param name="finalPath">The path the completed file is published at.</param>
    /// <param name="bytes">The bytes to write, which must not change until the returned task completes.</param>
    /// <param name="cancellationToken">A token to cancel the write before it is published.</param>
    /// <returns>A task that completes after the bytes have been renamed into place.</returns>
    public static Task WriteAllBytesAtomicallyAsync(
        this IFileOperationsService fileOperationsService,
        string finalPath,
        ReadOnlyMemory<byte> bytes,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(fileOperationsService);

        return fileOperationsService.WriteFileAtomicallyAsync(
            finalPath,
            (stream, token) => stream.WriteAsync(bytes, token).AsTask(),
            WriteDurability.Always,
            cancellationToken: cancellationToken
        );
    }

    /// <summary>
    /// Deletes a file, reporting failure instead of throwing.
    /// </summary>
    /// <param name="fileOperationsService">The service that performs the deletion.</param>
    /// <param name="filePath">The full path of the file to delete.</param>
    /// <returns><see langword="true"/> if the file was deleted; otherwise <see langword="false"/>.</returns>
    public static bool TryDeleteFile(
        this IFileOperationsService fileOperationsService,
        string filePath
    )
    {
        ArgumentNullException.ThrowIfNull(fileOperationsService);

        try
        {
            fileOperationsService.DeleteFile(filePath);
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return false;
        }
    }
}
