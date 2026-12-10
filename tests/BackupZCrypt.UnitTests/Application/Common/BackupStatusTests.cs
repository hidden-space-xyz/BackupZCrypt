using BackupZCrypt.Application.Common;

namespace BackupZCrypt.UnitTests.Application.Common;

/// <summary>
/// Tests for <see cref="BackupStatus"/>.
/// </summary>
public sealed class BackupStatusTests
{
    [Theory]
    [InlineData(-1, 0, 0, 0, 0, "processedFiles")]
    [InlineData(0, -1, 0, 0, 0, "totalFiles")]
    [InlineData(0, 0, -1, 0, 0, "processedBytes")]
    [InlineData(0, 0, 0, -1, 0, "totalBytes")]
    [InlineData(0, 0, 0, 0, -1, "elapsed")]
    [InlineData(2, 1, 0, 0, 0, "processedFiles")]
    [InlineData(0, 0, 11, 10, 0, "processedBytes")]
    internal void RejectsAStatusThatCannotHappen(
        int processedFiles,
        int totalFiles,
        long processedBytes,
        long totalBytes,
        long elapsedTicks,
        string parameter
    )
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => new BackupStatus(processedFiles, totalFiles, processedBytes, totalBytes, TimeSpan.FromTicks(elapsedTicks))
        );

        Assert.Equal(parameter, exception.ParamName);
    }

    [Fact]
    internal void AcceptsARunWhoseProcessedCountsReachTheirTotals()
    {
        var status = new BackupStatus(3, 3, 10, 10, TimeSpan.Zero);

        Assert.Equal(status.TotalFiles, status.ProcessedFiles);
        Assert.Equal(status.TotalBytes, status.ProcessedBytes);
    }
}
