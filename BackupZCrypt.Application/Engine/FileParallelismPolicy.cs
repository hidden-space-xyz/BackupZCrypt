using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Engine;

/// <summary>
/// Decides how much a chunked backup, update, restore, or verification processes at once: how many
/// files, how many of them may hold a full read window, and how many chunks and chunk bytes are in
/// flight. Centralized here so the backup engine and the benchmark that estimates its duration run
/// the same number of pipelines: a benchmark that ran more would multiply its measured throughput by
/// processors a real backup leaves idle and report a duration several times too short.
/// </summary>
/// <remarks>
/// Memory is bounded by bytes, not by a count of files or chunks: a large file holds a
/// four-megabyte read window and large chunks hold several four-megabyte buffers, while a small file
/// or chunk holds little, so counting bytes lets many small items run at once, which is what a folder
/// of thousands of small files needs to keep the disk busy, without letting large ones exhaust memory.
/// </remarks>
internal static class FileParallelismPolicy
{
    /// <summary>
    /// The most large files whose read windows are held at once on any machine. Each holds a
    /// four-megabyte window, so the cap bounds that memory instead of growing with the processor
    /// count.
    /// </summary>
    internal const int MaximumDegreeOfParallelism = 4;

    /// <summary>
    /// The most files processed at once on any machine. Small files cost little memory but each one
    /// waits for the disk to open, read, write, or flush it, so overlapping many of them keeps the disk
    /// busy instead of waiting on one file at a time.
    /// </summary>
    internal const int MaximumConcurrentFiles = 16;

    /// <summary>
    /// The most chunks compressed, encrypted, decrypted, or verified at once on any machine.
    /// </summary>
    internal const int MaximumChunksInFlight = 32;

    /// <summary>
    /// The number of chunk plaintext bytes in flight at once across every file of a run (32 MiB).
    /// A chunk holds up to about three times its size while it is processed, in its compressed and
    /// sealed forms, so the budget bounds that memory to about a hundred megabytes whatever the
    /// processor count, the same as eight chunks of the largest size.
    /// </summary>
    internal const long ChunkMemoryBudget = 32L * 1024 * 1024;

    /// <summary>
    /// Returns how many large files hold a full read window at once on a machine with the given
    /// number of logical processors: one per processor, between one and
    /// <see cref="MaximumDegreeOfParallelism"/>.
    /// </summary>
    /// <param name="processorCount">The number of logical processors available to the process.</param>
    /// <returns>The number of large files processed at once.</returns>
    internal static int ForProcessorCount(int processorCount)
    {
        return Math.Clamp(processorCount, 1, MaximumDegreeOfParallelism);
    }

    /// <summary>
    /// Returns how many files are processed at once on a machine with the given number of logical
    /// processors: two per processor, between <see cref="MaximumDegreeOfParallelism"/> and
    /// <see cref="MaximumConcurrentFiles"/>.
    /// </summary>
    /// <param name="processorCount">The number of logical processors available to the process.</param>
    /// <returns>The number of files processed at once.</returns>
    internal static int ConcurrentFilesForProcessorCount(int processorCount)
    {
        return Math.Clamp(processorCount * 2, MaximumDegreeOfParallelism, MaximumConcurrentFiles);
    }

    /// <summary>
    /// Returns the bytes of read windows the files of a run may hold at once on a machine with the
    /// given number of logical processors: a full window for each of
    /// <see cref="ForProcessorCount"/> large files.
    /// </summary>
    /// <param name="processorCount">The number of logical processors available to the process.</param>
    /// <returns>The number of bytes of read windows held at once.</returns>
    internal static long FileWindowBudgetForProcessorCount(int processorCount)
    {
        return (long)ForProcessorCount(processorCount) * BackupConstants.MaximumChunkSize;
    }

    /// <summary>
    /// Returns the bytes of read window a file of the given size holds while it is chunked: its own
    /// size, and never more than the largest chunk.
    /// </summary>
    /// <param name="fileSize">The size of the file, as last measured.</param>
    /// <returns>The number of bytes of read window the file holds.</returns>
    internal static long FileWindowSize(long fileSize)
    {
        return Math.Clamp(fileSize, 0, BackupConstants.MaximumChunkSize);
    }

    /// <summary>
    /// Returns how many chunks a run processes at once on a machine with the given number of logical
    /// processors: one per processor, between two and <see cref="MaximumChunksInFlight"/>, so even a
    /// backup or restore of a single large file keeps the processors busy.
    /// </summary>
    /// <param name="processorCount">The number of logical processors available to the process.</param>
    /// <returns>The number of chunks processed at once.</returns>
    internal static int ChunksInFlightForProcessorCount(int processorCount)
    {
        return Math.Clamp(processorCount, 2, MaximumChunksInFlight);
    }

    /// <summary>
    /// Creates the budget the chunks of one run share on a machine with the given number of logical
    /// processors.
    /// </summary>
    /// <param name="processorCount">The number of logical processors available to the process.</param>
    /// <returns>A budget of <see cref="ChunkMemoryBudget"/> bytes and <see cref="ChunksInFlightForProcessorCount"/> chunks.</returns>
    internal static MemoryBudget CreateChunkBudget(int processorCount)
    {
        return new MemoryBudget(ChunkMemoryBudget, ChunksInFlightForProcessorCount(processorCount));
    }
}
