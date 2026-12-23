using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Engine;

/// <summary>
/// What a verification checks and what it found: every distinct chunk a manifest references, grouped
/// by the pack it is stored in, and which files each chunk belongs to, so each chunk is read and
/// checked exactly once however many files share it, and each pack is read once, in order.
/// </summary>
/// <remarks>
/// <para>
/// A file is intact exactly when every chunk it lists opens: its list of chunks is authenticated with
/// the manifest, and each chunk is authenticated and checked against its size and hash. Checking the
/// distinct chunks and then deciding each file from the chunks it lists is therefore the same check
/// as reading every file through, without reading a deduplicated chunk once for every file that
/// holds it.
/// </para>
/// <para>
/// Outcomes are recorded from many threads, but each chunk is recorded once, by the worker that read
/// its pack. A file is reported verified as soon as the last of its chunks is recorded, provided none
/// of them failed.
/// </para>
/// </remarks>
internal sealed class VerificationPlan
{
    /// <summary>
    /// The most bytes of a pack read at once (4 MiB), unless a single stored chunk is longer: enough
    /// for a hard disk to spend its time reading instead of moving between packs, and few enough for
    /// the chunk budget to let several packs be read at once.
    /// </summary>
    internal const int MaximumRunLength = 4 * 1024 * 1024;

    /// <summary>
    /// The most bytes between two chunks that are read along with them (64 KiB), left by chunks no file
    /// references any more: reading that much costs less than moving a hard disk past it.
    /// </summary>
    internal const int MaximumRunGap = 64 * 1024;

    /// <summary>
    /// The files each chunk belongs to, by chunk index, each file listed once.
    /// </summary>
    private readonly int[][] filesOfChunk;

    /// <summary>
    /// The chunks of each file, by file index, in file order.
    /// </summary>
    private readonly int[][] chunksOfFile;

    /// <summary>
    /// The number of distinct chunks of each file not recorded yet.
    /// </summary>
    private readonly int[] remainingChunks;

    /// <summary>
    /// Whether a chunk of each file failed, as one or zero.
    /// </summary>
    private readonly int[] failedFiles;

    /// <summary>
    /// The failure of each chunk, or <see langword="null"/> for one that opened or was not recorded.
    /// </summary>
    private readonly Exception?[] failures;

    /// <summary>
    /// Initializes a new instance of the <see cref="VerificationPlan"/> class.
    /// </summary>
    /// <param name="chunks">The distinct chunks, by chunk index.</param>
    /// <param name="packs">The chunk indexes of each pack, ordered by offset.</param>
    /// <param name="filesOfChunk">The files each chunk belongs to.</param>
    /// <param name="chunksOfFile">The chunks of each file, in file order.</param>
    private VerificationPlan(
        IReadOnlyList<ChunkManifestChunkRef> chunks,
        IReadOnlyList<IReadOnlyList<int>> packs,
        int[][] filesOfChunk,
        int[][] chunksOfFile
    )
    {
        this.Chunks = chunks;
        this.Packs = packs;
        this.filesOfChunk = filesOfChunk;
        this.chunksOfFile = chunksOfFile;
        this.remainingChunks = [.. chunksOfFile.Select(static fileChunks => fileChunks.Distinct().Count())];
        this.failedFiles = new int[chunksOfFile.Length];
        this.failures = new Exception?[chunks.Count];
        this.TotalBytes = chunks.Sum(static chunk => (long)chunk.Size);
        this.EmptyFileCount = chunksOfFile.Count(static fileChunks => fileChunks.Length is 0);
    }

    /// <summary>
    /// Gets the distinct chunks the manifest references, by chunk index.
    /// </summary>
    internal IReadOnlyList<ChunkManifestChunkRef> Chunks { get; }

    /// <summary>
    /// Gets the chunk indexes stored in each pack, ordered by their offset in it.
    /// </summary>
    internal IReadOnlyList<IReadOnlyList<int>> Packs { get; }

    /// <summary>
    /// Gets the total plaintext size of the distinct chunks, which is how much the verification reads.
    /// </summary>
    internal long TotalBytes { get; }

    /// <summary>
    /// Gets the number of files that list no chunk at all, which are intact without reading anything.
    /// </summary>
    internal int EmptyFileCount { get; }

    /// <summary>
    /// Builds the plan for the files of a validated manifest, in which every reference to a chunk
    /// names the same location.
    /// </summary>
    /// <param name="files">The manifest's file entries.</param>
    /// <returns>The plan.</returns>
    internal static VerificationPlan For(IReadOnlyList<ChunkManifestFileEntry> files)
    {
        ArgumentNullException.ThrowIfNull(files);

        Dictionary<ChunkHash, int> indexOfHash = [];
        List<ChunkManifestChunkRef> chunks = [];
        List<HashSet<int>> filesOfChunk = [];
        var chunksOfFile = new int[files.Count][];

        for (var fileIndex = 0; fileIndex < files.Count; fileIndex++)
        {
            var fileChunks = files[fileIndex].Chunks;
            var indexes = new int[fileChunks.Count];

            for (var position = 0; position < fileChunks.Count; position++)
            {
                var chunk = fileChunks[position];

                if (!indexOfHash.TryGetValue(chunk.Hash, out var chunkIndex))
                {
                    chunkIndex = chunks.Count;
                    indexOfHash.Add(chunk.Hash, chunkIndex);
                    chunks.Add(chunk);
                    filesOfChunk.Add([]);
                }

                _ = filesOfChunk[chunkIndex].Add(fileIndex);
                indexes[position] = chunkIndex;
            }

            chunksOfFile[fileIndex] = indexes;
        }

        List<IReadOnlyList<int>> packs =
        [
            .. Enumerable
                .Range(0, chunks.Count)
                .GroupBy(index => chunks[index].Pack, StringComparer.Ordinal)
                .OrderBy(static pack => pack.Key, StringComparer.Ordinal)
                .Select(pack => (IReadOnlyList<int>)[.. pack.OrderBy(index => chunks[index].Offset)]),
        ];

        return new VerificationPlan(chunks, packs, [.. filesOfChunk.Select(static set => set.ToArray())], chunksOfFile);
    }

    /// <summary>
    /// Splits the chunks of a pack into the runs they are read in: consecutive chunks that span at most
    /// <see cref="MaximumRunLength"/> bytes with no gap over <see cref="MaximumRunGap"/>, and always at
    /// least one chunk.
    /// </summary>
    /// <param name="pack">The chunk indexes of the pack, one of <see cref="Packs"/>.</param>
    /// <returns>The runs, in offset order.</returns>
    internal IEnumerable<ChunkRun> RunsOf(IReadOnlyList<int> pack)
    {
        List<int> run = [];
        var start = 0;
        var end = 0;
        var largest = 0;

        foreach (var chunkIndex in pack)
        {
            var chunk = this.Chunks[chunkIndex];
            var chunkEnd = chunk.Offset + chunk.Length;

            if (
                run.Count > 0
                && (chunk.Offset - end > MaximumRunGap || Math.Max(end, chunkEnd) - start > MaximumRunLength)
            )
            {
                yield return new ChunkRun(chunk.Pack, start, end - start, largest, run);
                run = [];
            }

            if (run.Count is 0)
            {
                (start, end, largest) = (chunk.Offset, chunkEnd, chunk.Size);
            }

            run.Add(chunkIndex);
            end = Math.Max(end, chunkEnd);
            largest = Math.Max(largest, chunk.Size);
        }

        if (run.Count > 0)
        {
            yield return new ChunkRun(this.Chunks[run[0]].Pack, start, end - start, largest, run);
        }
    }

    /// <summary>
    /// Records whether a chunk opened, and reports every file whose last outstanding chunk this was
    /// when none of its chunks failed.
    /// </summary>
    /// <param name="chunkIndex">The index of the chunk.</param>
    /// <param name="failure">Why the chunk did not open, or <see langword="null"/> when it opened.</param>
    /// <param name="onFileVerified">Told once for every file found intact by this record.</param>
    internal void Record(int chunkIndex, Exception? failure, Action onFileVerified)
    {
        ArgumentNullException.ThrowIfNull(onFileVerified);

        this.failures[chunkIndex] = failure;

        foreach (var fileIndex in this.filesOfChunk[chunkIndex])
        {
            if (failure is not null)
            {
                Volatile.Write(ref this.failedFiles[fileIndex], 1);
            }

            if (
                Interlocked.Decrement(ref this.remainingChunks[fileIndex]) is 0
                && Volatile.Read(ref this.failedFiles[fileIndex]) is 0
            )
            {
                onFileVerified();
            }
        }
    }

    /// <summary>
    /// Returns why a file is not intact: the failure of the first of its chunks, in file order, that
    /// did not open.
    /// </summary>
    /// <param name="fileIndex">The index of the file in the manifest.</param>
    /// <returns>The failure, or <see langword="null"/> when every chunk of the file opened.</returns>
    internal Exception? FirstFailureOf(int fileIndex)
    {
        foreach (var chunkIndex in this.chunksOfFile[fileIndex])
        {
            if (this.failures[chunkIndex] is { } failure)
            {
                return failure;
            }
        }

        return null;
    }
}
