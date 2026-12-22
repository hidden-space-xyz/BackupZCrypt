using BackupZCrypt.Application.FileSystem;

namespace BackupZCrypt.Infrastructure.FileSystem;

/// <summary>
/// File-system implementation of <see cref="IFileLockService"/>, holding the lock as an open file
/// that no other process may share.
/// </summary>
internal sealed class FileLockService : IFileLockService
{
    /// <summary>
    /// Opens the lock file with no sharing at all and marks it for deletion once the handle closes,
    /// which the operating system also does when the process dies, so a crash never leaves a lock
    /// that blocks the backup forever.
    /// </summary>
    /// <remarks>
    /// A link at the lock file's path is refused before anything is opened. Opening it would hold the
    /// file it points at instead, and on Windows deleting on close removes that file, not the link.
    /// </remarks>
    /// <param name="lockFilePath">The path of the lock file.</param>
    /// <returns>The open lock file, which releases the lock when disposed.</returns>
    /// <exception cref="IOException">Another process holds the lock.</exception>
    /// <exception cref="InvalidDataException">The path holds a symbolic link, junction, or other reparse point.</exception>
    public IDisposable AcquireExclusiveLock(string lockFilePath)
    {
        if (IsLink(lockFilePath))
        {
            throw new InvalidDataException("The lock file is a symbolic link or junction.");
        }

        return new FileStream(
            lockFilePath,
            new FileStreamOptions
            {
                Mode = FileMode.OpenOrCreate,
                Access = FileAccess.ReadWrite,
                Share = FileShare.None,
                Options = FileOptions.DeleteOnClose,
            }
        );
    }

    /// <summary>
    /// Probes the lock file with the most permissive sharing, so a sharing violation means another
    /// handle holds it exclusively. A missing file, a file left behind by a crash, or one the caller is
    /// denied access to is not treated as a held lock; any other I/O failure to open it is. A link is
    /// never a held lock, because the lock is never taken through one, so it is not opened either.
    /// </summary>
    /// <param name="lockFilePath">The path of the lock file.</param>
    /// <returns><see langword="true"/> when another process holds the lock.</returns>
    public bool IsLockHeld(string lockFilePath)
    {
        if (!File.Exists(lockFilePath))
        {
            return false;
        }

        try
        {
            if (IsLink(lockFilePath))
            {
                return false;
            }

            using FileStream probe = new(
                lockFilePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete
            );

            return false;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Determines whether a path holds a symbolic link, junction, or other reparse point, reading the
    /// entry itself rather than whatever it points at.
    /// </summary>
    /// <param name="path">The path to inspect.</param>
    /// <returns><see langword="true"/> when an entry exists at the path and is a reparse point.</returns>
    private static bool IsLink(string path)
    {
        try
        {
            return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }
}
