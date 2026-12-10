using BackupZCrypt.Application.Engine;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.UnitTests.Application.Engine;

/// <summary>
/// Tests for <see cref="FileParallelismPolicy"/>.
/// </summary>
public sealed class FileParallelismPolicyTests
{
    private const long MiB = 1024 * 1024;

    [Theory]
    [InlineData(-4, 1)]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(3, 3)]
    [InlineData(4, 4)]
    [InlineData(5, 4)]
    [InlineData(128, 4)]
    internal void LargeFilesReadAtOnceFollowTheProcessorsUpToFour(int processors, int expected)
    {
        Assert.Equal(expected, FileParallelismPolicy.ForProcessorCount(processors));
    }

    [Theory]
    [InlineData(0, 4)]
    [InlineData(1, 4)]
    [InlineData(2, 4)]
    [InlineData(3, 6)]
    [InlineData(8, 16)]
    [InlineData(9, 16)]
    [InlineData(64, 16)]
    internal void FilesProcessedAtOnceAreTwoPerProcessorBetweenFourAndSixteen(int processors, int expected)
    {
        Assert.Equal(expected, FileParallelismPolicy.ConcurrentFilesForProcessorCount(processors));
    }

    [Theory]
    [InlineData(1, 4 * MiB)]
    [InlineData(2, 8 * MiB)]
    [InlineData(4, 16 * MiB)]
    [InlineData(32, 16 * MiB)]
    internal void TheWindowBudgetHoldsAFullWindowPerLargeFile(int processors, long expected)
    {
        Assert.Equal(expected, FileParallelismPolicy.FileWindowBudgetForProcessorCount(processors));
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(BackupConstants.MaximumChunkSize - 1, BackupConstants.MaximumChunkSize - 1)]
    [InlineData(BackupConstants.MaximumChunkSize, BackupConstants.MaximumChunkSize)]
    [InlineData(BackupConstants.MaximumChunkSize + 1L, BackupConstants.MaximumChunkSize)]
    [InlineData(long.MaxValue, BackupConstants.MaximumChunkSize)]
    internal void AFileHoldsAWindowOfItsSizeAtMostOneChunk(long fileSize, long expected)
    {
        Assert.Equal(expected, FileParallelismPolicy.FileWindowSize(fileSize));
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(1, 2)]
    [InlineData(2, 2)]
    [InlineData(31, 31)]
    [InlineData(32, 32)]
    [InlineData(33, 32)]
    internal void ChunksInFlightFollowTheProcessorsBetweenTwoAndThirtyTwo(int processors, int expected)
    {
        Assert.Equal(expected, FileParallelismPolicy.ChunksInFlightForProcessorCount(processors));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(12)]
    internal void TheChunkBudgetBoundsBytesAndChunksForTheMachine(int processors)
    {
        var budget = FileParallelismPolicy.CreateChunkBudget(processors);

        Assert.Equal(32 * MiB, budget.Capacity);
        Assert.Equal(FileParallelismPolicy.ChunksInFlightForProcessorCount(processors), budget.Items);
        Assert.Equal(budget.Capacity, budget.AvailableBytes);
        Assert.Equal(budget.Items, budget.AvailableItems);
    }
}
