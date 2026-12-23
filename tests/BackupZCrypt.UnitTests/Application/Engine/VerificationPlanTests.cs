using BackupZCrypt.Application.Engine;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.UnitTests.Application.Engine;

/// <summary>
/// Tests for <see cref="VerificationPlan"/>.
/// </summary>
public sealed class VerificationPlanTests
{
    private static readonly ChunkManifestChunkRef A = Chunk(0xA, 10, "pack2", 0);

    private static readonly ChunkManifestChunkRef B = Chunk(0xB, 20, "pack1", 50);

    private static readonly ChunkManifestChunkRef C = Chunk(0xC, 30, "pack1", 0);

    private static readonly ChunkManifestChunkRef D = Chunk(0xD, 40, "pack2", 100);

    [Fact]
    internal void EachDistinctChunkIsPlannedOnceInFirstSeenOrder()
    {
        var plan = VerificationPlan.For([File("one", A, B, A), File("two", B, C)]);

        Assert.Equal([A, B, C], plan.Chunks);
        Assert.Equal(60, plan.TotalBytes);
    }

    [Fact]
    internal void ChunksAreGroupedByPackInNameOrderAndReadInOffsetOrder()
    {
        var plan = VerificationPlan.For([File("one", A, B), File("two", D, C)]);

        Assert.Equal(2, plan.Packs.Count);
        Assert.Equal([C, B], plan.Packs[0].Select(index => plan.Chunks[index]));
        Assert.Equal([A, D], plan.Packs[1].Select(index => plan.Chunks[index]));
    }

    [Fact]
    internal void NeighbouringChunksOfAPackAreReadInOneRunFromTheFirstToTheEndOfTheLast()
    {
        var first = Chunk(1, 10, "pack", 100);
        var largest = Chunk(2, 30, "pack", 150);
        var last = Chunk(3, 20, "pack", 220);

        var run = Assert.Single(RunsOf(first, largest, last));

        Assert.Equal("pack", run.Pack);
        Assert.Equal(100, run.Offset);
        Assert.Equal(220 + 60 - 100, run.Length);
        Assert.Equal(30, run.LargestChunk);
        Assert.Equal([0, 1, 2], run.Chunks);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(VerificationPlan.MaximumRunGap, 1)]
    [InlineData(VerificationPlan.MaximumRunGap + 1, 2)]
    internal void ARunContinuesOnlyOverASmallGap(int gap, int runs)
    {
        var first = Chunk(1, 10, "pack", 0);
        var second = Chunk(2, 20, "pack", first.Length + gap);

        Assert.Equal(runs, RunsOf(first, second).Count);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    internal void ARunNeverSpansMoreThanItsLimit(int excess, int runs)
    {
        const int half = (VerificationPlan.MaximumRunLength / 2) - 40;
        var first = Chunk(1, half, "pack", 0);
        var second = Chunk(2, half + excess, "pack", first.Length);

        var planned = RunsOf(first, second);

        Assert.Equal(runs, planned.Count);
        Assert.Equal([0, 1], planned.SelectMany(static run => run.Chunks));
        Assert.All(planned, static run => Assert.InRange(run.Length, 1, VerificationPlan.MaximumRunLength));
    }

    [Fact]
    internal void AChunkLongerThanTheLimitIsARunOfItsOwn()
    {
        var before = Chunk(1, 10, "pack", 0);
        var oversized = Chunk(2, BackupConstants.MaximumChunkSize, "pack", before.Length);
        var after = Chunk(3, 20, "pack", oversized.Offset + oversized.Length);

        var runs = RunsOf(before, oversized, after);

        Assert.Equal([[0], [1], [2]], runs.Select(static run => run.Chunks));
        Assert.Equal([before.Length, oversized.Length, after.Length], runs.Select(static run => run.Length));
        Assert.Equal([10, BackupConstants.MaximumChunkSize, 20], runs.Select(static run => run.LargestChunk));
        Assert.Equal([0, oversized.Offset, after.Offset], runs.Select(static run => run.Offset));
    }

    [Fact]
    internal void FilesWithoutChunksAreCountedAsEmpty()
    {
        var plan = VerificationPlan.For([File("empty-1"), File("one", A), File("empty-2")]);

        Assert.Equal(2, plan.EmptyFileCount);
        Assert.Equal(10, plan.TotalBytes);
    }

    [Fact]
    internal void AFileIsVerifiedOnceWhenItsLastDistinctChunkOpens()
    {
        var plan = VerificationPlan.For([File("one", A, B, A)]);
        var verified = 0;

        plan.Record(IndexOf(plan, A), null, () => verified++);
        Assert.Equal(0, verified);

        plan.Record(IndexOf(plan, B), null, () => verified++);

        Assert.Equal(1, verified);
        Assert.Null(plan.FirstFailureOf(0));
    }

    [Fact]
    internal void AChunkSharedByFilesVerifiesEveryFileItCompletes()
    {
        var plan = VerificationPlan.For([File("one", A), File("two", B, A), File("three", A)]);
        List<string> verified = [];

        plan.Record(IndexOf(plan, A), null, () => verified.Add("A"));

        Assert.Equal(["A", "A"], verified);

        plan.Record(IndexOf(plan, B), null, () => verified.Add("B"));

        Assert.Equal(["A", "A", "B"], verified);
    }

    [Fact]
    internal void AFailedChunkKeepsEveryFileHoldingItFromBeingVerified()
    {
        var plan = VerificationPlan.For([File("one", A, B), File("two", B), File("three", C)]);
        var failure = new InvalidDataException("damaged");
        var verified = 0;

        plan.Record(IndexOf(plan, B), failure, () => verified++);
        plan.Record(IndexOf(plan, A), null, () => verified++);
        plan.Record(IndexOf(plan, C), null, () => verified++);

        Assert.Equal(1, verified);
        Assert.Same(failure, plan.FirstFailureOf(0));
        Assert.Same(failure, plan.FirstFailureOf(1));
        Assert.Null(plan.FirstFailureOf(2));
    }

    [Fact]
    internal void TheFirstFailureIsTheOneEarliestInTheFileNotTheFirstRecorded()
    {
        var plan = VerificationPlan.For([File("one", A, B, C)]);
        var late = new InvalidDataException("C");
        var early = new IOException("A");

        plan.Record(IndexOf(plan, C), late, static () => { });
        plan.Record(IndexOf(plan, A), early, static () => { });
        plan.Record(IndexOf(plan, B), null, static () => { });

        Assert.Same(early, plan.FirstFailureOf(0));
    }

    [Fact]
    internal void ConcurrentRecordsVerifyEveryIntactFileExactlyOnce()
    {
        var chunks = Enumerable.Range(0, 200).Select(index => Chunk((byte)index, 1, "pack" + (index % 7), index)).ToList();
        var files = Enumerable.Range(0, 100).Select(index => File("f" + index, chunks[index], chunks[index + 1], chunks[199 - index])).ToList();
        var plan = VerificationPlan.For(files);
        var verified = 0;

        Parallel.For(0, plan.Chunks.Count, index => plan.Record(index, null, () => Interlocked.Increment(ref verified)));

        Assert.Equal(100, verified);
    }

    [Fact]
    internal void MissingArgumentsAreRejected()
    {
        var plan = VerificationPlan.For([File("one", A)]);

        _ = Assert.Throws<ArgumentNullException>(() => VerificationPlan.For(null!));
        _ = Assert.Throws<ArgumentNullException>(() => plan.Record(0, null, null!));
    }

    private static List<ChunkRun> RunsOf(params ChunkManifestChunkRef[] chunks)
    {
        var plan = VerificationPlan.For([File("one", chunks)]);

        return [.. plan.RunsOf(Assert.Single(plan.Packs))];
    }

    private static int IndexOf(VerificationPlan plan, ChunkManifestChunkRef chunk)
    {
        return plan.Chunks.ToList().IndexOf(chunk);
    }

    private static ChunkManifestChunkRef Chunk(byte seed, int size, string pack, int offset)
    {
        return new ChunkManifestChunkRef(
            ChunkHash.FromBytes(Enumerable.Repeat(seed, EncryptionConstants.ChunkHashSize).ToArray()),
            size,
            pack,
            offset,
            size + 40
        );
    }

    private static ChunkManifestFileEntry File(string path, params ChunkManifestChunkRef[] chunks)
    {
        return new ChunkManifestFileEntry(path, chunks, DateTime.UnixEpoch);
    }
}
