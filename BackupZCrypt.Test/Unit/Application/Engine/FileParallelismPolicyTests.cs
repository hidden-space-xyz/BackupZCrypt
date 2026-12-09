using BackupZCrypt.Application.Benchmark;
using BackupZCrypt.Application.Engine;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Test.Unit.Application.Engine;

/// <summary>
/// Unit tests for <see cref="FileParallelismPolicy"/> and the <see cref="EngineLimits"/> it sets: how
/// many files and chunks run at once, and how many bytes of read windows and chunk plaintext they may
/// hold, on machines of every size.
/// </summary>
public sealed class FileParallelismPolicyTests
{
    [Theory]
    [InlineData(1, 4)]
    [InlineData(2, 4)]
    [InlineData(3, 6)]
    [InlineData(8, 16)]
    [InlineData(64, 16)]
    internal void ConcurrentFilesForProcessorCount_IsTwoPerProcessorBetweenTheLargeFileCapAndTheFileCap(int processorCount, int expected)
    {
        Assert.Equal(expected, FileParallelismPolicy.ConcurrentFilesForProcessorCount(processorCount));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(24, 4)]
    internal void FileWindowBudgetForProcessorCount_HoldsAFullWindowForEachLargeFile(int processorCount, int windows)
    {
        Assert.Equal(
            (long)windows * BackupConstants.MaximumChunkSize,
            FileParallelismPolicy.FileWindowBudgetForProcessorCount(processorCount)
        );
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 0)]
    [InlineData(100, 100)]
    [InlineData(BackupConstants.MaximumChunkSize, BackupConstants.MaximumChunkSize)]
    [InlineData(5L * BackupConstants.MaximumChunkSize, BackupConstants.MaximumChunkSize)]
    internal void FileWindowSize_IsTheFileSizeUpToTheLargestChunk(long fileSize, long expected)
    {
        Assert.Equal(expected, FileParallelismPolicy.FileWindowSize(fileSize));
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(24, 24)]
    [InlineData(64, FileParallelismPolicy.MaximumChunksInFlight)]
    internal void ChunksInFlightForProcessorCount_IsOnePerProcessorFromTwoUpToTheCap(int processorCount, int expected)
    {
        Assert.Multiple(
            () => Assert.Equal(expected, FileParallelismPolicy.ChunksInFlightForProcessorCount(processorCount)),
            () => Assert.Equal(expected, BackupBenchmarkService.ComputeChunkSlotCount(processorCount))
        );
    }

    [Fact]
    internal void CreateChunkBudget_BoundsChunkBytesAndChunksInFlight()
    {
        var budget = FileParallelismPolicy.CreateChunkBudget(24);

        Assert.Multiple(
            () => Assert.Equal(FileParallelismPolicy.ChunkMemoryBudget, budget.Capacity),
            () => Assert.Equal(24, budget.Items),
            () => Assert.Equal(budget.Capacity, budget.AvailableBytes)
        );
    }

    [Fact]
    internal void EngineLimits_FollowThePolicyForThisMachine()
    {
        var processors = Environment.ProcessorCount;
        var budget = EngineLimits.CreateChunkBudget();

        Assert.Multiple(
            () => Assert.Equal(FileParallelismPolicy.ForProcessorCount(processors), EngineLimits.MaximumParallelFileOperations),
            () => Assert.Equal(FileParallelismPolicy.ConcurrentFilesForProcessorCount(processors), EngineLimits.MaximumConcurrentFiles),
            () => Assert.Equal(FileParallelismPolicy.FileWindowBudgetForProcessorCount(processors), EngineLimits.FileWindowBudget),
            () => Assert.Equal(FileParallelismPolicy.ChunksInFlightForProcessorCount(processors), EngineLimits.MaximumChunksInFlight),
            () => Assert.Equal(EngineLimits.MaximumChunksInFlight, budget.Items)
        );
    }
}
