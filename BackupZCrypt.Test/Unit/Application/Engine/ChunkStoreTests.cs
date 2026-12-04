using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;

using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.Engine;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Infrastructure.Algorithms.Encryption;

using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace BackupZCrypt.Test.Unit.Application.Engine;

/// <summary>
/// Unit tests for how <see cref="ChunkStore"/> handles a chunk store that fails while a file is being
/// chunked: which entries of the shared deduplication cache survive, and that a failed file does not
/// report its failure while one of its chunks is still being written.
/// </summary>
/// <remarks>
/// The chunker and the file system are substituted, so every interleaving is pinned by the test
/// rather than left to how many processors run the chunk stores.
/// </remarks>
public sealed class ChunkStoreTests
{
    /// <summary>
    /// The number of chunk slots the run may hold at once.
    /// </summary>
    private const int ChunkSlots = 4;

    /// <summary>
    /// The path the file is recorded under in the manifest.
    /// </summary>
    private const string RelativePath = "file.bin";

    /// <summary>
    /// The chunks directory the chunk files are named under; only the substituted file system sees it.
    /// </summary>
    private static readonly string ChunksDir = Path.Join(Path.GetTempPath(), "bzc-chunk-store-tests");

    [Fact]
    internal async Task ChunkAndEncryptFile_ItsOwnStoreFails_EvictsTheStoreSoALaterFileWritesTheChunkAgain()
    {
        var fileOperations = CreateFileOperations();
        _ = fileOperations
            .WriteFileAtomicallyAsync(
                Arg.Any<string>(),
                Arg.Any<Func<Stream, CancellationToken, Task>>(),
                Arg.Any<CancellationToken>()
            )
            .ThrowsAsync(new IOException("injected write failure"));
        var target = CreateTarget();
        using ChunkWriteContext context = new(ChunkSlots);
        ChunkStore store = new(fileOperations, ChunkingInto(CreateChunk(1)));

        var exception = await Assert.ThrowsAsync<IOException>(() => ChunkAsync(store, target, context));

        Assert.Multiple(
            () => Assert.Equal("injected write failure", exception.Message),
            () => Assert.Empty(target.StoredChunks),
            () => Assert.Empty(context.WrittenChunks),
            () => Assert.Equal(ChunkSlots, context.ChunkSlots.CurrentCount)
        );
    }

    [Fact]
    internal async Task ChunkAndEncryptFile_JoinsAnotherFilesFailedStore_LeavesThatStoreForItsOwnerToEvict()
    {
        var fileOperations = CreateFileOperations();
        var chunk = CreateChunk(2);
        var chunkHash = Convert.ToBase64String(SHA256.HashData(chunk));
        Lazy<Task> othersStore = new(Task.FromException(new IOException("another file's write failed")));
        var target = CreateTarget();
        target.StoredChunks[chunkHash] = othersStore;
        using ChunkWriteContext context = new(ChunkSlots);
        ChunkStore store = new(fileOperations, ChunkingInto(chunk));

        var exception = await Assert.ThrowsAsync<IOException>(() => ChunkAsync(store, target, context));

        Assert.Multiple(
            () => Assert.Equal("another file's write failed", exception.Message),
            () => Assert.Same(othersStore, Assert.Single(target.StoredChunks).Value),
            () => Assert.Empty(context.WrittenChunks),
            () =>
                _ = fileOperations
                    .DidNotReceiveWithAnyArgs()
                    .WriteFileAtomicallyAsync(default!, default!, TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    internal async Task ChunkAndEncryptFile_ReadFailsWhileAChunkIsBeingWritten_ReportsTheFailureOnlyOnceThatChunkIsOnDisk()
    {
        TaskCompletionSource writeStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource writeReleased = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource readFailed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var fileOperations = CreateFileOperations();
        _ = fileOperations
            .WriteFileAtomicallyAsync(
                Arg.Any<string>(),
                Arg.Any<Func<Stream, CancellationToken, Task>>(),
                Arg.Any<CancellationToken>()
            )
            .Returns(_ =>
            {
                writeStarted.TrySetResult();
                return writeReleased.Task;
            });
        var chunking = Substitute.For<IChunkingStrategy>();
        _ = chunking
            .ChunkAsync(Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns(_ => FirstChunkThenFailure(CreateChunk(3), writeStarted.Task, readFailed));
        var target = CreateTarget();
        using ChunkWriteContext context = new(ChunkSlots);
        ChunkStore store = new(fileOperations, chunking);

        var chunked = ChunkAsync(store, target, context);
        await readFailed.Task;
        var firstToFinish = await Task.WhenAny(chunked, Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken));
        var reportedBeforeTheWrite = ReferenceEquals(firstToFinish, chunked);
        writeReleased.SetResult();
        var exception = await Assert.ThrowsAsync<IOException>(() => chunked);

        Assert.Multiple(
            () => Assert.False(reportedBeforeTheWrite, "The failure was reported while a chunk of the file was still being written."),
            () => Assert.Equal("injected read failure", exception.Message),
            () => Assert.Single(context.WrittenChunks),
            () => Assert.Equal(ChunkSlots, context.ChunkSlots.CurrentCount)
        );
    }

    /// <summary>
    /// Chunks the test file into the given target with no progress reporting.
    /// </summary>
    /// <param name="store">The chunk store under test.</param>
    /// <param name="target">The chunks directory, cipher, and deduplication cache.</param>
    /// <param name="context">The run's chunk slots and record of written chunks.</param>
    /// <returns>The manifest entry the store produces.</returns>
    private static Task<ChunkManifestFileEntry> ChunkAsync(ChunkStore store, ChunkTarget target, ChunkWriteContext context)
    {
        return store.ChunkAndEncryptFileAsync(
            Path.Join(Path.GetTempPath(), RelativePath),
            RelativePath,
            new FileMetadata(0, DateTime.UnixEpoch, false, false, null),
            target,
            context,
            new ProgressTracker(null, Stopwatch.StartNew(), 1, 0),
            TestContext.Current.CancellationToken
        );
    }

    /// <summary>
    /// Creates a file system whose source file is an empty stream; the chunker decides the content.
    /// </summary>
    /// <returns>The substituted file system.</returns>
    private static IFileOperationsService CreateFileOperations()
    {
        var fileOperations = Substitute.For<IFileOperationsService>();
        _ = fileOperations.OpenReadStream(Arg.Any<string>(), Arg.Any<int>()).Returns(_ => new MemoryStream());
        return fileOperations;
    }

    /// <summary>
    /// Creates a chunker that yields the given chunk as the whole file.
    /// </summary>
    /// <param name="chunk">The only chunk of the file.</param>
    /// <returns>The substituted chunker.</returns>
    private static IChunkingStrategy ChunkingInto(byte[] chunk)
    {
        var chunking = Substitute.For<IChunkingStrategy>();
        _ = chunking
            .ChunkAsync(Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns(_ => Yield(chunk));
        return chunking;
    }

    /// <summary>
    /// Yields one chunk.
    /// </summary>
    /// <param name="chunk">The chunk to yield.</param>
    /// <returns>The single-chunk sequence.</returns>
    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> Yield(byte[] chunk)
    {
        await Task.Yield();
        yield return chunk;
    }

    /// <summary>
    /// Yields one chunk, then fails the read once that chunk's write has started.
    /// </summary>
    /// <param name="chunk">The chunk read before the failure.</param>
    /// <param name="writeStarted">Completes once the chunk's write has started.</param>
    /// <param name="readFailed">Completed right before the read fails.</param>
    /// <param name="cancellationToken">A token to cancel the enumeration.</param>
    /// <returns>The sequence that fails after its first chunk.</returns>
    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> FirstChunkThenFailure(
        byte[] chunk,
        Task writeStarted,
        TaskCompletionSource readFailed,
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        yield return chunk;
        await writeStarted.WaitAsync(cancellationToken);
        readFailed.SetResult();
        throw new IOException("injected read failure");
    }

    /// <summary>
    /// Creates a chunk of distinct content.
    /// </summary>
    /// <param name="seed">The byte the chunk is filled with.</param>
    /// <returns>A fresh array, which the store wipes once the chunk is stored.</returns>
    private static byte[] CreateChunk(byte seed)
    {
        var chunk = new byte[1024];
        Array.Fill(chunk, seed);
        return chunk;
    }

    /// <summary>
    /// Creates a target with an AEGIS-256 cipher under a fixed master key and an empty deduplication cache.
    /// </summary>
    /// <returns>The chunk target.</returns>
    private static ChunkTarget CreateTarget()
    {
        var masterKey = new byte[EncryptionConstants.KeySize / 8];
        Array.Fill(masterKey, (byte)0x5A);
        var keys = ArchiveKeys.FromMasterKey(masterKey);

        return new ChunkTarget(
            ChunksDir,
            ChunkCipherSet.For(keys, new Aegis256EncryptionStrategy(), null),
            new ConcurrentDictionary<string, Lazy<Task>>(StringComparer.Ordinal)
        );
    }
}
