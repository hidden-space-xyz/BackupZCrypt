using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;

using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Engine;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.TestUtilities.Fakes;
using BackupZCrypt.UnitTests.Application.Support;
using BackupZCrypt.UnitTests.Domain.Support;

using NSubstitute;

namespace BackupZCrypt.UnitTests.Application.Engine;

/// <summary>
/// Tests for <see cref="ChunkStore"/>, the write side of a backup folder's chunk store.
/// </summary>
public sealed class ChunkStoreTests : IDisposable
{
    private const int ChunkSize = 1000;

    private static readonly string Backup = TestPaths.Combine("backup");

    private static readonly string ChunksDir = Path.Join(Backup, BackupConstants.ChunksDirectoryName);

    private static readonly string Source = TestPaths.Combine("source");

    private readonly TestCipher cipher = new();

    private readonly InMemoryFileSystem fileSystem = new();

    private readonly FixedSizeChunkingStrategy chunking = new(ChunkSize);

    private readonly ChunkStore store;

    /// <summary>
    /// Initializes a new instance of the <see cref="ChunkStoreTests"/> class with an empty chunks directory.
    /// </summary>
    public ChunkStoreTests()
    {
        _ = this.fileSystem.AddDirectory(ChunksDir);
        this.store = new ChunkStore(this.fileSystem, this.chunking);
    }

    /// <summary>
    /// Wipes the keys the test sealed its chunks with.
    /// </summary>
    public void Dispose()
    {
        this.cipher.Dispose();
    }

    [Fact]
    internal async Task AFileIsSplitIntoChunksStoredOnceEachAndDescribedInOrder()
    {
        var a = DeterministicData.RandomBytes(ChunkSize, 1);
        var b = DeterministicData.RandomBytes(ChunkSize, 2);
        var tail = DeterministicData.RandomBytes(10, 3);
        var path = this.fileSystem.AddFile(Path.Join(Source, "data.bin"), [.. a, .. b, .. a, .. tail]);
        var metadata = new FileMetadata(3010, InMemoryFileSystem.DefaultWriteTime, true, false, 384);
        var progress = new RecordingProgress<BackupStatus>();
        using var context = this.Context();

        var entry = await this.store.ChunkAndEncryptFileAsync(
            path,
            "dir/data.bin",
            metadata,
            this.Target(CompressionMode.None),
            context,
            new ProgressTracker(progress, new Stopwatch(), 1, 3010),
            TestContext.Current.CancellationToken
        );
        await context.Packs.CompleteAsync(TestContext.Current.CancellationToken);

        Assert.Equal("dir/data.bin", entry.OriginalPath);
        Assert.Equal([ChunkSize, ChunkSize, ChunkSize, 10], entry.Chunks.Select(static chunk => chunk.Size));
        Assert.Equal(entry.Chunks[0], entry.Chunks[2]);
        Assert.Equal(3, entry.Chunks.Select(static chunk => chunk.Hash).Distinct().Count());
        Assert.Equal(ManifestFileAttributes.ReadOnly, entry.Attributes);
        Assert.Equal(384, entry.UnixMode);
        Assert.Equal(3010, entry.TotalSize);
        Assert.Equal(3010, progress.Reports[^1].ProcessedBytes);
        Assert.Equal([a, b, a, tail], this.OpenAll(entry));
        Assert.Equal(
            LengthPadding.GetPaddedLength((2 * ChunkSize) + 10 + (3 * this.cipher.Overhead)),
            this.fileSystem.ReadFile(Assert.Single(context.Packs.WrittenPacks)).Length
        );
        AssertFull(context.Chunks);
    }

    [Fact]
    internal async Task AFileIsReadWithoutAStreamBufferThatWouldKeepItsContent()
    {
        var path = Path.Join(Source, "secret.txt");
        var fileOperations = Substitute.For<IFileOperationsService>();
        _ = fileOperations.OpenReadStream(path, Arg.Any<int>()).Returns(new MemoryStream([1, 2, 3]));
        using var context = this.Context();

        _ = await new ChunkStore(fileOperations, this.chunking).ChunkAndEncryptFileAsync(
            path,
            "secret.txt",
            new FileMetadata(3, InMemoryFileSystem.DefaultWriteTime, false, false, null),
            this.Target(CompressionMode.None),
            context,
            Tracker(),
            TestContext.Current.CancellationToken
        );

        _ = fileOperations.Received(1).OpenReadStream(path, 0);
    }

    [Fact]
    internal async Task ContentAnotherFileAlreadyStoredIsNotStoredAgain()
    {
        var shared = DeterministicData.RandomBytes(ChunkSize, 4);
        var first = this.fileSystem.AddFile(Path.Join(Source, "first.bin"), shared);
        var second = this.fileSystem.AddFile(Path.Join(Source, "second.bin"), shared);
        var target = this.Target(CompressionMode.None);
        using var context = this.Context();

        var firstEntry = await this.ChunkAsync(first, "first.bin", target, context);
        var secondEntry = await this.ChunkAsync(second, "second.bin", target, context);
        await context.Packs.CompleteAsync(TestContext.Current.CancellationToken);

        Assert.Equal(firstEntry.Chunks, secondEntry.Chunks);
        Assert.Single(target.StoredChunks);
        Assert.Equal(
            LengthPadding.GetPaddedLength(ChunkSize + this.cipher.Overhead),
            this.fileSystem.ReadFile(Assert.Single(context.Packs.WrittenPacks)).Length
        );
    }

    [Theory]
    [InlineData(CompressionMode.Automatic, "photo.jpg", false)]
    [InlineData(CompressionMode.Automatic, "notes.txt", true)]
    [InlineData(CompressionMode.Full, "photo.jpg", true)]
    [InlineData(CompressionMode.None, "notes.txt", false)]
    internal async Task EachFileIsCompressedAsTheArchivesModeDecidesForIt(CompressionMode mode, string name, bool compressed)
    {
        var path = this.fileSystem.AddFile(Path.Join(Source, name), DeterministicData.CompressibleBytes(2500, 5));
        using var context = this.Context();

        var entry = await this.ChunkAsync(path, name, this.Target(mode), context);
        await context.Packs.CompleteAsync(TestContext.Current.CancellationToken);

        Assert.All(entry.Chunks, chunk => Assert.Equal(compressed, chunk.Compressed));
        Assert.Equal(DeterministicData.CompressibleBytes(2500, 5), this.OpenAll(entry).SelectMany(static chunk => chunk));
    }

    [Fact]
    internal async Task AChunkAnotherFileIsStillStoringIsAwaitedInsteadOfStoredAgain()
    {
        var content = DeterministicData.RandomBytes(500, 6);
        var path = this.fileSystem.AddFile(Path.Join(Source, "late.bin"), content);
        var target = this.Target(CompressionMode.None);
        var inFlight = new TaskCompletionSource<ChunkManifestChunkRef>(TaskCreationOptions.RunContinuationsAsynchronously);
        var expected = new ChunkManifestChunkRef(this.cipher.HashOf(content), 500, "ffffffffffffffffffffffffffffffff", 64, 540);
        _ = target.StoredChunks.TryAdd(expected.Hash, new Lazy<Task<ChunkManifestChunkRef>>(inFlight.Task));
        using var context = this.Context();

        var chunking = this.ChunkAsync(path, "late.bin", target, context);

        Assert.False(chunking.IsCompleted);

        inFlight.SetResult(expected);
        var entry = await chunking;
        await context.Packs.CompleteAsync(TestContext.Current.CancellationToken);

        Assert.Equal([expected], entry.Chunks);
        Assert.Empty(context.Packs.WrittenPacks);
    }

    [Fact]
    internal async Task AnInvalidEntryPathIsRefusedBeforeTheFileIsOpened()
    {
        var path = this.fileSystem.AddFile(Path.Join(Source, "a.bin"), [1]);
        using var context = this.Context();

        _ = await Assert.ThrowsAsync<InvalidDataException>(
            () => this.ChunkAsync(path, "../a.bin", this.Target(CompressionMode.None), context)
        );

        Assert.Equal(0, this.fileSystem.CountOf(FileOperation.OpenRead));
    }

    [Fact]
    internal async Task AFileThatCannotBeOpenedPropagatesTheFailure()
    {
        using var context = this.Context();

        _ = await Assert.ThrowsAsync<FileNotFoundException>(
            () => this.ChunkAsync(Path.Join(Source, "gone.bin"), "gone.bin", this.Target(CompressionMode.None), context)
        );

        AssertFull(context.Chunks);
    }

    [Fact]
    internal async Task AReadFailingPartWayWaitsForTheChunksAlreadyStartedAndGivesBackTheirRoom()
    {
        var path = this.fileSystem.AddFile(Path.Join(Source, "big.bin"), DeterministicData.RandomBytes(5 * ChunkSize, 7));
        this.chunking.FailBeforeChunk = static index => index is 3 ? new IOException("read error") : null;
        var target = this.Target(CompressionMode.None);
        using var context = this.Context();

        var exception = await Assert.ThrowsAsync<IOException>(() => this.ChunkAsync(path, "big.bin", target, context));

        Assert.Equal("read error", exception.Message);
        Assert.Equal(3, target.StoredChunks.Count);
        Assert.All(target.StoredChunks.Values, static stored => Assert.True(stored.Value.IsCompletedSuccessfully));
        AssertFull(context.Chunks);
    }

    [Fact]
    internal async Task AChunkThatFailsToStoreIsForgottenSoALaterFileStoresItAgain()
    {
        var content = DeterministicData.RandomBytes(300, 8);
        var path = this.fileSystem.AddFile(Path.Join(Source, "a.bin"), content);
        var failing = new ChunkSealer(this.cipher.Keys.ChunkEncryptionKey, new FailingEncryption(), TestCrypto.Compression, this.cipher.Keys.ChunkHashKey, TestCrypto.ChunkHash);
        var storedChunks = new ConcurrentDictionary<ChunkHash, Lazy<Task<ChunkManifestChunkRef>>>();
        using var context = this.Context();

        _ = await Assert.ThrowsAsync<CryptographicException>(
            () => this.ChunkAsync(path, "a.bin", new ChunkTarget(ChunksDir, failing, CompressionMode.None, storedChunks), context)
        );

        Assert.Empty(storedChunks);
        AssertFull(context.Chunks);

        var entry = await this.ChunkAsync(path, "a.bin", new ChunkTarget(ChunksDir, this.cipher.Sealer, CompressionMode.None, storedChunks), context);
        await context.Packs.CompleteAsync(TestContext.Current.CancellationToken);

        Assert.Equal([content], this.OpenAll(entry));
    }

    [Fact]
    internal async Task CancellationStopsChunkingAndGivesBackAllRoom()
    {
        var path = this.fileSystem.AddFile(Path.Join(Source, "a.bin"), DeterministicData.RandomBytes(3 * ChunkSize, 9));
        using var context = this.Context();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => this.store.ChunkAndEncryptFileAsync(
                path,
                "a.bin",
                this.fileSystem.MetadataOf(path),
                this.Target(CompressionMode.None),
                context,
                Tracker(),
                cancellation.Token
            )
        );

        AssertFull(context.Chunks);
    }

    [Fact]
    internal async Task AFileCancelledWhileWaitingForRoomLeavesTheBudgetAsItFoundIt()
    {
        var path = this.fileSystem.AddFile(Path.Join(Source, "a.bin"), DeterministicData.RandomBytes(ChunkSize, 10));
        using var context = new ChunkWriteContext(new MemoryBudget(1 << 20, 1), new PackWriter(this.fileSystem, ChunksDir));
        Assert.True(context.Chunks.TryAcquire(1));
        using var cancellation = new CancellationTokenSource();

        var chunking = this.store.ChunkAndEncryptFileAsync(
            path,
            "a.bin",
            this.fileSystem.MetadataOf(path),
            this.Target(CompressionMode.None),
            context,
            Tracker(),
            cancellation.Token
        );

        Assert.False(chunking.IsCompleted);

        await cancellation.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => chunking);
        Assert.Equal(0, context.Chunks.AvailableItems);
        context.Chunks.Release(1);
        AssertFull(context.Chunks);
    }

    [Fact]
    internal async Task TheCacheOfAnUpdateHoldsEveryRecordedChunkOnceAsAlreadyStored()
    {
        var first = Chunk(1, offset: 0);
        var second = Chunk(2, offset: 200);

        var cache = ChunkStore.BuildStoredChunkCache([Entry("a", first, second), Entry("b", second, first), Entry("c")]);

        Assert.Equal(2, cache.Count);
        Assert.Same(first, await cache[first.Hash].Value);
        Assert.Same(second, await cache[second.Hash].Value);
    }

    [Fact]
    internal async Task RecordedChunksWhosePackCannotServeThemAreDroppedFromTheCache()
    {
        var plaintexts = Enumerable.Range(10, 3).Select(static seed => DeterministicData.RandomBytes(200, seed)).ToArray();
        var good = await this.StorePackAsync(plaintexts);
        var missing = Chunk(20) with { Pack = "11111111111111111111111111111111" };
        var linked = await this.StorePackAsync(DeterministicData.RandomBytes(200, 21));
        var truncated = await this.StorePackAsync(DeterministicData.RandomBytes(200, 22));
        var unreadable = await this.StorePackAsync(DeterministicData.RandomBytes(200, 23));
        var implausible = good[2] with { Hash = Chunk(24).Hash, Length = good[2].Length - 1 };
        this.fileSystem.MarkReparsePoint(PackPath(linked[0]));
        this.fileSystem.WriteFile(PackPath(truncated[0]), this.fileSystem.ReadFile(PackPath(truncated[0]))[..100]);
        var unreadablePath = PackPath(unreadable[0]);
        this.fileSystem.Fault = (operation, path) => operation is FileOperation.GetSize && path == unreadablePath ? new IOException("bad") : null;
        IReadOnlyList<ChunkManifestFileEntry> files =
        [
            Entry("a", good[0], good[1], missing),
            Entry("b", good[2], linked[0], truncated[0], unreadable[0], implausible),
        ];
        var cache = ChunkStore.BuildStoredChunkCache(files);

        this.store.RemoveUnavailableStoredChunks(cache, files, ChunksDir, this.cipher.Sealer);

        Assert.Equal(
            good.Select(static chunk => chunk.Hash.ToString()).Order(StringComparer.Ordinal),
            cache.Keys.Select(static hash => hash.ToString()).Order(StringComparer.Ordinal)
        );
        Assert.Equal(1, this.fileSystem.CountOf(FileOperation.GetSize, PackPath(good[0])));
    }

    [Fact]
    internal void AnEntryIsPointedAtTheLocationsTheRunStoredItsChunksAt()
    {
        var kept = Chunk(1);
        var moved = Chunk(2);
        var relocated = moved with { Pack = "22222222222222222222222222222222", Offset = 4096 };
        var pending = Chunk(3);
        var failed = Chunk(4);
        var cache = new ConcurrentDictionary<ChunkHash, Lazy<Task<ChunkManifestChunkRef>>>()
        {
            [kept.Hash] = new(Task.FromResult(kept)),
            [moved.Hash] = new(Task.FromResult(relocated)),
            [pending.Hash] = new(static () => Task.FromResult(Chunk(9))),
            [failed.Hash] = new(Task.FromException<ChunkManifestChunkRef>(new IOException())),
        };
        var entry = Entry("a", kept, moved, pending, failed, Chunk(5));

        var updated = ChunkStore.WithStoredLocations(entry, cache);

        Assert.Equal([kept, relocated, pending, failed, Chunk(5)], updated.Chunks);
        Assert.False(cache[pending.Hash].IsValueCreated);
    }

    [Fact]
    internal void AnEntryWhoseLocationsAllAgreeIsReturnedAsItIs()
    {
        var chunk = Chunk(1);
        var cache = new ConcurrentDictionary<ChunkHash, Lazy<Task<ChunkManifestChunkRef>>>()
        {
            [chunk.Hash] = new(Task.FromResult(chunk with { })),
        };
        var entry = Entry("a", chunk);

        Assert.Same(entry, ChunkStore.WithStoredLocations(entry, cache));
    }

    [Fact]
    internal async Task PacksThatAreMostlyDeadAreRewrittenWithTheirLiveChunksSealedAfresh()
    {
        var plaintexts = Enumerable.Range(30, 10).Select(static seed => DeterministicData.RandomBytes(ChunkSize, seed)).ToArray();
        var old = await this.StorePackAsync(plaintexts);
        var oldPack = this.fileSystem.ReadFile(PackPath(old[0]));
        IReadOnlyList<ChunkManifestFileEntry> entries = [Entry("live.bin", old[3]), Entry("other.bin")];
        using var context = this.Context();

        var rewritten = await this.store.RepackAsync(
            entries,
            new HashSet<string>([old[0].Pack]),
            this.Target(CompressionMode.None),
            context.Packs,
            TestContext.Current.CancellationToken
        );
        await context.Packs.CompleteAsync(TestContext.Current.CancellationToken);

        var moved = Assert.Single(rewritten[0].Chunks);
        Assert.Same(entries[1], rewritten[1]);
        Assert.NotEqual(old[3].Pack, moved.Pack);
        Assert.Equal(old[3] with { Pack = moved.Pack, Offset = moved.Offset }, moved);
        var newPack = this.fileSystem.ReadFile(PackPath(moved));
        Assert.NotEqual(
            oldPack.AsSpan(old[3].Offset, old[3].Length).ToArray(),
            newPack.AsSpan(moved.Offset, moved.Length).ToArray()
        );
        Assert.Equal([plaintexts[3]], this.OpenAll(rewritten[0]));
    }

    [Fact]
    internal async Task PacksWithFewDeadBytesAreLeftAlone()
    {
        var plaintexts = Enumerable.Range(40, 10).Select(static seed => DeterministicData.RandomBytes(ChunkSize, seed)).ToArray();
        var old = await this.StorePackAsync(plaintexts);
        IReadOnlyList<ChunkManifestFileEntry> entries = [Entry("live.bin", [.. old.Take(9)])];
        using var context = this.Context();

        var rewritten = await this.store.RepackAsync(
            entries,
            new HashSet<string>([old[0].Pack]),
            this.Target(CompressionMode.None),
            context.Packs,
            TestContext.Current.CancellationToken
        );

        Assert.Same(entries, rewritten);
        Assert.Equal(0, this.fileSystem.CountOf(FileOperation.ReadAll));
    }

    [Fact]
    internal async Task TheMostWastefulPacksAreRewrittenFirstUntilTheTargetIsReached()
    {
        var wasteful = await this.StorePackAsync([.. Enumerable.Range(50, 10).Select(static seed => DeterministicData.RandomBytes(ChunkSize, seed))]);
        var healthy = await this.StorePackAsync([.. Enumerable.Range(60, 40).Select(static seed => DeterministicData.RandomBytes(ChunkSize, seed))]);
        IReadOnlyList<ChunkManifestFileEntry> entries = [Entry("a.bin", wasteful[0]), Entry("b.bin", [.. healthy.Take(38)])];
        using var context = this.Context();

        var rewritten = await this.store.RepackAsync(
            entries,
            new HashSet<string>([wasteful[0].Pack, healthy[0].Pack]),
            this.Target(CompressionMode.None),
            context.Packs,
            TestContext.Current.CancellationToken
        );

        Assert.NotEqual(wasteful[0].Pack, Assert.Single(rewritten[0].Chunks).Pack);
        Assert.Same(entries[1], rewritten[1]);
        Assert.Equal(1, this.fileSystem.CountOf(FileOperation.ReadAll));
    }

    [Fact]
    internal async Task RewritingStopsBeforeThePackThatWouldMoveMoreLiveBytesThanOneUpdateMay()
    {
        var entries = await this.StoreHalfDeadAndHealthyPacksAsync();
        using var context = this.Context();

        var rewritten = await this.RepackAsync(entries, context);

        Assert.Equal(4, this.fileSystem.CountOf(FileOperation.ReadAll));
        Assert.All(rewritten.Take(4), entry => Assert.Equal(context.Packs.WrittenPacks, entry.Chunks.Select(PackPath).Distinct()));
        Assert.All(Enumerable.Range(4, 16), index => Assert.Same(entries[index], rewritten[index]));
        Assert.InRange(
            rewritten.Take(4).SelectMany(static entry => entry.Chunks).Sum(static chunk => (long)chunk.Length),
            1,
            (long)(this.PackBytes(entries) * ChunkStore.RepackBudget)
        );
    }

    [Fact]
    internal async Task OnePackIsRewrittenEvenWhenItsLiveBytesAloneExceedWhatOneUpdateMayMove()
    {
        IReadOnlyList<ChunkManifestFileEntry> entries =
        [
            Entry("a.bin", [.. (await this.StoreRandomPackAsync(seed: 1000)).Take(5)]),
            Entry("b.bin", [.. (await this.StoreRandomPackAsync(seed: 1010)).Take(5)]),
        ];
        using var context = this.Context();

        var rewritten = await this.RepackAsync(entries, context);

        Assert.Equal(1, this.fileSystem.CountOf(FileOperation.ReadAll));
        Assert.All(rewritten[0].Chunks, chunk => Assert.Equal(Assert.Single(context.Packs.WrittenPacks), PackPath(chunk)));
        Assert.Same(entries[1], rewritten[1]);
        Assert.True(entries[0].Chunks.Sum(static chunk => (long)chunk.Length) > this.PackBytes(entries) * ChunkStore.RepackBudget);
    }

    [Fact]
    internal async Task APackThatCannotBeReadDoesNotKeepTheNextOneFromBeingRewritten()
    {
        var unreadable = await this.StoreRandomPackAsync(seed: 1020);
        var readable = await this.StoreRandomPackAsync(seed: 1030);
        IReadOnlyList<ChunkManifestFileEntry> entries =
        [
            Entry("a.bin", [.. unreadable.Take(4)]),
            Entry("b.bin", [.. readable.Take(5)]),
        ];
        var unreadablePath = PackPath(unreadable[0]);
        this.fileSystem.Fault = (operation, path) =>
            operation is FileOperation.ReadAll && path == unreadablePath ? new IOException("bad") : null;
        using var context = this.Context();

        var rewritten = await this.RepackAsync(entries, context);

        Assert.Same(entries[0], rewritten[0]);
        Assert.All(rewritten[1].Chunks, chunk => Assert.Equal(Assert.Single(context.Packs.WrittenPacks), PackPath(chunk)));
    }

    [Fact]
    internal async Task RepeatedUpdatesBringTheDeadBytesDownToTheTargetAndThenRewriteNothing()
    {
        var entries = await this.StoreHalfDeadAndHealthyPacksAsync();
        List<int> packsRead = [];

        for (var update = 0; update < 3; update++)
        {
            using var context = this.Context();
            var readBefore = this.fileSystem.CountOf(FileOperation.ReadAll);
            entries = await this.RepackAsync(entries, context);
            packsRead.Add(this.fileSystem.CountOf(FileOperation.ReadAll) - readBefore);
        }

        Assert.Equal([4, 3, 0], packsRead);
        Assert.InRange(this.DeadBytes(entries), 0, (long)(this.PackBytes(entries) * ChunkStore.RepackTarget));
    }

    [Theory]
    [InlineData("unreadable")]
    [InlineData("tampered")]
    [InlineData("truncated")]
    [InlineData("missing")]
    [InlineData("foreign")]
    internal async Task APackThatCannotBeRewrittenSafelyKeepsItsChunksWhereTheyAre(string problem)
    {
        var old = await this.StorePackAsync([.. Enumerable.Range(70, 10).Select(static seed => DeterministicData.RandomBytes(ChunkSize, seed))]);
        var packPath = PackPath(old[0]);
        var bytes = this.fileSystem.ReadFile(packPath);
        IReadOnlyList<ChunkManifestFileEntry> entries = [Entry("a.bin", old[0], old[5])];
        IReadOnlySet<string> previous = new HashSet<string>([old[0].Pack]);

        switch (problem)
        {
            case "unreadable":
                this.fileSystem.Fault = (operation, _) => operation is FileOperation.ReadAll ? new IOException("bad") : null;
                break;
            case "tampered":
                bytes[old[5].Offset + 3] ^= 0x10;
                this.fileSystem.WriteFile(packPath, bytes);
                break;
            case "truncated":
                this.fileSystem.WriteFile(packPath, bytes[..(old[5].Offset + 10)]);
                break;
            case "missing":
                this.fileSystem.DeleteFile(packPath);
                break;
            default:
                previous = new HashSet<string>(["33333333333333333333333333333333"]);
                break;
        }

        using var context = this.Context();

        var rewritten = await this.store.RepackAsync(entries, previous, this.Target(CompressionMode.None), context.Packs, TestContext.Current.CancellationToken);
        await context.Packs.CompleteAsync(TestContext.Current.CancellationToken);

        Assert.Same(entries, rewritten);
        Assert.Empty(context.Packs.WrittenPacks);
    }

    [Fact]
    internal async Task PruningDeletesOnlyWhatThePublishedBackupNoLongerNeeds()
    {
        const string referenced = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        const string referencedUpper = "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
        const string orphan = "cccccccccccccccccccccccccccccccc";
        const string temporary = ".0123456789abcdef01234567.tmp";
        _ = this.fileSystem.AddFile(Path.Join(Backup, BackupConstants.ManifestFileName), [1]);
        _ = this.fileSystem.AddFile(Path.Join(Backup, temporary), [1]);
        _ = this.fileSystem.AddFile(Path.Join(Backup, "user-notes.txt"), [1]);
        _ = this.fileSystem.AddFile(Path.Join(ChunksDir, referenced + ".bzc"), [1]);
        _ = this.fileSystem.AddFile(Path.Join(ChunksDir, referencedUpper + ".bzc"), [1]);
        _ = this.fileSystem.AddFile(Path.Join(ChunksDir, orphan + ".bzc"), [1]);
        _ = this.fileSystem.AddFile(Path.Join(ChunksDir, referenced + ".bzc.corrupt"), [1]);
        _ = this.fileSystem.AddFile(Path.Join(ChunksDir, orphan + ".bzc.corrupt"), [1]);
        _ = this.fileSystem.AddFile(Path.Join(ChunksDir, temporary), [1]);
        _ = this.fileSystem.AddFile(Path.Join(ChunksDir, "readme.txt"), [1]);

        var pruned = await this.store.TryPruneBackupAsync(
            Backup,
            ChunksDir,
            [referenced, referenced, referencedUpper.ToLowerInvariant()],
            TestContext.Current.CancellationToken
        );

        Assert.True(pruned);
        Assert.Equal([BackupConstants.ManifestFileName, "user-notes.txt"], this.fileSystem.FileNamesIn(Backup));
        Assert.Equal(
            [referencedUpper + ".bzc", referenced + ".bzc", referenced + ".bzc.corrupt", "readme.txt"],
            this.fileSystem.FileNamesIn(ChunksDir)
        );
    }

    [Fact]
    internal async Task AFileThatCannotBeDeletedIsLeftBehindWhileTheRestArePruned()
    {
        var stuck = this.fileSystem.AddFile(Path.Join(ChunksDir, "dddddddddddddddddddddddddddddddd.bzc"), [1]);
        _ = this.fileSystem.AddFile(Path.Join(ChunksDir, "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee.bzc"), [1]);
        this.fileSystem.Fault = (operation, path) => operation is FileOperation.DeleteFile && path == stuck ? new IOException("in use") : null;

        var pruned = await this.store.TryPruneBackupAsync(Backup, ChunksDir, [], TestContext.Current.CancellationToken);

        Assert.False(pruned);
        Assert.Equal(["dddddddddddddddddddddddddddddddd.bzc"], this.fileSystem.FileNamesIn(ChunksDir));
    }

    [Fact]
    internal async Task PruningABackupWithoutChunksRemovesOnlyItsTemporaryFiles()
    {
        var fileSystem = new InMemoryFileSystem();
        _ = fileSystem.AddFile(Path.Join(Backup, ".0123456789abcdef01234567.tmp"), [1]);
        var store = new ChunkStore(fileSystem, this.chunking);

        var pruned = await store.TryPruneBackupAsync(Backup, ChunksDir, [], TestContext.Current.CancellationToken);

        Assert.True(pruned);
        Assert.Empty(fileSystem.FileNamesIn(Backup));
    }

    [Fact]
    internal async Task PruningThatCannotListTheBackupReportsFailure()
    {
        this.fileSystem.Fault = (operation, _) => operation is FileOperation.List ? new UnauthorizedAccessException() : null;

        Assert.False(await this.store.TryPruneBackupAsync(Backup, ChunksDir, [], TestContext.Current.CancellationToken));
    }

    [Fact]
    internal async Task PreparingABackupCreatesItsFolderAndChunksDirectory()
    {
        var fileSystem = new InMemoryFileSystem();
        var store = new ChunkStore(fileSystem, this.chunking);

        var chunksDir = await store.PrepareChunksDirectoryAsync(Backup, TestContext.Current.CancellationToken);

        Assert.Equal(ChunksDir, chunksDir);
        Assert.True(fileSystem.DirectoryExists(ChunksDir));
    }

    [Fact]
    internal async Task AChunksDirectoryThatIsALinkIsRefused()
    {
        this.fileSystem.MarkReparsePoint(ChunksDir);

        _ = await Assert.ThrowsAsync<InvalidDataException>(
            () => this.store.PrepareChunksDirectoryAsync(Backup, TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    internal async Task AFailedRunDeletesEveryPackItWroteAndTheChunksDirectoryItLeftEmpty()
    {
        using var context = this.Context();
        _ = await context.Packs.AppendAsync(new byte[BackupConstants.MaximumPackSize], TestContext.Current.CancellationToken);
        _ = await context.Packs.AppendAsync(new byte[10], TestContext.Current.CancellationToken);
        await context.Packs.CompleteAsync(TestContext.Current.CancellationToken);

        await this.store.DeleteWrittenPacksAsync(context, ChunksDir);

        Assert.Equal(2, this.fileSystem.CountOf(FileOperation.DeleteFile));
        Assert.False(this.fileSystem.DirectoryExists(ChunksDir));
    }

    [Fact]
    internal async Task AChunksDirectoryThatCannotBeRemovedAfterAFailedRunIsLeftQuietly()
    {
        using var context = this.Context();
        _ = await context.Packs.AppendAsync(new byte[10], TestContext.Current.CancellationToken);
        await context.Packs.CompleteAsync(TestContext.Current.CancellationToken);
        this.fileSystem.Fault = (operation, _) => operation is FileOperation.DeleteDirectory ? new IOException("in use") : null;

        await this.store.DeleteWrittenPacksAsync(context, ChunksDir);

        Assert.Empty(this.fileSystem.FileNamesIn(ChunksDir));
        Assert.True(this.fileSystem.DirectoryExists(ChunksDir));
    }

    [Fact]
    internal async Task AChunksDirectoryHoldingPacksOfThePreviousBackupIsKept()
    {
        _ = this.fileSystem.AddFile(Path.Join(ChunksDir, "ffffffffffffffffffffffffffffffff.bzc"), [1]);
        using var context = this.Context();
        _ = await context.Packs.AppendAsync(new byte[10], TestContext.Current.CancellationToken);
        await context.Packs.CompleteAsync(TestContext.Current.CancellationToken);

        await this.store.DeleteWrittenPacksAsync(context, ChunksDir);

        Assert.Equal(["ffffffffffffffffffffffffffffffff.bzc"], this.fileSystem.FileNamesIn(ChunksDir));
    }

    [Fact]
    internal async Task APackStillBeingWrittenWhenTheRunFailsIsDeletedOnceItLands()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        this.fileSystem.BeforePublish = async _ =>
        {
            started.TrySetResult();
            await release.Task;
        };
        using var context = this.Context();
        _ = await context.Packs.AppendAsync(new byte[BackupConstants.MaximumPackSize], TestContext.Current.CancellationToken);
        _ = await context.Packs.AppendAsync(new byte[1], TestContext.Current.CancellationToken);
        await started.Task;

        var deleting = this.store.DeleteWrittenPacksAsync(context, ChunksDir);

        Assert.False(deleting.IsCompleted);

        release.SetResult();
        await deleting;

        Assert.Empty(this.fileSystem.FileNamesIn(ChunksDir));
    }

    private ChunkWriteContext Context()
    {
        return new ChunkWriteContext(new MemoryBudget(1 << 20, 8), new PackWriter(this.fileSystem, ChunksDir));
    }

    private static ProgressTracker Tracker()
    {
        return new ProgressTracker(null, new Stopwatch(), 1, long.MaxValue);
    }

    private static void AssertFull(MemoryBudget budget)
    {
        Assert.Equal(budget.Capacity, budget.AvailableBytes);
        Assert.Equal(budget.Items, budget.AvailableItems);
    }

    private static ChunkManifestChunkRef Chunk(byte seed, int offset = 0)
    {
        return new ChunkManifestChunkRef(
            ChunkHash.FromBytes(Enumerable.Repeat(seed, EncryptionConstants.ChunkHashSize).ToArray()),
            100,
            "00000000000000000000000000000001",
            offset,
            140
        );
    }

    private static ChunkManifestFileEntry Entry(string path, params ChunkManifestChunkRef[] chunks)
    {
        return new ChunkManifestFileEntry(path, chunks, InMemoryFileSystem.DefaultWriteTime);
    }

    private static string PackPath(ChunkManifestChunkRef chunk)
    {
        return BackupLayout.PackFilePath(ChunksDir, chunk.Pack);
    }

    private ChunkTarget Target(CompressionMode mode)
    {
        return new ChunkTarget(
            ChunksDir,
            this.cipher.Sealer,
            mode,
            new ConcurrentDictionary<ChunkHash, Lazy<Task<ChunkManifestChunkRef>>>()
        );
    }

    private Task<ChunkManifestFileEntry> ChunkAsync(string path, string relativePath, ChunkTarget target, ChunkWriteContext context)
    {
        return this.store.ChunkAndEncryptFileAsync(
            path,
            relativePath,
            this.fileSystem.FileExists(path) ? this.fileSystem.MetadataOf(path) : new FileMetadata(0, default, false, false, null),
            target,
            context,
            Tracker(),
            TestContext.Current.CancellationToken
        );
    }

    private async Task<List<ChunkManifestChunkRef>> StorePackAsync(params byte[][] plaintexts)
    {
        using var writer = new PackWriter(this.fileSystem, ChunksDir);
        List<ChunkManifestChunkRef> refs = [];

        foreach (var plaintext in plaintexts)
        {
            var stored = this.cipher.Seal(plaintext, ChunkCompression.Never, out var compressed);
            var (pack, offset) = await writer.AppendAsync(stored, TestContext.Current.CancellationToken);
            refs.Add(new ChunkManifestChunkRef(this.cipher.HashOf(plaintext), plaintext.Length, pack, offset, stored.Length, compressed));
        }

        await writer.CompleteAsync(TestContext.Current.CancellationToken);
        return refs;
    }

    private Task<List<ChunkManifestChunkRef>> StoreRandomPackAsync(int seed)
    {
        return this.StorePackAsync([.. Enumerable.Range(seed, 10).Select(static chunk => DeterministicData.RandomBytes(ChunkSize, chunk))]);
    }

    private async Task<IReadOnlyList<ChunkManifestFileEntry>> StoreHalfDeadAndHealthyPacksAsync()
    {
        List<ChunkManifestFileEntry> entries = [];

        for (var pack = 0; pack < 20; pack++)
        {
            var chunks = await this.StoreRandomPackAsync(seed: 2000 + (pack * 10));
            entries.Add(Entry($"file{pack:00}.bin", [.. chunks.Take(pack < 8 ? 5 : 10)]));
        }

        return entries;
    }

    private async Task<IReadOnlyList<ChunkManifestFileEntry>> RepackAsync(
        IReadOnlyList<ChunkManifestFileEntry> entries,
        ChunkWriteContext context
    )
    {
        var rewritten = await this.store.RepackAsync(
            entries,
            entries.SelectMany(static entry => entry.Chunks).Select(static chunk => chunk.Pack).ToHashSet(StringComparer.Ordinal),
            this.Target(CompressionMode.None),
            context.Packs,
            TestContext.Current.CancellationToken
        );
        await context.Packs.CompleteAsync(TestContext.Current.CancellationToken);
        return rewritten;
    }

    private long PackBytes(IReadOnlyList<ChunkManifestFileEntry> entries)
    {
        return entries
            .SelectMany(static entry => entry.Chunks)
            .Select(PackPath)
            .Distinct()
            .Sum(path => this.fileSystem.ReadFile(path).LongLength);
    }

    private long DeadBytes(IReadOnlyList<ChunkManifestFileEntry> entries)
    {
        return entries
            .SelectMany(static entry => entry.Chunks)
            .GroupBy(PackPath)
            .Sum(pack =>
                this.fileSystem.ReadFile(pack.Key).LongLength
                - LengthPadding.GetPaddedLength(pack.Sum(static chunk => chunk.Length))
            );
    }

    private List<byte[]> OpenAll(ChunkManifestFileEntry entry)
    {
        return
        [
            .. entry.Chunks.Select(chunk =>
            {
                var pack = this.fileSystem.ReadFile(PackPath(chunk));
                var hash = chunk.Hash.ToArray();
                using var plaintext = this.cipher.Sealer.Open(pack.AsSpan(chunk.Offset, chunk.Length), hash, chunk.Size, chunk.Compressed);
                return plaintext.Span.ToArray();
            }),
        ];
    }

    /// <summary>
    /// A cipher that fails to encrypt every chunk.
    /// </summary>
    private sealed class FailingEncryption : IEncryptionAlgorithmStrategy
    {
        public EncryptionAlgorithm Id => EncryptionAlgorithm.XChaCha20Poly1305;

        public IEncryptionKey ExpandKey(ReadOnlySpan<byte> masterKey, ReadOnlySpan<byte> context)
        {
            throw new NotSupportedException();
        }

        public void EncryptChunk(
            ReadOnlySpan<byte> plaintext,
            IEncryptionKey key,
            ReadOnlySpan<byte> nonce,
            ReadOnlySpan<byte> associatedData,
            Span<byte> destination
        )
        {
            throw new CryptographicException("seal failed");
        }

        public void DecryptChunk(
            ReadOnlySpan<byte> ciphertext,
            IEncryptionKey key,
            ReadOnlySpan<byte> nonce,
            ReadOnlySpan<byte> associatedData,
            Span<byte> destination
        )
        {
            throw new NotSupportedException();
        }
    }
}
