using System.Diagnostics;
using System.Security.Cryptography;

using BackupZCrypt.Application.Engine;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Infrastructure.Algorithms.Compression;
using BackupZCrypt.Infrastructure.Algorithms.Encryption;
using BackupZCrypt.Infrastructure.Algorithms.Hashing;
using BackupZCrypt.Test.Common;

using NSubstitute;

namespace BackupZCrypt.Test.Unit.Application.Engine;

/// <summary>
/// Unit tests for <see cref="ChunkReader"/>: which failures to read a chunk blame its pack, that the
/// chunks of a pack share one open handle, and that a file's chunks are read ahead of the one being
/// written while every one is written in order and gives its room in the budget back on every path.
/// </summary>
public sealed class ChunkReaderTests : IDisposable
{
    /// <summary>
    /// The chunks directory the substituted file system serves packs from.
    /// </summary>
    private static readonly string ChunksDir = Path.Join(Path.GetTempPath(), "bzc-chunk-reader-tests");

    /// <summary>
    /// The name of the pack the chunks in these tests are stored in.
    /// </summary>
    private const string PackName = "0123456789abcdef0123456789abcdef";

    /// <summary>
    /// The path of the pack under its own name.
    /// </summary>
    private static readonly string PackPath = BackupLayout.PackFilePath(ChunksDir, PackName);

    /// <summary>
    /// The keys the helpers created for the test, disposed of once it ends.
    /// </summary>
    private readonly List<ArchiveKeys> ownedKeys = [];

    /// <summary>
    /// The cipher every chunk in these tests is sealed and opened with.
    /// </summary>
    private readonly ChunkCipherSet cipher;

    /// <summary>
    /// Initializes a new instance of the <see cref="ChunkReaderTests"/> class.
    /// </summary>
    public ChunkReaderTests()
    {
        var masterKey = new byte[EncryptionConstants.KeySize / 8];
        Array.Fill(masterKey, (byte)0x3C);
        Aegis256EncryptionStrategy encryption = new();
        Blake2bChunkHashStrategy chunkHash = new();
        var keys = ArchiveKeys.FromMasterKey(masterKey, encryption, chunkHash);
        this.ownedKeys.Add(keys);
        this.cipher = ChunkCipherSet.For(keys, encryption, new ZstdCompressionStrategy(), chunkHash);
    }

    /// <summary>
    /// Disposes of every key the test created.
    /// </summary>
    public void Dispose()
    {
        foreach (var keys in this.ownedKeys)
        {
            keys.Dispose();
        }
    }

    [Fact]
    internal async Task OpenChunk_PackSetAsideByVerification_ReadsTheChunkFromTheSetAsideFile()
    {
        var (pack, chunks) = this.Pack(offset: 7, "chunk reader content"u8.ToArray());
        var fileOperations = Substitute.For<IFileOperationsService>();
        _ = fileOperations.FileExists(PackPath + BackupConstants.QuarantineExtension).Returns(true);
        _ = fileOperations.OpenRandomAccess(PackPath + BackupConstants.QuarantineExtension).Returns(_ => new MemoryRandomAccessFile(pack));
        using var reader = this.Reader(fileOperations);

        using var plaintext = await reader.OpenChunkAsync(chunks[0], null, TestContext.Current.CancellationToken);

        Assert.Equal("chunk reader content"u8.ToArray(), plaintext.Span.ToArray());
    }

    [Fact]
    internal async Task OpenChunk_NeitherThePackNorASetAsideCopy_ReportsTheChunkMissingWithoutBlamingThePack()
    {
        var (_, chunks) = this.Pack(offset: 0, [1, 2, 3]);
        var fileOperations = Substitute.For<IFileOperationsService>();
        List<string> damaged = [];
        using var reader = this.Reader(fileOperations);

        _ = await Assert.ThrowsAsync<MissingChunkException>(
            () => reader.OpenChunkAsync(chunks[0], (pack, _) => damaged.Add(pack), TestContext.Current.CancellationToken)
        );

        Assert.Empty(damaged);
    }

    [Fact]
    internal async Task OpenChunk_ChunkRecordedWithAnImpossibleLength_IsRefusedBeforeReadingAndNotBlamedOnThePack()
    {
        var (_, chunks) = this.Pack(offset: 0, [1, 2, 3]);
        var fileOperations = Substitute.For<IFileOperationsService>();
        List<string> damaged = [];
        using var reader = this.Reader(fileOperations);

        _ = await Assert.ThrowsAsync<InvalidDataException>(
            () => reader.OpenChunkAsync(
                chunks[0] with { Length = chunks[0].Length + 1 },
                (pack, _) => damaged.Add(pack),
                TestContext.Current.CancellationToken
            )
        );

        Assert.Multiple(
            () => Assert.Empty(damaged),
            () => _ = fileOperations.DidNotReceiveWithAnyArgs().OpenRandomAccess(default!)
        );
    }

    [Fact]
    internal async Task OpenChunk_PackTooShortToHoldTheChunk_IsBlamedOnThePack()
    {
        var (pack, chunks) = this.Pack(offset: 0, [1, 2, 3]);
        var fileOperations = ServingPack(() => new MemoryRandomAccessFile(pack, pack.Length - 1));
        List<(string Pack, string Hash)> damaged = [];
        using var reader = this.Reader(fileOperations);

        _ = await Assert.ThrowsAsync<InvalidDataException>(
            () => reader.OpenChunkAsync(chunks[0], (path, hash) => damaged.Add((path, hash)), TestContext.Current.CancellationToken)
        );

        Assert.Equal([(PackPath, chunks[0].Hash)], damaged);
    }

    [Fact]
    internal async Task OpenChunk_PackThatShrinksWhileItIsRead_FailsWithoutBlamingThePack()
    {
        var (pack, chunks) = this.Pack(offset: 0, [1, 2, 3]);
        var fileOperations = ServingPack(() => new MemoryRandomAccessFile(pack[..^1], pack.Length));
        List<string> damaged = [];
        using var reader = this.Reader(fileOperations);

        _ = await Assert.ThrowsAsync<EndOfStreamException>(
            () => reader.OpenChunkAsync(chunks[0], (path, _) => damaged.Add(path), TestContext.Current.CancellationToken)
        );

        Assert.Empty(damaged);
    }

    [Fact]
    internal async Task OpenChunk_TamperedChunk_IsBlamedOnThePack()
    {
        var (pack, chunks) = this.Pack(offset: 0, [1, 2, 3]);
        pack[chunks[0].Length - 1] ^= 0x01;
        var fileOperations = ServingPack(() => new MemoryRandomAccessFile(pack));
        List<string> damaged = [];
        using var reader = this.Reader(fileOperations);

        _ = await Assert.ThrowsAnyAsync<CryptographicException>(
            () => reader.OpenChunkAsync(chunks[0], (path, _) => damaged.Add(path), TestContext.Current.CancellationToken)
        );

        Assert.Equal([PackPath], damaged);
    }

    [Fact]
    internal async Task OpenChunk_ChunksOfOnePack_AreReadThroughOneOpenHandle()
    {
        var (pack, chunks) = this.Pack(offset: 0, [1], [2, 2], [3, 3, 3]);
        MemoryRandomAccessFile file = new(pack);
        var fileOperations = ServingPack(() => file);
        var reader = this.Reader(fileOperations);

        foreach (var chunk in chunks)
        {
            using var plaintext = await reader.OpenChunkAsync(chunk, null, TestContext.Current.CancellationToken);
        }

        reader.Dispose();

        Assert.Multiple(
            () => _ = fileOperations.Received(1).OpenRandomAccess(PackPath),
            () => _ = fileOperations.Received(1).FileExists(PackPath),
            () => Assert.Equal(3, file.Reads),
            () => Assert.True(file.IsDisposed)
        );
    }

    [Fact]
    internal async Task ReadFile_ChunksReadAheadWithinATinyBudget_AreWrittenInFileOrderAndGiveTheirRoomBack()
    {
        byte[][] contents = [[1, 1], [2, 2, 2], [3], [4, 4, 4, 4], [5, 5]];
        var (pack, chunks) = this.Pack(offset: 0, contents);
        using var reader = this.Reader(ServingPack(() => new MemoryRandomAccessFile(pack)));
        MemoryBudget budget = new(4, 2);
        await using MemoryStream destination = new();

        await reader.ReadFileAsync(Entry(chunks), destination, Tracker(), budget, TestContext.Current.CancellationToken);

        Assert.Multiple(
            () => Assert.Equal(contents.SelectMany(static content => content), destination.ToArray()),
            () => Assert.Equal(4, budget.AvailableBytes),
            () => Assert.Equal(2, budget.AvailableItems)
        );
    }

    [Fact]
    internal async Task ReadFile_ChunkThatFails_DiscardsTheChunksReadAheadAndGivesTheirRoomBack()
    {
        byte[][] contents = [[1, 1], [2, 2, 2], [3], [4, 4, 4, 4]];
        var (pack, chunks) = this.Pack(offset: 0, contents);
        pack[chunks[1].Offset + chunks[1].Length - 1] ^= 0x01;
        pack[chunks[2].Offset + chunks[2].Length - 1] ^= 0x01;
        using var reader = this.Reader(ServingPack(() => new MemoryRandomAccessFile(pack)));
        MemoryBudget budget = new(1024, 8);
        await using MemoryStream destination = new();

        _ = await Assert.ThrowsAnyAsync<CryptographicException>(
            () => reader.ReadFileAsync(Entry(chunks), destination, Tracker(), budget, TestContext.Current.CancellationToken)
        );

        Assert.Multiple(
            () => Assert.Equal([1, 1], destination.ToArray()),
            () => Assert.Equal(1024, budget.AvailableBytes),
            () => Assert.Equal(8, budget.AvailableItems)
        );
    }

    [Fact]
    internal async Task ReadFile_CancelledWhileWaitingForRoom_GivesBackEverythingItHeld()
    {
        var (pack, chunks) = this.Pack(offset: 0, [1], [2]);
        using var reader = this.Reader(ServingPack(() => new MemoryRandomAccessFile(pack)));
        MemoryBudget budget = new(16, 1);
        Assert.True(budget.TryAcquire(1));
        using CancellationTokenSource cancellation = new();

        var reading = reader.ReadFileAsync(Entry(chunks), Stream.Null, Tracker(), budget, cancellation.Token);
        await cancellation.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);
        budget.Release(1);

        Assert.Multiple(
            () => Assert.Equal(16, budget.AvailableBytes),
            () => Assert.Equal(1, budget.AvailableItems)
        );
    }

    [Fact]
    internal async Task ReadFile_ManyFilesSharingABudgetForOneChunk_AllComplete()
    {
        byte[][] contents = [[1, 1], [2, 2], [3, 3], [4, 4]];
        var (pack, chunks) = this.Pack(offset: 0, contents);
        using var reader = this.Reader(ServingPack(() => new MemoryRandomAccessFile(pack)));
        MemoryBudget budget = new(2, 1);

        var files = Enumerable
            .Range(0, 8)
            .Select(_ => Task.Run(async () =>
            {
                await using MemoryStream destination = new();
                await reader.ReadFileAsync(Entry(chunks), destination, Tracker(), budget, TestContext.Current.CancellationToken);
                return destination.ToArray();
            }))
            .ToArray();
        var finished = await Task.WhenAll(files).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.All(finished, written => Assert.Equal(contents.SelectMany(static content => content), written));
    }

    [Fact]
    internal async Task ReadFile_EntryWithAMalformedPath_IsRefusedBeforeAnyChunkIsRead()
    {
        var fileOperations = Substitute.For<IFileOperationsService>();
        using var reader = this.Reader(fileOperations);

        _ = await Assert.ThrowsAsync<InvalidDataException>(
            () => reader.ReadFileAsync(
                new ChunkManifestFileEntry("../escape.txt", [], DateTime.UnixEpoch),
                Stream.Null,
                Tracker(),
                new MemoryBudget(16, 1),
                TestContext.Current.CancellationToken
            )
        );

        _ = fileOperations.DidNotReceiveWithAnyArgs().OpenRandomAccess(default!);
    }

    /// <summary>
    /// Creates a file system that serves a pack file under its own name, opening a new one each time.
    /// </summary>
    /// <param name="open">Opens the pack file.</param>
    /// <returns>The substituted file system.</returns>
    private static IFileOperationsService ServingPack(Func<IRandomAccessFile> open)
    {
        var fileOperations = Substitute.For<IFileOperationsService>();
        _ = fileOperations.FileExists(PackPath).Returns(true);
        _ = fileOperations.OpenRandomAccess(PackPath).Returns(_ => open());
        return fileOperations;
    }

    /// <summary>
    /// Builds a file entry made of the given chunks.
    /// </summary>
    /// <param name="chunks">The chunks, in file order.</param>
    /// <returns>The entry.</returns>
    private static ChunkManifestFileEntry Entry(IReadOnlyList<ChunkManifestChunkRef> chunks)
    {
        return new ChunkManifestFileEntry("file.txt", chunks, DateTime.UnixEpoch);
    }

    /// <summary>
    /// Creates a progress tracker that reports nowhere.
    /// </summary>
    /// <returns>The tracker.</returns>
    private static ProgressTracker Tracker()
    {
        return new ProgressTracker(null, Stopwatch.StartNew(), 1, 0);
    }

    /// <summary>
    /// Creates a reader of the test pack directory over the given file system.
    /// </summary>
    /// <param name="fileOperations">The file system packs are opened with.</param>
    /// <returns>The reader, which the caller disposes.</returns>
    private ChunkReader Reader(IFileOperationsService fileOperations)
    {
        return new ChunkReader(fileOperations, ChunksDir, this.cipher);
    }

    /// <summary>
    /// Seals chunks uncompressed and lays them out one after another in a pack, after a number of
    /// leading bytes.
    /// </summary>
    /// <param name="offset">The number of bytes in front of the first chunk.</param>
    /// <param name="contents">The plaintext of each chunk.</param>
    /// <returns>The pack's bytes and the reference of every chunk, in order.</returns>
    private (byte[] Pack, ChunkManifestChunkRef[] Chunks) Pack(int offset, params byte[][] contents)
    {
        List<byte> pack = [.. new byte[offset]];
        List<ChunkManifestChunkRef> chunks = [];

        foreach (var content in contents)
        {
            var hash = this.cipher.Sealer.Hash(content);
            var (stored, _) = this.cipher.Sealer.Seal(content, hash, ChunkCompression.Never);

            using (stored)
            {
                chunks.Add(new ChunkManifestChunkRef(Convert.ToBase64String(hash), content.Length, PackName, pack.Count, stored.Length));
                pack.AddRange(stored.Span.ToArray());
            }
        }

        return ([.. pack], [.. chunks]);
    }
}
