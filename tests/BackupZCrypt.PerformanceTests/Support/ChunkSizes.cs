using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.PerformanceTests.Support;

/// <summary>
/// The chunk sizes the per-chunk benchmarks run at: the bounds and the target the FastCDC chunker
/// cuts content to, so every per-chunk figure is measured at a size a real backup produces.
/// </summary>
/// <remarks>
/// <see cref="Minimum"/> and <see cref="Average"/> mirror the private <c>ChunkMinSize</c> and
/// <c>ChunkTargetSize</c> of <c>FastCdcChunkingStrategy</c>; keep them in step if the chunker changes.
/// <see cref="Maximum"/> is the format's own limit.
/// </remarks>
internal static class ChunkSizes
{
    /// <summary>
    /// The shortest chunk the chunker cuts, except the last one of a file (256 KiB).
    /// </summary>
    internal const int Minimum = 256 * 1024;

    /// <summary>
    /// The size the chunker centers chunks on (1 MiB).
    /// </summary>
    internal const int Average = 1024 * 1024;

    /// <summary>
    /// The longest chunk the format allows, where the chunker forces a cut (4 MiB).
    /// </summary>
    internal const int Maximum = BackupConstants.MaximumChunkSize;
}
