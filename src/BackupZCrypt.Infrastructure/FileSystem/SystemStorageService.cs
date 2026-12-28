using System.Runtime.InteropServices;
using System.Runtime.Versioning;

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
    /// The start of a Windows path the system takes as it is, whatever its length.
    /// </summary>
    private const string ExtendedPrefix = @"\\?\";

    /// <summary>
    /// The start of a Windows path that names a device.
    /// </summary>
    private const string DevicePrefix = @"\\.\";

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
    /// Returns the number of bytes available on the volume that holds the nearest existing folder at or
    /// above <paramref name="fullPath"/>.
    /// </summary>
    /// <remarks>
    /// <see cref="DriveInfo"/> only takes drive letters on Windows and reports the drive itself, so there the
    /// system is asked about the folder, which also covers network shares, device paths, links to another
    /// drive or share, and volumes mounted in a folder.
    /// </remarks>
    /// <param name="fullPath">The path to inspect, which need not exist.</param>
    /// <returns>The available free space in bytes, or <c>-1</c> if it cannot be read.</returns>
    public long GetAvailableFreeSpace(string fullPath)
    {
        try
        {
            var folder = FindNearestFolder(fullPath);
            if (string.IsNullOrEmpty(folder))
            {
                return -1;
            }

            if (OperatingSystem.IsWindows())
            {
                return GetDiskFreeSpaceEx(ToExtendedFolderPath(folder), out var available, 0, 0) ? available : -1;
            }

            var driveInfo = new DriveInfo(folder);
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

    /// <summary>
    /// Writes the path of a folder the way the free space query needs it: with a trailing separator, which a
    /// network share requires, and in the extended form, which has no length limit.
    /// </summary>
    /// <param name="folder">The absolute path of the folder.</param>
    /// <returns>The path to query.</returns>
    [SupportedOSPlatform("windows")]
    private static string ToExtendedFolderPath(string folder)
    {
        var path = Path.GetFullPath(folder);
        if (!Path.EndsInDirectorySeparator(path))
        {
            path += Path.DirectorySeparatorChar;
        }

        if (!path.StartsWith(SharePrefix, StringComparison.Ordinal))
        {
            return ExtendedPrefix + path;
        }

        return path.StartsWith(ExtendedPrefix, StringComparison.Ordinal) || path.StartsWith(DevicePrefix, StringComparison.Ordinal)
            ? path
            : ExtendedPrefix + @"UNC\" + path[SharePrefix.Length..];
    }

    /// <summary>
    /// Reads the free space of the volume that holds a folder, following links and mount points.
    /// </summary>
    /// <param name="directoryName">The folder, with a trailing separator.</param>
    /// <param name="freeBytesAvailable">Receives the number of bytes the current user may still write.</param>
    /// <param name="totalNumberOfBytes">Zero, as the size of the volume is not requested.</param>
    /// <param name="totalNumberOfFreeBytes">Zero, as the free space of all users is not requested.</param>
    /// <returns><see langword="true"/> if the free space was read; otherwise <see langword="false"/>.</returns>
    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceEx(
        string directoryName,
        out long freeBytesAvailable,
        nint totalNumberOfBytes,
        nint totalNumberOfFreeBytes
    );
}
