using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Engine;

/// <summary>
/// The bounds every create, update, restore, and verify run under: the largest chunk file the
/// reader accepts and how much work runs at once on this machine.
/// </summary>
internal static class EngineLimits
{
    /// <summary>
    /// The largest compressed chunk the writer seals and the reader accepts; a stored chunk file adds
    /// the cipher's nonce and tag to it. Zstandard's bounded overhead is well below 64 KiB for a 4 MiB
    /// input; the margin rejects unbounded allocations without constraining any chunk the writer can
    /// produce.
    /// </summary>
    internal const int MaximumCompressedChunkSize = BackupConstants.MaximumChunkSize + (64 * 1024);

    /// <summary>
    /// The number of large files whose read windows are held at once on this machine, as decided by
    /// <see cref="FileParallelismPolicy"/>.
    /// </summary>
    internal static readonly int MaximumParallelFileOperations =
        FileParallelismPolicy.ForProcessorCount(Environment.ProcessorCount);

    /// <summary>
    /// The number of files processed at once on this machine, as decided by
    /// <see cref="FileParallelismPolicy"/>.
    /// </summary>
    internal static readonly int MaximumConcurrentFiles =
        FileParallelismPolicy.ConcurrentFilesForProcessorCount(Environment.ProcessorCount);

    /// <summary>
    /// The bytes of read windows the files of a run may hold at once on this machine.
    /// </summary>
    internal static readonly long FileWindowBudget =
        FileParallelismPolicy.FileWindowBudgetForProcessorCount(Environment.ProcessorCount);

    /// <summary>
    /// The number of chunks compressed, encrypted, decrypted, or verified at once across every file of
    /// a run. Bounding it, together with <see cref="FileParallelismPolicy.ChunkMemoryBudget"/>, caps
    /// memory while still letting a single large file keep every processor busy instead of being
    /// processed one chunk at a time.
    /// </summary>
    internal static readonly int MaximumChunksInFlight =
        FileParallelismPolicy.ChunksInFlightForProcessorCount(Environment.ProcessorCount);

    /// <summary>
    /// Creates the budget the chunks of one run share on this machine.
    /// </summary>
    /// <returns>A new budget, shared by every file of the run.</returns>
    internal static MemoryBudget CreateChunkBudget()
    {
        return FileParallelismPolicy.CreateChunkBudget(Environment.ProcessorCount);
    }
}
