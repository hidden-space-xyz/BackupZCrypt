using System.IO.Enumeration;
using System.Security.Cryptography;

using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Infrastructure.FileSystem;

/// <summary>
/// File-system implementation of <see cref="IFileOperationsService"/> backed by
/// <see cref="System.IO"/>. Stream factory methods open files asynchronously with
/// sequential-scan hints.
/// </summary>
/// <param name="timeProvider">
/// An optional clock the waits between the attempts of a rename are measured with; defaults to the
/// system one.
/// </param>
internal sealed class FileOperationsService(TimeProvider? timeProvider = null) : IFileOperationsService
{
    /// <summary>
    /// The number of times the rename that publishes a file is attempted while another program holds it.
    /// </summary>
    private const int MaximumRenameAttempts = 5;

    /// <summary>
    /// The wait after the first failed rename. Each later wait is twice as long as the one before, so
    /// the attempts span a second and a half in total.
    /// </summary>
    private static readonly TimeSpan FirstRenameDelay = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// The permission bits that let only the owner of a directory open it.
    /// </summary>
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    /// <summary>
    /// The permission bits that give access to an account other than the owner.
    /// </summary>
    private const UnixFileMode AnyOtherUser =
        UnixFileMode.GroupRead
        | UnixFileMode.GroupWrite
        | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead
        | UnixFileMode.OtherWrite
        | UnixFileMode.OtherExecute;

    /// <summary>
    /// Enumerates files recursively under <paramref name="directoryPath"/>, skipping inaccessible
    /// entries. Reparse points of every kind (symbolic links, junctions, and others) are neither
    /// descended into nor returned, so traversal cannot cycle, descend outside the source tree, or copy
    /// the contents of a file reached through a link.
    /// </summary>
    /// <param name="directoryPath">The root directory to enumerate.</param>
    /// <param name="cancellationToken">A token to cancel the enumeration.</param>
    /// <returns>The full paths of the files.</returns>
    public async Task<string[]> GetFilesAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        return await Task.Run(
            () =>
            {
                var enumerable = new FileSystemEnumerable<string>(
                    directoryPath,
                    static (ref entry) => entry.ToFullPath(),
                    new EnumerationOptions
                    {
                        RecurseSubdirectories = true,
                        IgnoreInaccessible = true,
                        AttributesToSkip = FileAttributes.None,
                    }
                )
                {
                    ShouldIncludePredicate = static (ref entry) =>
                        !entry.IsDirectory && !entry.Attributes.HasFlag(FileAttributes.ReparsePoint),
                    ShouldRecursePredicate = static (ref entry) =>
                        !entry.Attributes.HasFlag(FileAttributes.ReparsePoint),
                };

                return enumerable.ToArray();
            },
            cancellationToken
        );
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> GetDirectoryEntryNames(string directoryPath)
    {
        return
        [
            .. new FileSystemEnumerable<string>(
                directoryPath,
                static (ref entry) => entry.FileName.ToString(),
                new EnumerationOptions
                {
                    RecurseSubdirectories = false,
                    IgnoreInaccessible = false,
                    AttributesToSkip = FileAttributes.None,
                }
            ),
        ];
    }

    /// <inheritdoc/>
    public bool DirectoryExists(string directoryPath)
    {
        return Directory.Exists(directoryPath);
    }

    /// <inheritdoc/>
    public bool FileExists(string filePath)
    {
        return File.Exists(filePath);
    }

    /// <inheritdoc/>
    public bool IsReparsePoint(string path)
    {
        return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
    }

    /// <inheritdoc/>
    public bool IsOpenToOtherUsers(string directoryPath)
    {
        return !OperatingSystem.IsWindows()
            && (File.GetUnixFileMode(directoryPath) & AnyOtherUser) is not UnixFileMode.None;
    }

    /// <summary>
    /// Creates the specified directory (and any missing parents) on a background thread.
    /// </summary>
    /// <param name="directoryPath">The directory path to create.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task that completes when the directory has been created.</returns>
    public async Task CreateDirectoryAsync(
        string directoryPath,
        CancellationToken cancellationToken = default
    )
    {
        _ = await Task.Run(() => Directory.CreateDirectory(directoryPath), cancellationToken);
    }

    /// <summary>
    /// Creates the specified directory (and any missing parents) on a background thread so that only its
    /// owner can open the ones it creates.
    /// </summary>
    /// <param name="directoryPath">The directory path to create.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task that completes when the directory has been created.</returns>
    public async Task CreatePrivateDirectoryAsync(
        string directoryPath,
        CancellationToken cancellationToken = default
    )
    {
        await Task.Run(() => CreatePrivateDirectory(directoryPath), cancellationToken);
    }

    /// <summary>
    /// Creates a directory and its missing parents, outermost first, each with owner-only permissions
    /// outside Windows.
    /// </summary>
    /// <remarks>
    /// The missing parents are created one by one because
    /// <see cref="Directory.CreateDirectory(string, UnixFileMode)"/> gives the mode only to the last
    /// directory and the default one to the parents it creates.
    /// </remarks>
    /// <param name="directoryPath">The directory path to create.</param>
    private static void CreatePrivateDirectory(string directoryPath)
    {
        if (OperatingSystem.IsWindows())
        {
            _ = Directory.CreateDirectory(directoryPath);
            return;
        }

        var missing = new Stack<string>();

        for (
            var current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directoryPath));
            !string.IsNullOrEmpty(current) && !Directory.Exists(current);
            current = Path.GetDirectoryName(current)
        )
        {
            missing.Push(current);
        }

        while (missing.TryPop(out var directory))
        {
            _ = Directory.CreateDirectory(directory, OwnerOnly);
        }
    }

    /// <inheritdoc/>
    public void DeleteEmptyDirectory(string directoryPath)
    {
        Directory.Delete(directoryPath, recursive: false);
    }

    /// <inheritdoc/>
    public void DeleteFile(string filePath)
    {
        File.Delete(filePath);
    }

    /// <inheritdoc/>
    public void MoveFile(string sourcePath, string destinationPath)
    {
        File.Move(sourcePath, destinationPath, overwrite: true);
    }

    /// <summary>
    /// Returns the size, in bytes, of the specified file.
    /// </summary>
    /// <param name="filePath">The path of the file to measure.</param>
    /// <returns>The file length in bytes.</returns>
    public long GetFileSize(string filePath)
    {
        return new FileInfo(filePath).Length;
    }

    /// <summary>
    /// Opens a file for asynchronous, sequential read access, sharing it with programs that keep it
    /// open for writing or deletion, as log writers and databases do.
    /// </summary>
    /// <param name="filePath">The path of the file to open.</param>
    /// <param name="bufferSize">The stream buffer size in bytes.</param>
    /// <returns>A readable stream over the file.</returns>
    public Stream OpenReadStream(string filePath, int bufferSize)
    {
        return new FileStream(
            filePath,
            new FileStreamOptions
            {
                Access = FileAccess.Read,
                Mode = FileMode.Open,
                Share = FileShare.ReadWrite | FileShare.Delete,
                Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
                BufferSize = bufferSize,
            }
        );
    }

    /// <summary>
    /// Opens a file for asynchronous reads at any offset, sharing it with programs that read, write,
    /// rename, or delete it, so a backup that is pruned while it is restored keeps reading the packs
    /// it has open.
    /// </summary>
    /// <param name="filePath">The path of the file to open.</param>
    /// <returns>The open file, which the caller owns and must dispose of.</returns>
    public IRandomAccessFile OpenRandomAccess(string filePath)
    {
        var handle = File.OpenHandle(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            FileOptions.Asynchronous | FileOptions.RandomAccess
        );

        try
        {
            return new RandomAccessFile(handle);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Creates a new file and opens it for asynchronous, sequential write access. Existing entries
    /// are never followed or truncated, which lets callers publish through an atomic rename without
    /// exposing an overwrite-through-symlink window.
    /// </summary>
    /// <remarks>
    /// The stream has no buffer of its own: it would keep a copy of a restored file's plaintext that
    /// nobody wipes, and writers hand over whole blocks anyway.
    /// </remarks>
    /// <param name="filePath">The path of the file to create.</param>
    /// <param name="unixMode">
    /// The Unix permission bits the file is created with, less the ones the process masks, or
    /// <see langword="null"/> for the default ones. Ignored on Windows.
    /// </param>
    /// <returns>A writable stream over the file.</returns>
    private static FileStream CreateNewWriteStream(string filePath, int? unixMode)
    {
        var options = new FileStreamOptions()
        {
            Access = FileAccess.Write,
            Mode = FileMode.CreateNew,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
            BufferSize = 0,
        };

        if (!OperatingSystem.IsWindows() && unixMode is { } mode)
        {
            options.UnixCreateMode = (UnixFileMode)mode & (UnixFileMode)0x1FF;
        }

        return new FileStream(filePath, options);
    }

    /// <summary>
    /// Writes a complete file through a create-new, randomly named sibling and atomically replaces
    /// the target only after the stream has closed successfully.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The temporary file is flushed to the storage device before it is renamed, unless the caller asks
    /// for that only when a file is replaced and there is none. Without the flush, a crash or power
    /// loss could persist the rename ahead of the data, leaving the target empty or garbled instead of
    /// holding either its old or its new contents.
    /// </para>
    /// <para>
    /// On Windows the rename fails while another program, such as an antivirus or a synchronization
    /// client, holds either file open, so it is attempted a few times before the write fails.
    /// </para>
    /// </remarks>
    /// <param name="finalPath">The final path to publish.</param>
    /// <param name="writer">The callback that writes the complete temporary file.</param>
    /// <param name="durability">Whether the file is flushed to the storage device before the rename.</param>
    /// <param name="unixMode">
    /// The Unix permission bits the temporary file is created with, or <see langword="null"/> for the
    /// default ones.
    /// </param>
    /// <param name="cancellationToken">A token to cancel the operation before publication.</param>
    /// <returns>A task that completes after the temporary file has been renamed into place.</returns>
    /// <exception cref="ArgumentException"><paramref name="finalPath"/> is empty or white space.</exception>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="finalPath"/> or <paramref name="writer"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException"><paramref name="finalPath"/> has no directory.</exception>
    public async Task WriteFileAtomicallyAsync(
        string finalPath,
        Func<Stream, CancellationToken, Task> writer,
        WriteDurability durability,
        int? unixMode = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(finalPath);
        ArgumentNullException.ThrowIfNull(writer);

        var directory = Path.GetDirectoryName(finalPath);
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new InvalidOperationException($"File path '{finalPath}' has no directory.");
        }

        var tempPath = Path.Join(directory, BackupLayout.NewTemporaryFileName());

        try
        {
            await using (var stream = CreateNewWriteStream(tempPath, unixMode))
            {
                await writer(stream, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);

                if (MustReachTheDevice(finalPath, durability))
                {
                    stream.Flush(flushToDisk: true);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            ClearReadOnlyAttribute(finalPath);
            await this.RenameIntoPlaceAsync(tempPath, finalPath, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            _ = TryDeleteTemporaryFile(tempPath);
            throw;
        }
    }

    /// <summary>
    /// Determines whether a file has to be on the storage device before it is renamed into place.
    /// </summary>
    /// <remarks>
    /// Nothing the application can observe tells whether a file was flushed, so the decision is exposed
    /// to the test assembly.
    /// </remarks>
    /// <param name="finalPath">The path the file is published at.</param>
    /// <param name="durability">The durability the caller asked for.</param>
    /// <returns><see langword="true"/> if the file must be flushed to the device first.</returns>
    internal static bool MustReachTheDevice(string finalPath, WriteDurability durability)
    {
        return durability is not WriteDurability.WhenReplacing || File.Exists(finalPath);
    }

    /// <summary>
    /// Renames a complete temporary file to its final path, trying again after a wait while another
    /// program holds either file on Windows.
    /// </summary>
    /// <param name="tempPath">The complete temporary file.</param>
    /// <param name="finalPath">The path the file is published at.</param>
    /// <param name="cancellationToken">A token to stop trying.</param>
    /// <returns>A task that completes once the file has been renamed.</returns>
    /// <exception cref="IOException">The rename failed, or a file was still held at the last attempt.</exception>
    /// <exception cref="UnauthorizedAccessException">
    /// Access was denied, or the target was still held, at the last attempt.
    /// </exception>
    private async Task RenameIntoPlaceAsync(string tempPath, string finalPath, CancellationToken cancellationToken)
    {
        var delay = FirstRenameDelay;

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(tempPath, finalPath, overwrite: true);
                return;
            }
            catch (Exception exception)
                when (attempt < MaximumRenameAttempts && OperatingSystem.IsWindows() && MayBeHeld(exception))
            {
                await Task.Delay(delay, timeProvider ?? TimeProvider.System, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                delay *= 2;
            }
        }
    }

    /// <summary>
    /// Determines whether a rename failed the way it does on Windows while another program holds one of
    /// the files. A target held open is reported as a denied access, whatever it is shared for.
    /// </summary>
    /// <param name="exception">The exception the rename failed with.</param>
    /// <returns><see langword="true"/> if the rename may succeed once the file is let go.</returns>
    private static bool MayBeHeld(Exception exception)
    {
        return exception is UnauthorizedAccessException || FileSharing.IsViolation(exception);
    }

    /// <summary>
    /// Deletes the temporary file a failed write left behind, even if the writer had already made it
    /// read-only, without letting a failure to delete it replace the exception that failed the write.
    /// </summary>
    /// <param name="tempPath">The temporary file to delete.</param>
    /// <returns><see langword="true"/> if the file is gone; otherwise, <see langword="false"/>.</returns>
    private static bool TryDeleteTemporaryFile(string tempPath)
    {
        try
        {
            ClearReadOnlyAttribute(tempPath);
            File.Delete(tempPath);
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return false;
        }
    }

    /// <summary>
    /// Reads a complete file into memory while enforcing a limit against the same opened stream, so
    /// a size-check/read race cannot trigger an unbounded allocation. A file another program has open for
    /// writing is refused, since it could change halfway through; one it only reads or renames is not.
    /// </summary>
    /// <param name="filePath">The path of the file to read.</param>
    /// <param name="maximumBytes">The greatest file length the caller accepts.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The complete file contents.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maximumBytes"/> is negative.</exception>
    /// <exception cref="InvalidDataException">
    /// The file is longer than <paramref name="maximumBytes"/>, or it grew while it was being read.
    /// </exception>
    public async Task<byte[]> ReadAllBytesBoundedAsync(
        string filePath,
        int maximumBytes,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maximumBytes);

        await using var stream = new FileStream(
            filePath,
            new FileStreamOptions
            {
                Access = FileAccess.Read,
                Mode = FileMode.Open,
                Share = FileShare.Read | FileShare.Delete,
                Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
                BufferSize = StreamConstants.CopyBufferSize,
            }
        );

        if (stream.Length > maximumBytes)
        {
            throw new InvalidDataException("File exceeds the permitted in-memory size.");
        }

        var bytes = new byte[(int)stream.Length];
        var extraByte = new byte[1];
        var totalRead = 0;

        try
        {
            while (totalRead < bytes.Length)
            {
                var read = await stream
                    .ReadAsync(bytes.AsMemory(totalRead), cancellationToken)
                    .ConfigureAwait(false);

                if (read is 0)
                {
                    break;
                }

                totalRead += read;
            }

            if (
                await stream
                    .ReadAsync(extraByte.AsMemory(), cancellationToken)
                    .ConfigureAwait(false)
                is not 0
            )
            {
                throw new InvalidDataException("File changed while it was being read.");
            }

            if (totalRead == bytes.Length)
            {
                return bytes;
            }

            var result = bytes[..totalRead];
            CryptographicOperations.ZeroMemory(bytes);
            return result;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(bytes);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(extraByte);
        }
    }

    /// <summary>
    /// Clears the read-only attribute of an existing file on Windows, where it would otherwise stop
    /// the file from being replaced, for example when a backup is restored again into the same folder,
    /// or deleted.
    /// </summary>
    /// <param name="filePath">The file about to be replaced or deleted.</param>
    private static void ClearReadOnlyAttribute(string filePath)
    {
        if (OperatingSystem.IsWindows())
        {
            ClearReadOnlyFlag(filePath);
        }
    }

    /// <summary>
    /// Clears the read-only flag of a file if it exists and carries one.
    /// </summary>
    /// <remarks>
    /// The flag is a portable file attribute, so the check is exposed to the test assembly and
    /// verified on every platform even though only Windows needs it before a file is replaced.
    /// </remarks>
    /// <param name="filePath">The file whose read-only flag is cleared.</param>
    internal static void ClearReadOnlyFlag(string filePath)
    {
        if (!File.Exists(filePath))
        {
            return;
        }

        var attributes = File.GetAttributes(filePath);
        if (attributes.HasFlag(FileAttributes.ReadOnly))
        {
            File.SetAttributes(filePath, attributes & ~FileAttributes.ReadOnly);
        }
    }
}
