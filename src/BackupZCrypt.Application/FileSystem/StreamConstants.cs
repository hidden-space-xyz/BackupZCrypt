namespace BackupZCrypt.Application.FileSystem;

/// <summary>
/// Tuning constants for stream-based I/O.
/// </summary>
public static class StreamConstants
{
    /// <summary>
    /// The buffer size in bytes (80 KiB) files read whole into memory are opened with. The value
    /// matches the default buffer size the BCL uses for stream copies.
    /// </summary>
    public const int CopyBufferSize = 80 * 1024;
}
