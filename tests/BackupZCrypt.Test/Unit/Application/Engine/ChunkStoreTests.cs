using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;

using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.Engine;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Infrastructure.Algorithms.Compression;
using BackupZCrypt.Infrastructure.Algorithms.Encryption;
using BackupZCrypt.Infrastructure.Algorithms.Hashing;
using BackupZCrypt.Infrastructure.FileSystem;
using BackupZCrypt.Test.Common;

using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace BackupZCrypt.Test.Unit.Application.Engine;

/// <summary>
/// Unit tests for <see cref="ChunkStore"/>: how a chunk store that fails while a file is being
/// chunked leaves the shared deduplication cache, where stored chunks land in the run's packs, which
/// stored chunks an update may reuse, how packs that hold mostly dead chunks are rewritten, and which
/// files pruning removes.
/// </summary>
/// <remarks>
/// The chunker, the compressor, and, where no file is written, the file system are substituted, so
/// every interleaving is pinned by the test rather than left to how many processors run the chunk
/// stores. The cases that read and write packs use a temporary directory.
/// </remarks>
public sealed class ChunkStoreTests : IDisposable
{
    /// <summary>
    /// The number of chunk slots the run may hold at once.
    /// </summary>
    private const int ChunkSlots = 4;

    /// <summary>
    /// The bytes of chunk plaintext the context in these tests lets be in flight at once.
    /// </summary>
    private const long ChunkBudget = 64 * 1024;

    /// <summary>
    /// The path the file is recorded under in the manifest.
    /// </summary>
    private const string RelativePath = "file.bin";

    /// <summary>
    /// The bytes AEGIS-256 adds to every stored chunk: its nonce and its tag.
    /// </summary>
    private const int SealOverhead = 32 + 32;

    /// <summary>
    /// A well-formed pack name.
    /// </summary>
    private const string PackA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    /// <summary>
    /// A second well-formed pack name.
    /// </summary>
    private const string PackB = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    /// <summary>
    /// A third well-formed pack name.
    /// </summary>
    private const string PackC = "cccccccccccccccccccccccccccccccc";

    /// <summary>
    /// A fourth well-formed pack name.
    /// </summary>
    private const string PackD = "dddddddddddddddddddddddddddddddd";

    /// <summary>
    /// The chunks directory the packs are named under when only the substituted file system sees it.
    /// </summary>
    private static readonly string ChunksDir = Path.Join(Path.GetTempPath(), "bzc-chunk-store-tests");

    /// <summary>
    /// The keys the helpers derived for the test, disposed of once it ends.
    /// </summary>
    private readonly List<ArchiveKeys> ownedKeys = [];

    /// <summary>
    /// Disposes of every key the helpers derived for the test.
    /// </summary>
    public void Dispose()
    {
        foreach (var keys in this.ownedKeys)
        {
            keys.Dispose();
        }
    }

    [Fact]
    internal async Task ChunkAndEncryptFile_ItsOwnStoreFails_EvictsTheStoreSoALaterFileStoresTheChunkAgain()
    {
        var fileOperations = CreateFileOperations();
        ScriptedCompression compression = new(() => throw new IOException("injected seal failure"));
        var target = this.CreateTarget(compression);
        using var context = CreateContext(fileOperations);
        ChunkStore store = new(fileOperations, ChunkingInto(CreateChunk(1)));

        var exception = await Assert.ThrowsAsync<IOException>(() => ChunkAsync(store, target, context));

        Assert.Multiple(
            () => Assert.Equal("injected seal failure", exception.Message),
            () => Assert.Empty(target.StoredChunks),
            () => Assert.Empty(context.Packs.WrittenPacks),
            () => AssertBudgetFree(context)
        );
    }

    [Fact]
    internal async Task ChunkAndEncryptFile_JoinsAnotherFilesFailedStore_LeavesThatStoreForItsOwnerToEvict()
    {
        var fileOperations = CreateFileOperations();
        ScriptedCompression compression = new(() => [1]);
        var chunk = CreateChunk(2);
        Lazy<Task<ChunkManifestChunkRef>> othersStore = new(
            Task.FromException<ChunkManifestChunkRef>(new IOException("another file's store failed"))
        );
        var target = this.CreateTarget(compression);
        var chunkHash = Convert.ToBase64String(target.Cipher.Sealer.Hash(chunk));
        target.StoredChunks[chunkHash] = othersStore;
        using var context = CreateContext(fileOperations);
        ChunkStore store = new(fileOperations, ChunkingInto(chunk));

        var exception = await Assert.ThrowsAsync<IOException>(() => ChunkAsync(store, target, context));

        Assert.Multiple(
            () => Assert.Equal("another file's store failed", exception.Message),
            () => Assert.Same(othersStore, Assert.Single(target.StoredChunks).Value),
            () => Assert.Empty(context.Packs.WrittenPacks),
            () => Assert.Equal(0, compression.Calls)
        );
    }

    [Fact]
    internal async Task ChunkAndEncryptFile_ReadFailsWhileAChunkIsBeingStored_ReportsTheFailureOnlyOnceThatChunkIsInAPack()
    {
        TaskCompletionSource storeStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource storeReleased = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource readFailed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var fileOperations = CreateFileOperations();
        ScriptedCompression compression = new(() =>
        {
            storeStarted.TrySetResult();
            storeReleased.Task.Wait(TestContext.Current.CancellationToken);
            return [1, 2, 3];
        });
        var chunking = Substitute.For<IChunkingStrategy>();
        _ = chunking
            .ChunkAsync(Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns(_ => FirstChunkThenFailure(CreateChunk(3), storeStarted.Task, readFailed));
        var target = this.CreateTarget(compression);
        using var context = CreateContext(fileOperations);
        ChunkStore store = new(fileOperations, chunking);

        var chunked = ChunkAsync(store, target, context);
        await readFailed.Task;
        var firstToFinish = await Task.WhenAny(chunked, Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken));
        var reportedBeforeTheStore = ReferenceEquals(firstToFinish, chunked);
        storeReleased.SetResult();
        var exception = await Assert.ThrowsAsync<IOException>(() => chunked);

        Assert.Multiple(
            () => Assert.False(reportedBeforeTheStore, "The failure was reported while a chunk of the file was still being stored."),
            () => Assert.Equal("injected read failure", exception.Message),
            () => Assert.Single(target.StoredChunks),
            () => AssertBudgetFree(context)
        );
    }

    [Fact]
    internal async Task ChunkAndEncryptFile_AppendsEachDistinctChunkOnceToTheOpenPack()
    {
        var fileOperations = CreateFileOperations();
        var first = CreateChunk(4);
        var second = CreateChunk(5);
        var target = this.CreateTarget(null);
        using var context = CreateContext(fileOperations);
        ChunkStore store = new(fileOperations, ChunkingInto(first, second, CreateChunk(4)));

        var entry = await ChunkAsync(store, target, context);

        Assert.Multiple(
            () => Assert.Equal(3L * first.Length, entry.TotalSize),
            () => Assert.Equal(3, entry.Chunks.Count),
            () => Assert.Single(entry.Chunks.Select(static chunk => chunk.Pack).Distinct()),
            () => Assert.True(BackupLayout.IsPackName(entry.Chunks[0].Pack)),
            () => Assert.All(entry.Chunks, static chunk => Assert.Equal(chunk.Size + SealOverhead, chunk.Length)),
            () => Assert.Equal(
                [0, first.Length + SealOverhead],
                entry.Chunks.Take(2).Select(static chunk => chunk.Offset).Order()
            ),
            () => Assert.Equal(entry.Chunks[0], entry.Chunks[2]),
            () => Assert.Equal(2, target.StoredChunks.Count),
            () => Assert.Empty(context.Packs.WrittenPacks)
        );
    }

    [Fact]
    internal async Task ChunkAndEncryptFile_Automatic_CompressesEveryChunkOfAFileUnlessItsExtensionNamesACompressedFormat()
    {
        var fileOperations = CreateFileOperations();
        var shrinks = CreateChunk(6);
        var random = new byte[1024];
        new Random(99).NextBytes(random);
        var target = this.CreateTarget(null, mode: CompressionMode.Automatic);
        using var context = CreateContext(fileOperations);

        var text = await ChunkAsync(new(fileOperations, ChunkingInto(CreateChunk(6), random)), target, context, "notes.txt");
        var photo = await ChunkAsync(new(fileOperations, ChunkingInto(CreateChunk(7), CreateChunk(6))), target, context, "photo.JPG");

        Assert.Multiple(
            () => Assert.True(text.Chunks[0].Compressed),
            () => Assert.True(text.Chunks[0].Length < shrinks.Length),
            () => Assert.True(text.Chunks[1].Compressed),
            () => Assert.True(text.Chunks[1].Length > random.Length + SealOverhead),
            () => Assert.False(photo.Chunks[0].Compressed),
            () => Assert.Equal(shrinks.Length + SealOverhead, photo.Chunks[0].Length),
            () => Assert.Equal(text.Chunks[0], photo.Chunks[1])
        );
    }

    [Fact]
    internal async Task ChunkAndEncryptFile_Full_CompressesEveryChunkEvenOneThatGrows()
    {
        var fileOperations = CreateFileOperations();
        var random = new byte[1024];
        new Random(99).NextBytes(random);
        var target = this.CreateTarget(null, mode: CompressionMode.Full);
        using var context = CreateContext(fileOperations);

        var entry = await ChunkAsync(new(fileOperations, ChunkingInto(random, CreateChunk(8))), target, context, "photo.jpg");

        Assert.Multiple(
            () => Assert.All(entry.Chunks, static chunk => Assert.True(chunk.Compressed)),
            () => Assert.True(entry.Chunks[0].Length > random.Length + SealOverhead)
        );
    }

    [Fact]
    internal void BuildStoredChunkCache_HoldsEveryDistinctChunkAsACompletedStoreAtItsRecordedLocation()
    {
        var shared = Chunk("shared", PackA, 0);
        var own = Chunk("own", PackB, 10);

        var cache = ChunkStore.BuildStoredChunkCache([Entry("a.txt", shared), Entry("b.txt", own, shared)]);

        Assert.Multiple(
            () => Assert.Equal(2, cache.Count),
            () => Assert.Same(shared, cache[shared.Hash].Value.Result),
            () => Assert.Same(own, cache[own.Hash].Value.Result)
        );
    }

    [Fact]
    internal void RemoveUnavailableStoredChunks_KeepsOnlyChunksWhosePackIsPresentAndLongEnough_LookingEachPackUpOnce()
    {
        var fileOperations = Substitute.For<IFileOperationsService>();
        var present = BackupLayout.PackFilePath(ChunksDir, PackA);
        var linked = BackupLayout.PackFilePath(ChunksDir, PackB);
        var shortPack = BackupLayout.PackFilePath(ChunksDir, PackC);
        _ = fileOperations.FileExists(present).Returns(true);
        _ = fileOperations.GetFileSize(present).Returns(1000L);
        _ = fileOperations.FileExists(linked).Returns(true);
        _ = fileOperations.IsReparsePoint(linked).Returns(true);
        _ = fileOperations.FileExists(shortPack).Returns(true);
        _ = fileOperations.GetFileSize(shortPack).Returns(100L);
        var kept = Chunk("kept", PackA, 0);
        var alsoKept = Chunk("also kept", PackA, 74);
        var pastTheEnd = Chunk("past the end", PackA, 1000 - 73);
        var implausible = Chunk("implausible", PackA, 200) with { Length = 75 };
        var inALink = Chunk("in a link", PackB, 0);
        var inAShortPack = Chunk("in a short pack", PackC, 74);
        var inAMissingPack = Chunk("in a missing pack", PackD, 0);
        ChunkManifestFileEntry[] files =
        [
            Entry("a.txt", kept, alsoKept, pastTheEnd),
            Entry("b.txt", implausible, inALink, inAShortPack, inAMissingPack, kept),
        ];
        var cache = ChunkStore.BuildStoredChunkCache(files);
        var cipher = this.CreateTarget(null).Cipher;

        new ChunkStore(fileOperations, Substitute.For<IChunkingStrategy>())
            .RemoveUnavailableStoredChunks(cache, files, ChunksDir, cipher);

        Assert.Multiple(
            () => Assert.Equal(
                new[] { kept.Hash, alsoKept.Hash }.Order(StringComparer.Ordinal),
                cache.Keys.Order(StringComparer.Ordinal)
            ),
            () => _ = fileOperations.Received(1).FileExists(present),
            () => _ = fileOperations.Received(1).GetFileSize(present)
        );
    }

    [Fact]
    internal void RemoveUnavailableStoredChunks_PackThatCannotBeInspected_CountsAsUnavailable()
    {
        var fileOperations = Substitute.For<IFileOperationsService>();
        _ = fileOperations
            .FileExists(BackupLayout.PackFilePath(ChunksDir, PackA))
            .Throws(new UnauthorizedAccessException("denied"));
        var chunk = Chunk("c", PackA, 0);
        ChunkManifestFileEntry[] files = [Entry("a.txt", chunk)];
        var cache = ChunkStore.BuildStoredChunkCache(files);

        new ChunkStore(fileOperations, Substitute.For<IChunkingStrategy>())
            .RemoveUnavailableStoredChunks(cache, files, ChunksDir, this.CreateTarget(null).Cipher);

        Assert.Empty(cache);
    }

    [Fact]
    internal void WithStoredLocations_RewritesOnlyTheChunksTheCacheHoldsElsewhere()
    {
        var moved = Chunk("moved", PackA, 0);
        var unchanged = Chunk("unchanged", PackA, 74);
        var uncached = Chunk("uncached", PackB, 0);
        var pending = Chunk("pending", PackB, 74);
        ConcurrentDictionary<string, Lazy<Task<ChunkManifestChunkRef>>> cache = new(StringComparer.Ordinal)
        {
            [moved.Hash] = new(Task.FromResult(moved with { Pack = PackC, Offset = 148 })),
            [unchanged.Hash] = new(Task.FromResult(unchanged with { })),
            [pending.Hash] = new(static () => new TaskCompletionSource<ChunkManifestChunkRef>().Task),
        };
        var entry = Entry("a.txt", moved, unchanged, uncached, pending);

        var updated = ChunkStore.WithStoredLocations(entry, cache);

        Assert.Multiple(
            () => Assert.Equal([moved with { Pack = PackC, Offset = 148 }, unchanged, uncached, pending], updated.Chunks),
            () => Assert.Same(entry.Chunks[1], updated.Chunks[1]),
            () => Assert.False(cache[pending.Hash].IsValueCreated)
        );
    }

    [Fact]
    internal void WithStoredLocations_NothingToRewrite_ReturnsTheEntryItself()
    {
        var chunk = Chunk("c", PackA, 0);
        var entry = Entry("a.txt", chunk);

        Assert.Same(entry, ChunkStore.WithStoredLocations(entry, ChunkStore.BuildStoredChunkCache([entry])));
    }

    [Fact]
    internal async Task Repack_DeadBytesWithinTheThreshold_LeavesEveryEntryAsItIs()
    {
        using TempDir backup = new();
        var fileOperations = new FileOperationsService();
        var target = this.CreateTarget(null, backup.Path);
        var (pack, chunks) = await WritePackAsync(target, [CreateChunk(1), CreateChunk(2)]);
        IReadOnlyList<ChunkManifestFileEntry> entries = [Entry("a.txt", chunks[0]), Entry("b.txt", chunks[1])];
        using var context = CreateContext(fileOperations, backup.Path);

        var repacked = await new ChunkStore(fileOperations, Substitute.For<IChunkingStrategy>())
            .RepackAsync(entries, new HashSet<string>([pack], StringComparer.Ordinal), target, context.Packs, CancellationToken.None);
        await context.Packs.CompleteAsync(CancellationToken.None);

        Assert.Multiple(
            () => Assert.Same(entries, repacked),
            () => Assert.Empty(context.Packs.WrittenPacks)
        );
    }

    [Fact]
    internal async Task Repack_PackWhoseOnlyWasteIsItsPadding_IsLeftAsItIs()
    {
        using TempDir backup = new();
        var fileOperations = new FileOperationsService();
        var target = this.CreateTarget(null, backup.Path);
        var (pack, chunks) = await WritePackAsync(target, [new byte[129 - SealOverhead]]);
        var packLength = new FileInfo(BackupLayout.PackFilePath(target.ChunksDir, pack)).Length;
        IReadOnlyList<ChunkManifestFileEntry> entries = [Entry("a.txt", chunks[0])];
        using var context = CreateContext(fileOperations, backup.Path);

        var repacked = await new ChunkStore(fileOperations, Substitute.For<IChunkingStrategy>())
            .RepackAsync(entries, new HashSet<string>([pack], StringComparer.Ordinal), target, context.Packs, CancellationToken.None);

        Assert.Multiple(
            () => Assert.True(packLength - chunks[0].Length > packLength * ChunkStore.RepackThreshold, "The padding is too small to matter."),
            () => Assert.Same(entries, repacked)
        );
    }

    [Fact]
    internal async Task Repack_MostlyDeadPack_MovesItsLiveChunksSealedAgainIntoANewPack()
    {
        using TempDir backup = new();
        var fileOperations = new FileOperationsService();
        var target = this.CreateTarget(null, backup.Path);
        byte[][] contents = [CreateChunk(1), CreateChunk(2), CreateChunk(3), CreateChunk(4)];
        var (pack, chunks) = await WritePackAsync(target, contents);
        var keptPack = await WritePackAsync(target, [CreateChunk(5)]);
        IReadOnlyList<ChunkManifestFileEntry> entries =
        [
            Entry("a.txt", chunks[1]),
            Entry("b.txt", keptPack.Chunks[0], chunks[1]),
            Entry("c.txt", keptPack.Chunks[0]),
        ];
        using var context = CreateContext(fileOperations, backup.Path);

        var repacked = await new ChunkStore(fileOperations, Substitute.For<IChunkingStrategy>())
            .RepackAsync(
                entries,
                new HashSet<string>([pack, keptPack.Name], StringComparer.Ordinal),
                target,
                context.Packs,
                CancellationToken.None
            );
        await context.Packs.CompleteAsync(CancellationToken.None);

        var moved = repacked[0].Chunks[0];
        var newPack = Assert.Single(context.Packs.WrittenPacks);
        var oldBytes = ReadStored(backup.Path, chunks[1]);
        var newBytes = ReadStored(backup.Path, moved);

        Assert.Multiple(
            () => Assert.Equal(chunks[1] with { Pack = moved.Pack, Offset = moved.Offset }, moved),
            () => Assert.Equal(BackupLayout.PackFilePath(target.ChunksDir, moved.Pack), newPack),
            () => Assert.Equal(moved, repacked[1].Chunks[1]),
            () => Assert.Same(entries[2], repacked[2]),
            () => Assert.Equal(keptPack.Chunks[0], repacked[1].Chunks[0]),
            () => Assert.NotEqual(oldBytes, newBytes)
        );
        Assert.Equal(contents[1], Open(target, newBytes, moved));
    }

    [Fact]
    internal async Task Repack_PackWithADamagedLiveChunk_IsLeftWhereItIs()
    {
        using TempDir backup = new();
        var fileOperations = new FileOperationsService();
        var target = this.CreateTarget(null, backup.Path);
        var (pack, chunks) = await WritePackAsync(target, [CreateChunk(1), CreateChunk(2), CreateChunk(3), CreateChunk(4)]);
        var packPath = BackupLayout.PackFilePath(target.ChunksDir, pack);
        var bytes = await File.ReadAllBytesAsync(packPath, TestContext.Current.CancellationToken);
        bytes[chunks[2].Offset + chunks[2].Length - 1] ^= 0x01;
        await File.WriteAllBytesAsync(packPath, bytes, TestContext.Current.CancellationToken);
        IReadOnlyList<ChunkManifestFileEntry> entries = [Entry("a.txt", chunks[0]), Entry("b.txt", chunks[2])];
        using var context = CreateContext(fileOperations, backup.Path);

        var repacked = await new ChunkStore(fileOperations, Substitute.For<IChunkingStrategy>())
            .RepackAsync(entries, new HashSet<string>([pack], StringComparer.Ordinal), target, context.Packs, CancellationToken.None);
        await context.Packs.CompleteAsync(CancellationToken.None);

        Assert.Multiple(
            () => Assert.Same(entries, repacked),
            () => Assert.Empty(context.Packs.WrittenPacks)
        );
    }

    [Fact]
    internal async Task Repack_LiveChunkPastTheEndOfItsPack_LeavesThePackWhereItIs()
    {
        using TempDir backup = new();
        var fileOperations = new FileOperationsService();
        var target = this.CreateTarget(null, backup.Path);
        var (pack, chunks) = await WritePackAsync(target, [CreateChunk(1), CreateChunk(2), CreateChunk(3), CreateChunk(4)]);
        var packPath = BackupLayout.PackFilePath(target.ChunksDir, pack);
        var bytes = await File.ReadAllBytesAsync(packPath, TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(packPath, bytes[..(chunks[3].Offset + 1)], TestContext.Current.CancellationToken);
        IReadOnlyList<ChunkManifestFileEntry> entries = [Entry("a.txt", chunks[3])];
        using var context = CreateContext(fileOperations, backup.Path);

        var repacked = await new ChunkStore(fileOperations, Substitute.For<IChunkingStrategy>())
            .RepackAsync(entries, new HashSet<string>([pack], StringComparer.Ordinal), target, context.Packs, CancellationToken.None);

        Assert.Same(entries, repacked);
    }

    [Fact]
    internal async Task Repack_PackThatCannotBeRead_IsLeftWhereItIs()
    {
        var fileOperations = Substitute.For<IFileOperationsService>();
        var packPath = BackupLayout.PackFilePath(ChunksDir, PackA);
        _ = fileOperations.FileExists(packPath).Returns(true);
        _ = fileOperations.GetFileSize(packPath).Returns(10_000L);
        _ = fileOperations
            .ReadAllBytesBoundedAsync(packPath, Arg.Any<int>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new IOException("unreadable"));
        IReadOnlyList<ChunkManifestFileEntry> entries = [Entry("a.txt", Chunk("c", PackA, 0))];
        using var context = CreateContext(fileOperations);

        var repacked = await new ChunkStore(fileOperations, Substitute.For<IChunkingStrategy>())
            .RepackAsync(entries, new HashSet<string>([PackA], StringComparer.Ordinal), this.CreateTarget(null), context.Packs, CancellationToken.None);

        Assert.Same(entries, repacked);
    }

    [Fact]
    internal async Task Repack_OnlyPacksOfThePreviousManifestThatArePresent_AreConsidered()
    {
        var fileOperations = Substitute.For<IFileOperationsService>();
        _ = fileOperations.FileExists(BackupLayout.PackFilePath(ChunksDir, PackA)).Returns(false);
        IReadOnlyList<ChunkManifestFileEntry> entries =
        [
            Entry("a.txt", Chunk("missing", PackA, 0)),
            Entry("b.txt", Chunk("new", PackB, 0)),
        ];
        using var context = CreateContext(fileOperations);

        var repacked = await new ChunkStore(fileOperations, Substitute.For<IChunkingStrategy>())
            .RepackAsync(entries, new HashSet<string>([PackA], StringComparer.Ordinal), this.CreateTarget(null), context.Packs, CancellationToken.None);

        Assert.Multiple(
            () => Assert.Same(entries, repacked),
            () => _ = fileOperations.DidNotReceive().FileExists(BackupLayout.PackFilePath(ChunksDir, PackB))
        );
    }

    [Fact]
    internal async Task TryPruneBackup_DeletesOnlyTheFilesThisProgramWroteThatTheManifestNoLongerNeeds()
    {
        using TempDir backup = new();
        var chunksDir = backup.Combine(BackupConstants.ChunksDirectoryName);
        var referenced = backup.WriteText(Path.Join(BackupConstants.ChunksDirectoryName, PackA + ".bzc"), "a");
        var unreferenced = backup.WriteText(Path.Join(BackupConstants.ChunksDirectoryName, PackB + ".bzc"), "b");
        var referencedSetAside = backup.WriteText(Path.Join(BackupConstants.ChunksDirectoryName, PackC + ".bzc.corrupt"), "c");
        var unreferencedSetAside = backup.WriteText(Path.Join(BackupConstants.ChunksDirectoryName, PackD + ".bzc.corrupt"), "d");
        var chunksTemporary = backup.WriteText(Path.Join(BackupConstants.ChunksDirectoryName, BackupLayout.NewTemporaryFileName()), "t");
        var rootTemporary = backup.WriteText(BackupLayout.NewTemporaryFileName(), "t");
        var userFile = backup.WriteText(Path.Join(BackupConstants.ChunksDirectoryName, "notes.txt"), "mine");

        var pruned = await new ChunkStore(new FileOperationsService(), Substitute.For<IChunkingStrategy>())
            .TryPruneBackupAsync(backup.Path, chunksDir, [PackA, PackC, PackA], CancellationToken.None);

        Assert.Multiple(
            () => Assert.True(pruned),
            () => Assert.True(File.Exists(referenced)),
            () => Assert.True(File.Exists(referencedSetAside)),
            () => Assert.True(File.Exists(userFile)),
            () => Assert.False(File.Exists(unreferenced)),
            () => Assert.False(File.Exists(unreferencedSetAside)),
            () => Assert.False(File.Exists(chunksTemporary)),
            () => Assert.False(File.Exists(rootTemporary))
        );
    }

    [Fact]
    internal async Task DeleteWrittenPacks_WaitsForThePackWriteInFlightThenDeletesEveryPackAndTheEmptyDirectory()
    {
        using TempDir backup = new();
        var chunksDir = backup.Combine(BackupConstants.ChunksDirectoryName);
        _ = Directory.CreateDirectory(chunksDir);
        var fileOperations = new FileOperationsService();
        using var context = CreateContext(fileOperations, backup.Path);
        _ = await context.Packs.AppendAsync(new byte[BackupConstants.MaximumPackSize - 10], CancellationToken.None);
        _ = await context.Packs.AppendAsync(new byte[100], CancellationToken.None);

        await new ChunkStore(fileOperations, Substitute.For<IChunkingStrategy>())
            .DeleteWrittenPacksAsync(context, chunksDir);

        Assert.Multiple(
            () => Assert.Single(context.Packs.WrittenPacks),
            () => Assert.False(File.Exists(context.Packs.WrittenPacks[0])),
            () => Assert.False(Directory.Exists(chunksDir))
        );
    }

    /// <summary>
    /// Chunks the test file into the given target with no progress reporting.
    /// </summary>
    /// <param name="store">The chunk store under test.</param>
    /// <param name="target">The chunks directory, cipher, and deduplication cache.</param>
    /// <param name="context">The run's chunk slots and pack writer.</param>
    /// <param name="relativePath">The path the file is recorded under, whose extension automatic compression reads.</param>
    /// <returns>The manifest entry the store produces.</returns>
    private static Task<ChunkManifestFileEntry> ChunkAsync(
        ChunkStore store,
        ChunkTarget target,
        ChunkWriteContext context,
        string relativePath = RelativePath
    )
    {
        return store.ChunkAndEncryptFileAsync(
            Path.Join(Path.GetTempPath(), relativePath),
            relativePath,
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
    /// Creates the run context, with a pack writer over the given file system and backup folder.
    /// </summary>
    /// <param name="fileOperations">The file system packs are written with.</param>
    /// <param name="backupRoot">The backup folder, or <see langword="null"/> for the substituted one.</param>
    /// <returns>The context, which the caller disposes.</returns>
    private static ChunkWriteContext CreateContext(IFileOperationsService fileOperations, string? backupRoot = null)
    {
        return new ChunkWriteContext(
            new MemoryBudget(ChunkBudget, ChunkSlots),
            new PackWriter(fileOperations, ChunksDirOf(backupRoot))
        );
    }

    /// <summary>
    /// Creates a chunker that yields the given chunks as the whole file.
    /// </summary>
    /// <param name="chunks">The chunks of the file, in order.</param>
    /// <returns>The substituted chunker.</returns>
    private static IChunkingStrategy ChunkingInto(params byte[][] chunks)
    {
        var chunking = Substitute.For<IChunkingStrategy>();
        _ = chunking
            .ChunkAsync(Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns(_ => Yield(chunks));
        return chunking;
    }

    /// <summary>
    /// Yields chunks one by one.
    /// </summary>
    /// <param name="chunks">The chunks to yield.</param>
    /// <returns>The sequence.</returns>
    private static async IAsyncEnumerable<IMemoryOwner<byte>> Yield(byte[][] chunks)
    {
        foreach (var chunk in chunks)
        {
            await Task.Yield();
            yield return PooledBuffer.CopyOf(chunk);
        }
    }

    /// <summary>
    /// Yields one chunk, then fails the read once that chunk's store has started.
    /// </summary>
    /// <param name="chunk">The chunk read before the failure.</param>
    /// <param name="storeStarted">Completes once the chunk's store has started.</param>
    /// <param name="readFailed">Completed right before the read fails.</param>
    /// <param name="cancellationToken">A token to cancel the enumeration.</param>
    /// <returns>The sequence that fails after its first chunk.</returns>
    private static async IAsyncEnumerable<IMemoryOwner<byte>> FirstChunkThenFailure(
        byte[] chunk,
        Task storeStarted,
        TaskCompletionSource readFailed,
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        yield return PooledBuffer.CopyOf(chunk);
        await storeStarted.WaitAsync(cancellationToken);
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
    /// Builds a chunk reference whose hash is derived from a label, stored uncompressed under
    /// AEGIS-256 at the given place.
    /// </summary>
    /// <param name="label">The text whose digest becomes the chunk hash.</param>
    /// <param name="pack">The pack the chunk is in.</param>
    /// <param name="offset">The chunk's offset in the pack.</param>
    /// <returns>The chunk reference.</returns>
    private static ChunkManifestChunkRef Chunk(string label, string pack, int offset)
    {
        return new ChunkManifestChunkRef(
            Convert.ToBase64String(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(label))),
            10,
            pack,
            offset,
            10 + SealOverhead
        );
    }

    /// <summary>
    /// Builds a file entry whose size is the sum of its chunk sizes.
    /// </summary>
    /// <param name="path">The manifest path of the file.</param>
    /// <param name="chunks">The chunks the file is made of.</param>
    /// <returns>The entry.</returns>
    private static ChunkManifestFileEntry Entry(string path, params ChunkManifestChunkRef[] chunks)
    {
        return new ChunkManifestFileEntry(path, chunks, DateTime.UnixEpoch);
    }

    /// <summary>
    /// Creates a target with an AEGIS-256 cipher under a fixed master key, whose keys are disposed of
    /// once the test ends, and an empty deduplication cache.
    /// </summary>
    /// <param name="compression">
    /// The compressor, with which every chunk is compressed, or <see langword="null"/> to store chunks
    /// uncompressed.
    /// </param>
    /// <param name="backupRoot">The backup folder, or <see langword="null"/> for the substituted one.</param>
    /// <param name="mode">
    /// The compression mode, with the Zstandard compressor, overriding what <paramref name="compression"/> selects.
    /// </param>
    /// <returns>The chunk target.</returns>
    private ChunkTarget CreateTarget(
        ICompressionStrategy? compression,
        string? backupRoot = null,
        CompressionMode? mode = null
    )
    {
        var masterKey = new byte[EncryptionConstants.KeySize / 8];
        Array.Fill(masterKey, (byte)0x5A);
        Aegis256EncryptionStrategy encryption = new();
        Blake2bChunkHashStrategy chunkHash = new();
        var keys = ArchiveKeys.FromMasterKey(masterKey, encryption, chunkHash);
        this.ownedKeys.Add(keys);

        return new ChunkTarget(
            ChunksDirOf(backupRoot),
            ChunkCipherSet.For(keys, encryption, compression ?? new ZstdCompressionStrategy(), chunkHash),
            mode ?? (compression is null ? CompressionMode.None : CompressionMode.Full),
            new ConcurrentDictionary<string, Lazy<Task<ChunkManifestChunkRef>>>(StringComparer.Ordinal)
        );
    }

    /// <summary>
    /// Returns the chunks directory of a backup folder, or the substituted one.
    /// </summary>
    /// <param name="backupRoot">The backup folder, or <see langword="null"/>.</param>
    /// <returns>The chunks directory.</returns>
    private static string ChunksDirOf(string? backupRoot)
    {
        return backupRoot is null ? ChunksDir : Path.Join(backupRoot, BackupConstants.ChunksDirectoryName);
    }

    /// <summary>
    /// Seals chunks and writes them into one pack of the target's chunks directory.
    /// </summary>
    /// <param name="target">The target whose cipher seals the chunks and whose directory receives the pack.</param>
    /// <param name="contents">The plaintext of each chunk.</param>
    /// <returns>The pack's name and the reference of every chunk, in order.</returns>
    private static async Task<(string Name, ChunkManifestChunkRef[] Chunks)> WritePackAsync(ChunkTarget target, byte[][] contents)
    {
        _ = Directory.CreateDirectory(target.ChunksDir);
        using PackWriter packs = new(new FileOperationsService(), target.ChunksDir);
        List<ChunkManifestChunkRef> chunks = [];

        foreach (var content in contents)
        {
            var hash = target.Cipher.Sealer.Hash(content);
            var (stored, compressed) = target.Cipher.Sealer.Seal(content, hash, CompressionPolicy.ForMode(target.Compression));
            using var storedChunk = stored;
            var (pack, offset) = await packs.AppendAsync(stored.Memory, CancellationToken.None);
            chunks.Add(new ChunkManifestChunkRef(Convert.ToBase64String(hash), content.Length, pack, offset, stored.Length, compressed));
        }

        await packs.CompleteAsync(CancellationToken.None);

        return (chunks[0].Pack, [.. chunks]);
    }

    /// <summary>
    /// Reads a chunk's stored bytes from its pack.
    /// </summary>
    /// <param name="backupRoot">The backup folder.</param>
    /// <param name="chunk">The chunk's reference.</param>
    /// <returns>The stored bytes.</returns>
    private static byte[] ReadStored(string backupRoot, ChunkManifestChunkRef chunk)
    {
        var pack = File.ReadAllBytes(BackupLayout.PackFilePath(ChunksDirOf(backupRoot), chunk.Pack));
        return pack[chunk.Offset..(chunk.Offset + chunk.Length)];
    }

    /// <summary>
    /// Opens a chunk's stored bytes and returns its plaintext.
    /// </summary>
    /// <param name="target">The target whose cipher sealed the chunk.</param>
    /// <param name="stored">The stored bytes.</param>
    /// <param name="chunk">The chunk's reference.</param>
    /// <returns>The plaintext.</returns>
    private static byte[] Open(ChunkTarget target, byte[] stored, ChunkManifestChunkRef chunk)
    {
        using var plaintext = target.Cipher.Sealer.Open(
            stored,
            Convert.FromBase64String(chunk.Hash),
            chunk.Size,
            chunk.Compressed
        );
        return plaintext.Span.ToArray();
    }

    /// <summary>
    /// Asserts that every chunk of a run has given its room in the budget back.
    /// </summary>
    /// <param name="context">The run's context.</param>
    private static void AssertBudgetFree(ChunkWriteContext context)
    {
        Assert.Equal(ChunkSlots, context.Chunks.AvailableItems);
        Assert.Equal(ChunkBudget, context.Chunks.AvailableBytes);
    }

    /// <summary>
    /// A compressor whose output, or failure, a test scripts, counting how often it is called.
    /// </summary>
    /// <param name="compress">Returns the bytes a compression writes, or throws.</param>
    private sealed class ScriptedCompression(Func<byte[]> compress) : ICompressionStrategy
    {
        /// <summary>
        /// Gets the number of times <see cref="Compress"/> was called.
        /// </summary>
        public int Calls { get; private set; }

        /// <inheritdoc/>
        public int GetMaximumCompressedLength(int length)
        {
            return Math.Max(length, 64);
        }

        /// <inheritdoc/>
        public int Compress(ReadOnlySpan<byte> source, Span<byte> destination)
        {
            this.Calls++;
            var output = compress();
            output.CopyTo(destination);
            return output.Length;
        }

        /// <inheritdoc/>
        public int Decompress(ReadOnlySpan<byte> source, Span<byte> destination)
        {
            throw new NotSupportedException();
        }
    }
}
