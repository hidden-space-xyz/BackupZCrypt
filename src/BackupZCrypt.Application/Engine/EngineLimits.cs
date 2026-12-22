using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Engine;

/// <summary>
/// The bounds every create, update, restore, and verify run under: the largest compressed chunk the
/// reader accepts and how much work runs at once on this machine.
/// </summary>
internal static class EngineLimits
{
    /// <summary>
    /// The largest compressed chunk the writer seals and the reader accepts; a stored chunk adds the
    /// cipher's nonce and tag to it. Zstandard's bounded overhead is well below 64 KiB for a 4 MiB
    /// input; the margin rejects unbounded allocations without constraining any chunk the writer can
    /// produce.
    /// </summary>
    internal const int MaximumCompressedChunkSize = BackupConstants.MaximumChunkSize + (64 * 1024);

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
    /// Creates the budget the chunks of one run share on this machine.
    /// </summary>
    /// <returns>A new budget, shared by every file of the run.</returns>
    internal static MemoryBudget CreateChunkBudget()
    {
        return FileParallelismPolicy.CreateChunkBudget(Environment.ProcessorCount);
    }
}
