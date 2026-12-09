namespace BackupZCrypt.Domain.Algorithms;

/// <summary>
/// Selects which chunks of an archive are compressed before encryption.
/// </summary>
/// <remarks>
/// Every compressed chunk is a Zstandard frame. The mode is the policy new chunks are written with,
/// recorded so an update keeps applying it; whether a particular chunk was compressed is recorded on
/// the chunk itself, so a reader never depends on the mode.
/// </remarks>
public enum CompressionMode
{
    /// <summary>
    /// No chunk is compressed.
    /// </summary>
    None = 0,

    /// <summary>
    /// Every chunk is compressed.
    /// </summary>
    Full = 1,

    /// <summary>
    /// Every chunk is compressed except those of files whose extension names a format that is already
    /// compressed.
    /// </summary>
    Selective = 2,
}
