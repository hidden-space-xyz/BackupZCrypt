using System.Diagnostics;

using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Engine;
using BackupZCrypt.TestUtilities.Fakes;

namespace BackupZCrypt.UnitTests.Application.Engine;

/// <summary>
/// Tests for <see cref="ProgressTracker"/>.
/// </summary>
public sealed class ProgressTrackerTests
{
    [Fact]
    internal void TheStartReportsNothingProcessedAgainstTheTotals()
    {
        var progress = new RecordingProgress<BackupStatus>();
        var tracker = new ProgressTracker(progress, new Stopwatch(), 3, 300);

        tracker.ReportStart();

        Assert.Equal([new BackupStatus(0, 3, 0, 300, TimeSpan.Zero)], progress.Reports);
    }

    [Fact]
    internal void BytesAndFilesAccumulateInEveryReport()
    {
        var progress = new RecordingProgress<BackupStatus>();
        var tracker = new ProgressTracker(progress, new Stopwatch(), 2, 300);

        tracker.AddBytes(100);
        tracker.CompleteFile();
        tracker.AddBytes(150);

        Assert.Equal(
            [
                new BackupStatus(0, 2, 100, 300, TimeSpan.Zero),
                new BackupStatus(1, 2, 100, 300, TimeSpan.Zero),
                new BackupStatus(1, 2, 250, 300, TimeSpan.Zero),
            ],
            progress.Reports
        );
    }

    [Fact]
    internal void AFileThatGrewWhileReadNeverReportsMoreThanTheTotals()
    {
        var progress = new RecordingProgress<BackupStatus>();
        var tracker = new ProgressTracker(progress, new Stopwatch(), 1, 100);

        tracker.AddBytes(150);
        tracker.CompleteFile();
        tracker.CompleteFile();

        Assert.Equal(
            [
                new BackupStatus(0, 1, 100, 100, TimeSpan.Zero),
                new BackupStatus(1, 1, 100, 100, TimeSpan.Zero),
                new BackupStatus(1, 1, 100, 100, TimeSpan.Zero),
            ],
            progress.Reports
        );
    }

    [Fact]
    internal void ANegativeAmountNeverReportsANegativeCount()
    {
        var progress = new RecordingProgress<BackupStatus>();
        var tracker = new ProgressTracker(progress, new Stopwatch(), 1, 100);

        tracker.AddBytes(-5);

        Assert.Equal([new BackupStatus(0, 1, 0, 100, TimeSpan.Zero)], progress.Reports);
    }

    [Fact]
    internal void ReportsCarryTheElapsedTimeOfTheRun()
    {
        var progress = new RecordingProgress<BackupStatus>();
        var stopwatch = Stopwatch.StartNew();
        var tracker = new ProgressTracker(progress, stopwatch, 1, 100);
        stopwatch.Stop();

        tracker.AddBytes(1);

        Assert.Equal(stopwatch.Elapsed, Assert.Single(progress.Reports).Elapsed);
    }

    [Fact]
    internal void ConcurrentReportsCountEveryByteAndFile()
    {
        var progress = new RecordingProgress<BackupStatus>();
        var tracker = new ProgressTracker(progress, new Stopwatch(), 400, 400);

        Parallel.For(0, 400, _ =>
        {
            tracker.AddBytes(1);
            tracker.CompleteFile();
        });

        Assert.Equal(800, progress.Reports.Count);
        Assert.Equal(400, progress.Reports.Max(static status => status.ProcessedFiles));
        Assert.Equal(400, progress.Reports.Max(static status => status.ProcessedBytes));
    }
}
