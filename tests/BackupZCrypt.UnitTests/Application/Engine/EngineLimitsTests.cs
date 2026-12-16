using BackupZCrypt.Application.Engine;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.UnitTests.Application.Engine;

/// <summary>
/// Tests for the invariants <see cref="EngineLimits"/> must keep for the engine to work at all.
/// </summary>
public sealed class EngineLimitsTests
{
    [Fact]
    internal void TheLimitsFollowThePolicyForThisMachine()
    {
        var processors = Environment.ProcessorCount;

        Assert.Equal(FileParallelismPolicy.ConcurrentFilesForProcessorCount(processors), EngineLimits.MaximumConcurrentFiles);
        Assert.Equal(FileParallelismPolicy.FileWindowBudgetForProcessorCount(processors), EngineLimits.FileWindowBudget);
    }

    [Fact]
    internal void EveryLargeFileWindowFitsInTheWindowBudget()
    {
        Assert.True(EngineLimits.FileWindowBudget >= BackupConstants.MaximumChunkSize);
        Assert.True(FileParallelismPolicy.ForProcessorCount(Environment.ProcessorCount) <= EngineLimits.MaximumConcurrentFiles);
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305)]
    internal void TheLargestStoredChunkFitsInAPack(EncryptionAlgorithm algorithm)
    {
        var largestStoredChunk = EngineLimits.MaximumCompressedChunkSize + ChunkCrypto.GetSealOverhead(algorithm);

        Assert.True(EngineLimits.MaximumCompressedChunkSize > BackupConstants.MaximumChunkSize);
        Assert.True(largestStoredChunk <= BackupConstants.MaximumPackSize);
    }

    [Fact]
    internal void EveryRunGetsItsOwnUntouchedChunkBudget()
    {
        var first = EngineLimits.CreateChunkBudget();
        Assert.True(first.TryAcquire(1));

        var second = EngineLimits.CreateChunkBudget();

        Assert.NotSame(first, second);
        Assert.Equal(second.Capacity, second.AvailableBytes);
        Assert.Equal(FileParallelismPolicy.ChunksInFlightForProcessorCount(Environment.ProcessorCount), second.Items);
        Assert.Equal(second.Items, second.AvailableItems);
    }
}
