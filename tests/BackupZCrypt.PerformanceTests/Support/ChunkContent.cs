namespace BackupZCrypt.PerformanceTests.Support;

/// <summary>
/// The kind of bytes a per-chunk benchmark works on.
/// </summary>
public enum ChunkContent
{
    /// <summary>
    /// Text from a small vocabulary, which compresses several times, like documents, source code, or
    /// logs.
    /// </summary>
    Text,

    /// <summary>
    /// Pseudo-random bytes, which do not compress at all, like photos, video, archives, or encrypted
    /// files.
    /// </summary>
    Random,
}
