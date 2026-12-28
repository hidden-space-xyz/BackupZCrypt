namespace BackupZCrypt.Application.FileSystem;

/// <summary>
/// Provides access to host storage information such as drive roots, free space, and readiness.
/// </summary>
public interface ISystemStorageService
{
    /// <summary>
    /// Returns the path that identifies the drive or volume holding the given full path: its drive or
    /// network share on Windows. Elsewhere every path has the same root whatever disk it is on, so it is
    /// the path itself or the nearest folder above it that exists.
    /// </summary>
    /// <param name="fullPath">The path whose drive or volume is requested.</param>
    /// <returns>The path to pass to the other members, or <see langword="null"/> or empty if it cannot be determined.</returns>
    public string? GetPathRoot(string fullPath);

    /// <summary>
    /// Gets the number of bytes available where the given path is written, which its root does not tell
    /// when a folder on the way links to another drive or share or mounts another volume. It looks for the
    /// nearest folder that exists, so check first that the root is ready.
    /// </summary>
    /// <param name="fullPath">The path to query, which need not exist.</param>
    /// <returns>The available free space in bytes, or <c>-1</c> if it cannot be read.</returns>
    public long GetAvailableFreeSpace(string fullPath);

    /// <summary>
    /// Determines whether the drive identified by the given root is present and ready for I/O.
    /// </summary>
    /// <param name="rootPath">The root (drive or volume) to check.</param>
    /// <returns><see langword="true"/> if the drive is ready; otherwise <see langword="false"/>.</returns>
    public bool IsDriveReady(string rootPath);

    /// <summary>
    /// Gets the name of the file system on the drive identified by the given root, such as NTFS or FAT32.
    /// </summary>
    /// <param name="rootPath">The root (drive or volume) to query.</param>
    /// <returns>The file system name, or <see langword="null"/> if the drive cannot be queried.</returns>
    public string? GetDriveFormat(string rootPath);
}
