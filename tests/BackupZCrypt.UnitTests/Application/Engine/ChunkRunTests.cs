using BackupZCrypt.Application.Engine;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.UnitTests.Application.Engine;

/// <summary>
/// Tests for <see cref="ChunkRun"/>.
/// </summary>
public sealed class ChunkRunTests
{
    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(100, 100, 100)]
    [InlineData(100, 40, 60)]
    [InlineData(101, 40, 61)]
    [InlineData(VerificationPlan.MaximumRunLength, 1024, 1_398_784)]
    internal void TheRoomIsAThirdOfWhatWasReadPlusTheLargestChunkCompressedAndInPlaintext(int length, int largestChunk, long room)
    {
        Assert.Equal(room, new ChunkRun("pack", 0, length, largestChunk, [0]).Room);
    }

    [Fact]
    internal void ARunOfTheLargestChunksTakesNoMoreRoomThanOneOfThemDid()
    {
        var run = new ChunkRun("pack", 0, VerificationPlan.MaximumRunLength, BackupConstants.MaximumChunkSize, [0, 1]);

        Assert.Equal(BackupConstants.MaximumChunkSize, run.Room);
    }
}
