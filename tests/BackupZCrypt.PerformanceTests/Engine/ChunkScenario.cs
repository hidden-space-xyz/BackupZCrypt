namespace BackupZCrypt.PerformanceTests.Engine;

/// <summary>
/// The ways a chunk goes through the per-chunk pipeline in a real backup, by what it holds and whether
/// the compression policy has it compressed.
/// </summary>
public enum ChunkScenario
{
    /// <summary>
    /// Compressible text, compressed before it is encrypted: a document, source file, or log.
    /// </summary>
    TextCompressed,

    /// <summary>
    /// Incompressible bytes compressed anyway: a file whose extension the automatic mode does not know
    /// to be compressed already, or any file under the full mode.
    /// </summary>
    RandomCompressed,

    /// <summary>
    /// Incompressible bytes stored without compression: a photo, video, or archive under the automatic
    /// mode, or any file when compression is off.
    /// </summary>
    RandomStored,
}
