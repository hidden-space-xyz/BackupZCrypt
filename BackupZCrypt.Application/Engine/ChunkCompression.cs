namespace BackupZCrypt.Application.Engine;

/// <summary>
/// How the chunks of one file are sealed: as their plaintext, always compressed, or compressed only
/// when that pays off.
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

    /// <summary>
    /// Every chunk is compressed, but sealed compressed only when
    /// <see cref="CompressionPolicy.IsWorthKeeping"/> says the saving is worth it, and as its
    /// plaintext otherwise.
    /// </summary>
    WhenWorthwhile,
}
