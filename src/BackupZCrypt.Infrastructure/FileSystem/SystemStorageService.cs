using BackupZCrypt.Application.FileSystem;

namespace BackupZCrypt.Infrastructure.FileSystem;

/// <summary>
/// Queries the local file system for drive/volume information used to validate backup
/// destinations. Every query that reads the drive swallows any exception other than
/// <see cref="OutOfMemoryException"/> and returns a sentinel value so callers can treat an unavailable
/// or invalid path as a non-fatal condition.
/// </summary>
internal sealed class SystemStorageService : ISystemStorageService
{
    /// <summary>
    /// The start of a Windows path that names no drive letter: a network share or a device path.
    /// </summary>
    private const string SharePrefix = @"\\";

    /// <summary>
    /// Returns the path that identifies the volume holding the supplied path: its root on Windows (for
    /// example, <c>C:\</c> or <c>\\server\share</c>), and elsewhere the nearest existing folder.
    /// </summary>
    /// <param name="fullPath">The path whose volume is requested.</param>
    /// <returns>The path that identifies the volume, or <see langword="null"/> or empty if it cannot be determined.</returns>
    public string? GetPathRoot(string fullPath)
    {
        return OperatingSystem.IsWindows() ? Path.GetPathRoot(fullPath) : FindNearestFolder(fullPath);
    }

    /// <summary>
    /// Returns the number of bytes available on the drive identified by <paramref name="rootPath"/>.
    /// </summary>
    /// <param name="rootPath">The drive root to inspect.</param>
    /// <returns>The available free space in bytes, or <c>-1</c> if the drive is not ready or cannot be read.</returns>
    public long GetAvailableFreeSpace(string rootPath)
    {
        try
        {
            var driveInfo = new DriveInfo(rootPath);
            return driveInfo.IsReady ? driveInfo.AvailableFreeSpace : -1;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return -1;
        }
    }

    /// <summary>
    /// Determines whether the drive identified by <paramref name="rootPath"/> is mounted and ready for access.
    /// </summary>
    /// <remarks>
    /// <see cref="DriveInfo"/> only takes drive letters on Windows, so a network share is ready when it can
    /// be reached, even if the user may only open a folder inside it.
    /// </remarks>
    /// <param name="rootPath">The drive root to check.</param>
    /// <returns><see langword="true"/> if the drive is ready; otherwise <see langword="false"/>.</returns>
    public bool IsDriveReady(string rootPath)
    {
        try
        {
            return OperatingSystem.IsWindows() && rootPath.StartsWith(SharePrefix, StringComparison.Ordinal)
                ? File.GetAttributes(rootPath).HasFlag(FileAttributes.Directory)
                : new DriveInfo(rootPath).IsReady;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return false;
        }
    }

    /// <summary>
    /// Returns the file system name of the drive identified by <paramref name="rootPath"/>.
    /// </summary>
    /// <param name="rootPath">The drive root to inspect.</param>
    /// <returns>The file system name, or <see langword="null"/> if the drive is not ready or cannot be read.</returns>
    public string? GetDriveFormat(string rootPath)
    {
        try
        {
            var driveInfo = new DriveInfo(rootPath);
            return driveInfo.IsReady ? driveInfo.DriveFormat : null;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>
    /// Finds the nearest existing folder at or above a path. The system reports the free space and format of
    /// the volume that holds any folder it is asked about, following links, so the folder stands for its
    /// volume without looking its mount point up.
    /// </summary>
    /// <param name="fullPath">The path to start from.</param>
    /// <returns>The folder, or the root of the path when none exists or the path is relative.</returns>
    internal static string? FindNearestFolder(string fullPath)
    {
        if (Path.IsPathFullyQualified(fullPath))
        {
            for (var folder = fullPath; !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
            {
                if (Directory.Exists(folder))
                {
                    return folder;
                }
            }
        }

        return Path.GetPathRoot(fullPath);
    }
}
