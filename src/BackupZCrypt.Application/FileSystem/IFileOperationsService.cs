namespace BackupZCrypt.Application.FileSystem;

/// <summary>
/// Abstracts the file and folder I/O used by backup and restore operations so the lower layers do not
/// depend directly on platform I/O APIs. Walking a source tree, reading and applying file metadata,
/// and the backup lock live in <see cref="IDirectoryScanService"/>, <see cref="IFileMetadataService"/>,
/// and <see cref="IFileLockService"/>; path arithmetic is <see cref="Path"/>'s job and needs no
/// abstraction.
/// </summary>
public interface IFileOperationsService
{
    /// <summary>
    /// Recursively enumerates the files under a directory, skipping inaccessible entries and excluding
    /// all reparse points (symbolic links or junctions), so enumeration cannot cycle, escape the source
    /// tree, or copy a linked file target.
    /// </summary>
    /// <param name="directoryPath">The root directory to search.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The full paths of the files.</returns>
    public Task<string[]> GetFilesAsync(string directoryPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists the names of the files and folders directly inside a directory.
    /// </summary>
    /// <param name="directoryPath">The directory to list.</param>
    /// <returns>The names of its immediate entries.</returns>
    public IReadOnlyList<string> GetDirectoryEntryNames(string directoryPath);

    /// <summary>
    /// Determines whether the specified directory exists.
    /// </summary>
    /// <param name="directoryPath">The directory path to test.</param>
    /// <returns><see langword="true"/> if the directory exists; otherwise <see langword="false"/>.</returns>
    public bool DirectoryExists(string directoryPath);

    /// <summary>
    /// Determines whether the specified file exists.
    /// </summary>
    /// <param name="filePath">The file path to test.</param>
    /// <returns><see langword="true"/> if the file exists; otherwise <see langword="false"/>.</returns>
    public bool FileExists(string filePath);

    /// <summary>
    /// Determines whether an existing file-system entry is a symbolic link, junction, or other
    /// reparse point.
    /// </summary>
    /// <param name="path">The existing entry to inspect.</param>
    /// <returns><see langword="true"/> when the entry is a reparse point.</returns>
    public bool IsReparsePoint(string path);

    /// <summary>
    /// Determines whether the permissions of an existing directory give any access to an account other
    /// than its owner.
    /// </summary>
    /// <param name="directoryPath">The existing directory to inspect; a link is followed.</param>
    /// <returns>
    /// <see langword="true"/> when the group or other accounts have any permission on the directory.
    /// Always <see langword="false"/> on Windows, which has no Unix permission bits.
    /// </returns>
    public bool IsOpenToOtherUsers(string directoryPath);

    /// <summary>
    /// Creates the specified directory, including any missing parent directories.
    /// </summary>
    /// <param name="directoryPath">The directory path to create.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task that completes when the directory has been created.</returns>
    public Task CreateDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates the specified directory, including any missing parent directories, so that only its owner
    /// can open the ones it creates. A directory that already exists keeps its permissions.
    /// </summary>
    /// <remarks>
    /// On Windows, which has no Unix permission bits, a new directory inherits the access of its parent,
    /// as with <see cref="CreateDirectoryAsync"/>.
    /// </remarks>
    /// <param name="directoryPath">The directory path to create.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task that completes when the directory has been created.</returns>
    public Task CreatePrivateDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a directory only if it is empty.
    /// </summary>
    /// <param name="directoryPath">The directory to remove.</param>
    /// <exception cref="IOException">The directory is not empty.</exception>
    public void DeleteEmptyDirectory(string directoryPath);

    /// <summary>
    /// Deletes the specified file.
    /// </summary>
    /// <param name="filePath">The path of the file to delete.</param>
    public void DeleteFile(string filePath);

    /// <summary>
    /// Renames a file, replacing an existing file at the destination.
    /// </summary>
    /// <param name="sourcePath">The file to rename.</param>
    /// <param name="destinationPath">The new path of the file.</param>
    public void MoveFile(string sourcePath, string destinationPath);

    /// <summary>
    /// Gets the size, in bytes, of the specified file.
    /// </summary>
    /// <param name="filePath">The path of the file to measure.</param>
    /// <returns>The file size in bytes.</returns>
    public long GetFileSize(string filePath);

    /// <summary>
    /// Opens a file for reading while other programs may keep it open, including for writing, as
    /// log files and databases usually are.
    /// </summary>
    /// <param name="filePath">The path of the file to open.</param>
    /// <param name="bufferSize">
    /// The buffer size, in bytes, to use for the stream, or zero to read straight into the caller's
    /// buffers.
    /// </param>
    /// <returns>A readable stream over the file.</returns>
    public Stream OpenReadStream(string filePath, int bufferSize);

    /// <summary>
    /// Opens a file for reading at any offset, sharing it with programs that read, write, rename, or
    /// delete it, so one handle serves every read of the file for as long as it stays open.
    /// </summary>
    /// <param name="filePath">The path of the file to open.</param>
    /// <returns>The open file, which the caller owns and must dispose of.</returns>
    public IRandomAccessFile OpenRandomAccess(string filePath);

    /// <summary>
    /// Writes a complete file through a randomly named sibling and atomically replaces the target
    /// only after the write succeeds.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The sibling is named by <see cref="Domain.Archive.BackupLayout.NewTemporaryFileName"/>, so when a
    /// run is interrupted before the rename, cleanup and the check that a folder holds only a backup both
    /// recognize the leftover as this program's own.
    /// </para>
    /// <para>
    /// The stream is not buffered, so no copy of what is written is left in memory nobody wipes. Every
    /// write reaches the file on its own, so a writer must hand over whole blocks, not small pieces.
    /// </para>
    /// </remarks>
    /// <param name="finalPath">The final path to publish.</param>
    /// <param name="writer">The callback that writes the complete temporary file.</param>
    /// <param name="durability">Whether the file is flushed to the storage device before the rename.</param>
    /// <param name="unixMode">
    /// The Unix permission bits the sibling is created with, so the file is never more open than they
    /// allow, not even while it is written, or <see langword="null"/> for the default ones. Ignored on
    /// Windows.
    /// </param>
    /// <param name="cancellationToken">A token to cancel the operation before publication.</param>
    /// <returns>A task that completes after the temporary file has been renamed into place.</returns>
    /// <exception cref="DirectoryNotFoundException">The directory of <paramref name="finalPath"/> does not exist.</exception>
    public Task WriteFileAtomicallyAsync(
        string finalPath,
        Func<Stream, CancellationToken, Task> writer,
        WriteDurability durability,
        int? unixMode = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Reads a complete file into memory while enforcing an allocation limit on the opened stream.
    /// </summary>
    /// <param name="filePath">The path of the file to read.</param>
    /// <param name="maximumBytes">The greatest file length the caller accepts.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The complete file contents.</returns>
    /// <exception cref="InvalidDataException">
    /// The file is longer than <paramref name="maximumBytes"/> or grows while it is read.
    /// </exception>
    public Task<byte[]> ReadAllBytesBoundedAsync(
        string filePath,
        int maximumBytes,
        CancellationToken cancellationToken = default
    );
}
