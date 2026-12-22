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
