namespace BackupZCrypt.Infrastructure.FileSystem;

/// <summary>
/// Reads modification times that may be corrupt: a disk can hold a date no calendar date stands for, and
/// asking for it fails.
/// </summary>
internal static class ModificationTime
{
    /// <summary>
    /// The time reported for a file whose own cannot be represented. It is always the same, so an update
    /// still recognizes the file as unchanged.
    /// </summary>
    internal static readonly DateTime Unknown = DateTime.UnixEpoch;

    /// <summary>
    /// Reads the modification time of a file.
    /// </summary>
    /// <param name="info">The file to inspect.</param>
    /// <returns>The time in UTC, or <see cref="Unknown"/> when it cannot be represented.</returns>
    internal static DateTime Read(FileInfo info)
    {
        try
        {
            return info.LastWriteTimeUtc;
        }
        catch (ArgumentOutOfRangeException)
        {
            return Unknown;
        }
    }

    /// <summary>
    /// Reads the modification time a folder listing reports for an entry.
    /// </summary>
    /// <param name="entry">The entry to inspect.</param>
    /// <returns>The time in UTC, or <see cref="Unknown"/> when it cannot be represented.</returns>
    internal static DateTime Read(ref System.IO.Enumeration.FileSystemEntry entry)
    {
        try
        {
            return entry.LastWriteTimeUtc.UtcDateTime;
        }
        catch (ArgumentOutOfRangeException)
        {
            return Unknown;
        }
    }
}
