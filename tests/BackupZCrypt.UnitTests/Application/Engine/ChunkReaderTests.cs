using System.Diagnostics;
using System.Security.Cryptography;

using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Engine;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.TestUtilities.Fakes;
using BackupZCrypt.UnitTests.Application.Support;

using NSubstitute;

namespace BackupZCrypt.UnitTests.Application.Engine;

/// <summary>
/// Tests for <see cref="ChunkReader"/>.
/// </summary>
public sealed class ChunkReaderTests : IDisposable
{
    private const string Pack = "0123456789abcdef0123456789abcdef";

    private static readonly string Chunks = TestPaths.Combine("backup", "chunks");

    private static readonly string PackPath = BackupLayout.PackFilePath(Chunks, Pack);

    private static readonly byte[][] Plaintexts =
    [
        DeterministicData.CompressibleBytes(3000, 1),
        DeterministicData.RandomBytes(2000, 2),
        DeterministicData.CompressibleBytes(1000, 3),
    ];

    private readonly TestCipher cipher = new();

    private readonly InMemoryFileSystem fileSystem = new();

    private readonly List<ChunkManifestChunkRef> refs = [];

    private readonly byte[] packBytes;

    /// <summary>
    /// Initializes a new instance of the <see cref="ChunkReaderTests"/> class with one pack of three chunks.
    /// </summary>
    public ChunkReaderTests()
    {
        using var pack = new MemoryStream();

        for (var index = 0; index < Plaintexts.Length; index++)
        {
            var compression = index is 1 ? ChunkCompression.Never : ChunkCompression.Always;
            var stored = this.cipher.Seal(Plaintexts[index], compression, out var compressed);
            this.refs.Add(
                new ChunkManifestChunkRef(
                    this.cipher.HashOf(Plaintexts[index]),
                    Plaintexts[index].Length,
                    Pack,
                    (int)pack.Length,
                    stored.Length,
                    compressed
                )
            );
            pack.Write(stored);
        }

        this.packBytes = pack.ToArray();
        _ = this.fileSystem.AddFile(PackPath, this.packBytes);
    }

    /// <summary>
    /// Wipes the keys the test sealed its chunks with.
    /// </summary>
    public void Dispose()
    {
        this.cipher.Dispose();
    }

    [Fact]
    internal async Task EveryChunkOpensToItsPlaintext()
    {
        using var reader = this.Reader();

        for (var index = 0; index < Plaintexts.Length; index++)
        {
            using var plaintext = await reader.OpenChunkAsync(this.refs[index], null, TestContext.Current.CancellationToken);

            Assert.Equal(Plaintexts[index], plaintext.Span.ToArray());
        }

        Assert.Equal(1, this.fileSystem.CountOf(FileOperation.OpenRandomAccess));
    }

    [Fact]
    internal async Task AChunkReadInSmallPiecesStillOpens()
    {
        var fileOperations = Substitute.For<IFileOperationsService>();
        _ = fileOperations.FileExists(PackPath).Returns(true);
        _ = fileOperations.OpenRandomAccess(PackPath).Returns(new TricklingFile(this.packBytes, this.packBytes.Length, 7));
        using var reader = new ChunkReader(fileOperations, Chunks, this.cipher.Sealer);

        using var plaintext = await reader.OpenChunkAsync(this.refs[1], null, TestContext.Current.CancellationToken);

        Assert.Equal(Plaintexts[1], plaintext.Span.ToArray());
    }

    [Fact]
    internal async Task APackThatEndsEarlierThanItsLengthSaidIsNotReportedAsDamaged()
    {
        var fileOperations = Substitute.For<IFileOperationsService>();
        _ = fileOperations.FileExists(PackPath).Returns(true);
        _ = fileOperations.OpenRandomAccess(PackPath).Returns(new TricklingFile(this.packBytes[..100], this.packBytes.Length, 64));
        using var reader = new ChunkReader(fileOperations, Chunks, this.cipher.Sealer);
        List<string> damaged = [];

        _ = await Assert.ThrowsAsync<EndOfStreamException>(
            () => reader.OpenChunkAsync(this.refs[0], (pack, _) => damaged.Add(pack), TestContext.Current.CancellationToken)
        );

        Assert.Empty(damaged);
    }

    [Fact]
    internal async Task ARunReadInSmallPiecesHoldsTheStoredBytesOfItsChunks()
    {
        var fileOperations = Substitute.For<IFileOperationsService>();
        _ = fileOperations.FileExists(PackPath).Returns(true);
        _ = fileOperations.OpenRandomAccess(PackPath).Returns(new TricklingFile(this.packBytes, this.packBytes.Length, 7));
        using var reader = new ChunkReader(fileOperations, Chunks, this.cipher.Sealer);
        var run = this.RunFrom(1);

        using var stored = await reader.TryReadRunAsync(run, TestContext.Current.CancellationToken);
        Assert.NotNull(stored);
        using var plaintext = await reader.OpenChunkAsync(
            this.refs[2],
            stored.Memory[(this.refs[2].Offset - run.Offset)..],
            null,
            TestContext.Current.CancellationToken
        );

        Assert.Equal(this.packBytes[this.refs[1].Offset..], stored.Span.ToArray());
        Assert.Equal(Plaintexts[2], plaintext.Span.ToArray());
    }

    [Fact]
    internal async Task ARunThatCannotBeReadWholeIsReportedAsNotRead()
    {
        var fileOperations = Substitute.For<IFileOperationsService>();
        _ = fileOperations.FileExists(PackPath).Returns(false, true);
        _ = fileOperations.OpenRandomAccess(PackPath).Returns(new TricklingFile(this.packBytes[..^1], this.packBytes.Length, 1 << 20));
        using var reader = new ChunkReader(fileOperations, Chunks, this.cipher.Sealer);

        Assert.Null(await reader.TryReadRunAsync(this.RunFrom(0), TestContext.Current.CancellationToken));
        Assert.Null(await reader.TryReadRunAsync(this.RunFrom(0), TestContext.Current.CancellationToken));
    }

    [Fact]
    internal async Task ACancelledReadOfARunIsNotMistakenForAnUnreadablePack()
    {
        using var reader = this.Reader();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.TryReadRunAsync(this.RunFrom(0), cancellation.Token));
    }

    [Fact]
    internal async Task AnImpossibleStoredLengthIsRefusedBeforeThePackIsOpened()
    {
        using var reader = this.Reader();
        List<string> damaged = [];

        _ = await Assert.ThrowsAsync<InvalidDataException>(
            () => reader.OpenChunkAsync(this.refs[1] with { Length = this.refs[1].Length + 1 }, (pack, _) => damaged.Add(pack), TestContext.Current.CancellationToken)
        );

        Assert.Empty(damaged);
        Assert.Equal(0, this.fileSystem.CountOf(FileOperation.OpenRandomAccess));
    }

    [Fact]
    internal async Task AMissingPackIsReportedAsAMissingChunkAndNotAsDamage()
    {
        using var reader = this.Reader();
        List<string> damaged = [];

        _ = await Assert.ThrowsAsync<MissingChunkException>(
            () => reader.OpenChunkAsync(this.refs[0] with { Pack = "ffffffffffffffffffffffffffffffff" }, (pack, _) => damaged.Add(pack), TestContext.Current.CancellationToken)
        );

        Assert.Empty(damaged);
    }

    [Fact]
    internal async Task AChunkPastTheEndOfItsPackIsReportedAsDamaged()
    {
        this.fileSystem.WriteFile(PackPath, this.packBytes[..^1]);
        using var reader = this.Reader();
        List<(string Pack, ChunkHash Hash)> damaged = [];

        _ = await Assert.ThrowsAsync<InvalidDataException>(
            () => reader.OpenChunkAsync(this.refs[2], (pack, hash) => damaged.Add((pack, hash)), TestContext.Current.CancellationToken)
        );

        Assert.Equal([(PackPath, this.refs[2].Hash)], damaged);
    }

    [Fact]
    internal async Task ATamperedChunkInASetAsidePackIsReportedUnderThePacksOwnName()
    {
        var tampered = this.packBytes.ToArray();
        tampered[this.refs[1].Offset + 10] ^= 0x40;
        this.fileSystem.DeleteFile(PackPath);
        _ = this.fileSystem.AddFile(PackPath + BackupConstants.QuarantineExtension, tampered);
        using var reader = this.Reader();
        List<(string Pack, ChunkHash Hash)> damaged = [];

        _ = await Assert.ThrowsAsync<CryptographicException>(
            () => reader.OpenChunkAsync(this.refs[1], (pack, hash) => damaged.Add((pack, hash)), TestContext.Current.CancellationToken)
        );
        using var intact = await reader.OpenChunkAsync(this.refs[0], null, TestContext.Current.CancellationToken);

        Assert.Equal([(PackPath, this.refs[1].Hash)], damaged);
        Assert.Equal(Plaintexts[0], intact.Span.ToArray());
    }

    [Fact]
    internal async Task AFileIsWrittenChunkByChunkInOrderAndGivesBackItsRoom()
    {
        using var reader = this.Reader();
        using var destination = new MemoryStream();
        var progress = new RecordingProgress<BackupStatus>();
        var budget = new MemoryBudget(1 << 20, 8);

        await reader.ReadFileAsync(
            Entry(this.refs[0], this.refs[1], this.refs[2], this.refs[0]),
            destination,
            Tracker(progress),
            budget,
            TestContext.Current.CancellationToken
        );

        Assert.Equal([.. Plaintexts[0], .. Plaintexts[1], .. Plaintexts[2], .. Plaintexts[0]], destination.ToArray());
        Assert.Equal([3000L, 5000L, 6000L, 9000L], progress.Reports.Select(static status => status.ProcessedBytes));
        AssertFull(budget);
    }

    [Theory]
    [InlineData(1L << 20, 1)]
    [InlineData(2500, 8)]
    internal async Task AFileHoldingAllTheRoomWritesItsOwnChunksToMakeMore(long capacity, int items)
    {
        using var reader = this.Reader();
        using var destination = new MemoryStream();
        var budget = new MemoryBudget(capacity, items);

        await reader.ReadFileAsync(
            Entry(this.refs[0], this.refs[1], this.refs[2]),
            destination,
            Tracker(null),
            budget,
            TestContext.Current.CancellationToken
        );

        Assert.Equal([.. Plaintexts[0], .. Plaintexts[1], .. Plaintexts[2]], destination.ToArray());
        AssertFull(budget);
    }

    [Fact]
    internal async Task AFileWaitsForRoomAnotherFileHolds()
    {
        using var reader = this.Reader();
        using var destination = new MemoryStream();
        var budget = new MemoryBudget(1 << 20, 1);
        Assert.True(budget.TryAcquire(1));

        var reading = reader.ReadFileAsync(Entry(this.refs[2]), destination, Tracker(null), budget, TestContext.Current.CancellationToken);

        Assert.False(reading.IsCompleted);
        Assert.Equal(0, destination.Length);

        budget.Release(1);
        await reading;

        Assert.Equal(Plaintexts[2], destination.ToArray());
        AssertFull(budget);
    }

    [Fact]
    internal async Task AFailingChunkStopsTheFileAfterTheChunksBeforeItAndGivesBackAllRoom()
    {
        var tampered = this.packBytes.ToArray();
        tampered[this.refs[1].Offset + 5] ^= 0x01;
        tampered[this.refs[2].Offset + 5] ^= 0x01;
        this.fileSystem.WriteFile(PackPath, tampered);
        using var reader = this.Reader();
        using var destination = new MemoryStream();
        var budget = new MemoryBudget(1 << 20, 8);

        _ = await Assert.ThrowsAsync<CryptographicException>(
            () => reader.ReadFileAsync(
                Entry(this.refs[0], this.refs[1], this.refs[2]),
                destination,
                Tracker(null),
                budget,
                TestContext.Current.CancellationToken
            )
        );

        Assert.Equal(Plaintexts[0], destination.ToArray());
        AssertFull(budget);
    }

    [Fact]
    internal async Task ACancelledReadGivesBackAllRoom()
    {
        using var reader = this.Reader();
        using var destination = new MemoryStream();
        var budget = new MemoryBudget(1 << 20, 8);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => reader.ReadFileAsync(Entry(this.refs[0], this.refs[1]), destination, Tracker(null), budget, cancellation.Token)
        );

        Assert.Equal(0, destination.Length);
        AssertFull(budget);
    }

    [Fact]
    internal async Task AnEntryWithAMalformedPathIsRefusedBeforeAnyChunkIsRead()
    {
        using var reader = this.Reader();
        using var destination = new MemoryStream();

        _ = await Assert.ThrowsAsync<InvalidDataException>(
            () => reader.ReadFileAsync(
                Entry(this.refs[0]) with { OriginalPath = "../escape.txt" },
                destination,
                Tracker(null),
                new MemoryBudget(1 << 20, 8),
                TestContext.Current.CancellationToken
            )
        );

        Assert.Equal(0, this.fileSystem.CountOf(FileOperation.OpenRandomAccess));
    }

    [Fact]
    internal async Task DisposingTheReaderClosesThePacksItHeldOpen()
    {
        var reader = this.Reader();
        using (await reader.OpenChunkAsync(this.refs[0], null, TestContext.Current.CancellationToken))
        {
            Assert.False(this.fileSystem.RandomAccessFiles[0].IsDisposed);
        }

        reader.Dispose();

        Assert.True(Assert.Single(this.fileSystem.RandomAccessFiles).IsDisposed);
    }

    private static ChunkManifestFileEntry Entry(params ChunkManifestChunkRef[] chunks)
    {
        return new ChunkManifestFileEntry("dir/file.bin", chunks, InMemoryFileSystem.DefaultWriteTime);
    }

    private static ProgressTracker Tracker(IProgress<BackupStatus>? progress)
    {
        return new ProgressTracker(progress, new Stopwatch(), 1, 1 << 20);
    }

    private static void AssertFull(MemoryBudget budget)
    {
        Assert.Equal(budget.Capacity, budget.AvailableBytes);
        Assert.Equal(budget.Items, budget.AvailableItems);
    }

    private ChunkRun RunFrom(int first)
    {
        var offset = this.refs[first].Offset;
        return new ChunkRun(Pack, offset, this.packBytes.Length - offset, 3000, [.. Enumerable.Range(first, this.refs.Count - first)]);
    }

    private ChunkReader Reader()
    {
        return new ChunkReader(this.fileSystem, Chunks, this.cipher.Sealer);
    }

    /// <summary>
    /// A random-access file that returns only a few bytes per read and can report a length other than its own.
    /// </summary>
    /// <param name="content">The bytes the file really holds.</param>
    /// <param name="length">The length the file reports.</param>
    /// <param name="maximumRead">The most bytes one read returns.</param>
    private sealed class TricklingFile(byte[] content, long length, int maximumRead) : IRandomAccessFile
    {
        public long Length => length;

        public ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken cancellationToken)
        {
            if (offset >= content.Length)
            {
                return ValueTask.FromResult(0);
            }

            var count = (int)Math.Min(Math.Min(buffer.Length, maximumRead), content.Length - offset);
            content.AsMemory((int)offset, count).CopyTo(buffer);
            return ValueTask.FromResult(count);
        }

        public void Dispose()
        {
        }
    }
}
