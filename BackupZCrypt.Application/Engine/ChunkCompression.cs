namespace BackupZCrypt.Application.Engine;

/// <summary>
/// How the chunks of one file are sealed: as their plaintext or compressed.
/// </summary>
internal enum ChunkCompression
{
    /// <summary>
    /// Chunks are sealed as their plaintext, without being compressed.
    /// </summary>
    Never,

    /// <summary>
    /// Every chunk is compressed and sealed compressed.
    /// </summary>
    Always,
}
