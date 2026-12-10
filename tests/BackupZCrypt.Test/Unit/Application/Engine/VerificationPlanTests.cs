using BackupZCrypt.Application.Engine;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Test.Unit.Application.Engine;

/// <summary>
/// Unit tests for <see cref="VerificationPlan"/>: every distinct chunk is checked once, grouped by its
/// pack in offset order, and a file is intact exactly when every chunk it lists opened.
/// </summary>
public sealed class VerificationPlanTests
{
    /// <summary>
    /// The name of the first pack the chunks in these tests are stored in.
    /// </summary>
    private const string PackA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    /// <summary>
    /// The name of the second pack the chunks in these tests are stored in.
    /// </summary>
    private const string PackB = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    [Fact]
    internal void For_ChunksSharedByFiles_ListsEachChunkOnceGroupedByPackInOffsetOrder()
    {
        var shared = Chunk("shared", PackA, 200, 10);
        var first = Chunk("first", PackA, 0, 20);
        var second = Chunk("second", PackB, 0, 30);

        var plan = VerificationPlan.For(
            [
                Entry("a.txt", shared, first),
                Entry("b.txt", shared, second, shared),
                Entry("empty.txt"),
            ]
        );

        Assert.Multiple(
            () => Assert.Equal([shared, first, second], plan.Chunks),
            () => Assert.Equal([[1, 0], [2]], plan.Packs.Select(static pack => pack.ToArray())),
            () => Assert.Equal(60, plan.TotalBytes),
            () => Assert.Equal(1, plan.EmptyFileCount)
        );
    }

    [Fact]
    internal void Record_EveryChunkOfAFileOpened_ReportsTheFileOnceAtItsLastChunk()
    {
        var shared = Chunk("shared", PackA, 0, 10);
        var own = Chunk("own", PackA, 100, 10);
        var plan = VerificationPlan.For([Entry("a.txt", shared, own, shared), Entry("b.txt", shared)]);
        List<string> verified = [];

        plan.Record(0, null, () => verified.Add("after shared"));
        plan.Record(1, null, () => verified.Add("after own"));

        Assert.Multiple(
            () => Assert.Equal(["after shared", "after own"], verified),
            () => Assert.Null(plan.FirstFailureOf(0)),
            () => Assert.Null(plan.FirstFailureOf(1))
        );
    }

    [Fact]
    internal void Record_AChunkThatFailed_ReportsNoFileHoldingItAndNamesTheFirstFailureInFileOrder()
    {
        var first = Chunk("first", PackA, 0, 10);
        var second = Chunk("second", PackB, 0, 10);
        var plan = VerificationPlan.For([Entry("a.txt", first, second), Entry("b.txt", second)]);
        InvalidDataException firstFailure = new("first");
        InvalidDataException secondFailure = new("second");
        var verified = 0;

        plan.Record(1, secondFailure, () => verified++);
        plan.Record(0, firstFailure, () => verified++);

        Assert.Multiple(
            () => Assert.Equal(0, verified),
            () => Assert.Same(firstFailure, plan.FirstFailureOf(0)),
            () => Assert.Same(secondFailure, plan.FirstFailureOf(1))
        );
    }

    [Fact]
    internal void Record_NullCallback_IsRefused()
    {
        var plan = VerificationPlan.For([Entry("a.txt", Chunk("a", PackA, 0, 10))]);

        _ = Assert.Throws<ArgumentNullException>(() => plan.Record(0, null, null!));
    }

    [Fact]
    internal void For_NullFiles_IsRefused()
    {
        _ = Assert.Throws<ArgumentNullException>(() => VerificationPlan.For(null!));
    }

    /// <summary>
    /// Builds a chunk reference whose hash is derived from a label.
    /// </summary>
    /// <param name="label">The text whose digest becomes the chunk hash.</param>
    /// <param name="pack">The pack the chunk is in.</param>
    /// <param name="offset">The chunk's offset in the pack.</param>
    /// <param name="size">The chunk's plaintext size.</param>
    /// <returns>The chunk reference.</returns>
    private static ChunkManifestChunkRef Chunk(string label, string pack, int offset, int size)
    {
        return new ChunkManifestChunkRef(
            Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(label))),
            size,
            pack,
            offset,
            size + 64
        );
    }

    /// <summary>
    /// Builds a file entry made of the given chunks.
    /// </summary>
    /// <param name="path">The manifest path of the file.</param>
    /// <param name="chunks">The chunks of the file, in order.</param>
    /// <returns>The entry.</returns>
    private static ChunkManifestFileEntry Entry(string path, params ChunkManifestChunkRef[] chunks)
    {
        return new ChunkManifestFileEntry(path, chunks, DateTime.UnixEpoch);
    }
}
