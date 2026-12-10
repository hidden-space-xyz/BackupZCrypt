using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.UnitTests.Domain.Archive;

/// <summary>
/// Tests the file size a manifest entry reports from its chunks.
/// </summary>
public sealed class ChunkManifestFileEntryTests
{
    [Fact]
    internal void TotalSize_OfAnEmptyFile_IsZero()
    {
        var entry = new ChunkManifestFileEntry("empty.txt", [], DateTime.UnixEpoch);

        Assert.Equal(0, entry.TotalSize);
    }

    [Fact]
    internal void TotalSize_SumsTheChunkSizesWithoutOverflowingPastTwoGibibytes()
    {
        var entry = new ChunkManifestFileEntry(
            "large.bin",
            [Chunk(int.MaxValue), Chunk(int.MaxValue), Chunk(3)],
            DateTime.UnixEpoch
        );

        Assert.Equal((2L * int.MaxValue) + 3, entry.TotalSize);
    }

    private static ChunkManifestChunkRef Chunk(int size)
    {
        return new ChunkManifestChunkRef("aGFzaA==", size, "0123456789abcdef0123456789abcdef", 0, size);
    }
}
