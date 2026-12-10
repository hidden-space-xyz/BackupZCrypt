using BackupZCrypt.Application.Common;
using BackupZCrypt.UnitTests.Application.Support;

namespace BackupZCrypt.UnitTests.Application.Common;

/// <summary>
/// Tests for <see cref="BackupResult"/>.
/// </summary>
public sealed class BackupResultTests
{
    [Theory]
    [InlineData(-1, 0, 0, 0, "elapsedTime")]
    [InlineData(0, -1, 0, 0, "totalBytes")]
    [InlineData(0, 0, -1, 0, "processedFiles")]
    [InlineData(0, 0, 0, -1, "totalFiles")]
    [InlineData(0, 0, 3, 2, "processedFiles")]
    internal void RejectsImpossibleCounts(long elapsedTicks, long totalBytes, int processedFiles, int totalFiles, string parameter)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => new BackupResult(TimeSpan.FromTicks(elapsedTicks), totalBytes, processedFiles, totalFiles)
        );

        Assert.Equal(parameter, exception.ParamName);
    }

    [Theory]
    [InlineData(0, 0, false, true, 1.0, false)]
    [InlineData(5, 5, false, true, 1.0, false)]
    [InlineData(5, 5, true, false, 1.0, false)]
    [InlineData(3, 4, false, false, 0.75, true)]
    [InlineData(0, 4, false, false, 0.0, false)]
    internal void SummarizesTheOutcomeFromItsCounts(
        int processedFiles,
        int totalFiles,
        bool withError,
        bool isSuccess,
        double successRate,
        bool isPartialSuccess
    )
    {
        var result = new BackupResult(
            TimeSpan.FromSeconds(1),
            100,
            processedFiles,
            totalFiles,
            withError ? [MessageAssert.Message(MessageCode.FileBackupErrorFormat, "a.txt")] : null
        );

        Assert.Equal(isSuccess, result.IsSuccess);
        Assert.Equal(withError, result.HasErrors);
        Assert.Equal(totalFiles - processedFiles, result.FailedFiles);
        Assert.Equal(successRate, result.SuccessRate);
        Assert.Equal(isPartialSuccess, result.IsPartialSuccess);
    }

    [Fact]
    internal void ThroughputIsBytesAndFilesPerElapsedSecond()
    {
        var result = new BackupResult(TimeSpan.FromSeconds(4), 1000, 8, 10);

        Assert.Equal(250.0, result.BytesPerSecond);
        Assert.Equal(2.0, result.FilesPerSecond);
    }

    [Fact]
    internal void ThroughputIsZeroWhenNoTimeElapsed()
    {
        var result = new BackupResult(TimeSpan.Zero, 1000, 8, 10);

        Assert.Equal(0.0, result.BytesPerSecond);
        Assert.Equal(0.0, result.FilesPerSecond);
    }

    [Fact]
    internal void ErrorsAndWarningsAreCopiedSoTheCallerCannotChangeThemLater()
    {
        List<LocalizableMessage> errors = [MessageAssert.Message(MessageCode.AllFilesFailed)];
        List<LocalizableMessage> warnings = [MessageAssert.Message(MessageCode.FatFileSystemWarning)];

        var result = new BackupResult(TimeSpan.Zero, 0, 0, 1, errors, warnings);
        errors.Clear();
        warnings.Add(MessageAssert.Message(MessageCode.WeakPasswordWarning));

        MessageAssert.Codes([MessageCode.AllFilesFailed], result.Errors);
        MessageAssert.Codes([MessageCode.FatFileSystemWarning], result.Warnings);
        Assert.True(result.HasWarnings);
    }

    [Fact]
    internal void MissingErrorsAndWarningsReadAsEmpty()
    {
        var result = new BackupResult(TimeSpan.Zero, 0, 1, 1);

        Assert.Empty(result.Errors);
        Assert.Empty(result.Warnings);
        Assert.False(result.HasErrors);
        Assert.False(result.HasWarnings);
        Assert.Null(result.Update);
    }

    [Fact]
    internal void AnUpdateIsToldApartByItsSummaryEvenWhenItRemovedNothing()
    {
        var summary = new UpdateSummary(0, 0);

        var result = new BackupResult(TimeSpan.Zero, 0, 2, 2, update: summary);

        Assert.Same(summary, result.Update);
    }
}
