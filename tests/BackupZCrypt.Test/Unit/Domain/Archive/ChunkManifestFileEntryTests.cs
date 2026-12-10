using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Test.Unit.Domain.Archive;

/// <summary>
/// Unit tests for <see cref="ChunkManifestFileEntry"/>, whose file size is not recorded in the manifest
/// but taken from its chunks, so the two can never disagree.
/// </summary>
public sealed class ChunkManifestFileEntryTests
{
    [Fact]
    internal void TotalSize_FileWithoutChunks_IsZero()
    {
        Assert.Equal(0L, new ChunkManifestFileEntry("empty.txt", [], DateTime.UnixEpoch).TotalSize);
    }

    [Fact]
    internal void TotalSize_AddsUpThePlaintextSizesOfTheChunks_BeyondWhatAnIntHolds()
    {
        ChunkManifestChunkRef[] chunks =
        [
            .. Enumerable.Repeat(Chunk(BackupConstants.MaximumChunkSize), 512),
            Chunk(7),
        ];

        var entry = new ChunkManifestFileEntry("large.bin", chunks, DateTime.UnixEpoch);

        Assert.Equal((512L * BackupConstants.MaximumChunkSize) + 7, entry.TotalSize);
    }

    [Fact]
    internal void TotalSize_EntryCopiedWithOtherChunks_FollowsTheNewChunks()
    {
        var entry = new ChunkManifestFileEntry("a.txt", [Chunk(10)], DateTime.UnixEpoch);

        var copy = entry with { Chunks = [Chunk(10), Chunk(5)] };

        Assert.Multiple(
            () => Assert.Equal(10L, entry.TotalSize),
            () => Assert.Equal(15L, copy.TotalSize)
        );
    }

    /// <summary>
    /// Builds a chunk reference of the given plaintext size; its other fields play no part in the size.
    /// </summary>
    /// <param name="size">The plaintext size of the chunk.</param>
    /// <returns>The chunk reference.</returns>
    private static ChunkManifestChunkRef Chunk(int size)
    {
        return new ChunkManifestChunkRef("hash", size, "0123456789abcdef0123456789abcdef", 0, size + 64);
    }
}
