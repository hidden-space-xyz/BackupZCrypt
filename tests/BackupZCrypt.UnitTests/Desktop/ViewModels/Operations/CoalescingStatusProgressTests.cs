using BackupZCrypt.Application.Common;
using BackupZCrypt.Desktop.ViewModels.Operations;
using BackupZCrypt.TestUtilities.Threading;
using BackupZCrypt.UnitTests.Desktop.Support;

namespace BackupZCrypt.UnitTests.Desktop.ViewModels.Operations;

/// <summary>
/// Tests for <see cref="CoalescingStatusProgress"/>.
/// </summary>
public sealed class CoalescingStatusProgressTests
{
    [Fact]
    internal void DeliversNothingUntilTheCapturedContextRuns()
    {
        var context = new ManualSynchronizationContext();
        List<BackupStatus> delivered = [];
        var progress = SynchronizationContexts.RunWithin(context, () => new CoalescingStatusProgress(delivered.Add));

        progress.Report(Status(1, 100, TimeSpan.FromSeconds(1)));

        Assert.Empty(delivered);
        Assert.Equal(1, context.PendingCount);

        Assert.Equal(1, context.RunPending());
        Assert.Equal([Status(1, 100, TimeSpan.FromSeconds(1))], delivered);
    }

    [Fact]
    internal void MergesReportsThatArriveBeforeADeliveryIntoOneFurthestStatus()
    {
        var context = new ManualSynchronizationContext();
        List<BackupStatus> delivered = [];
        var progress = SynchronizationContexts.RunWithin(context, () => new CoalescingStatusProgress(delivered.Add));

        progress.Report(Status(3, 200, TimeSpan.FromSeconds(2)));
        progress.Report(Status(5, 100, TimeSpan.FromSeconds(1)));
        progress.Report(Status(4, 300, TimeSpan.FromSeconds(3)));

        Assert.Equal(1, context.PendingCount);

        _ = context.RunPending();

        Assert.Equal([Status(5, 300, TimeSpan.FromSeconds(3))], delivered);
    }

    [Fact]
    internal void NeverDeliversLessProgressThanItAlreadyDelivered()
    {
        var context = new ManualSynchronizationContext();
        List<BackupStatus> delivered = [];
        var progress = SynchronizationContexts.RunWithin(context, () => new CoalescingStatusProgress(delivered.Add));
        progress.Report(Status(5, 500, TimeSpan.FromSeconds(3)));
        _ = context.RunPending();

        progress.Report(Status(4, 400, TimeSpan.FromSeconds(2)));

        Assert.Equal(1, context.PendingCount);

        _ = context.RunPending();

        Assert.Equal([Status(5, 500, TimeSpan.FromSeconds(3)), Status(5, 500, TimeSpan.FromSeconds(3))], delivered);
    }

    [Fact]
    internal void LetsAReportWithOtherTotalsReplaceTheProgressOfTheEarlierPhase()
    {
        var context = new ManualSynchronizationContext();
        List<BackupStatus> delivered = [];
        var progress = SynchronizationContexts.RunWithin(context, () => new CoalescingStatusProgress(delivered.Add));
        var restorePhase = new BackupStatus(0, 4, 0, 40, TimeSpan.FromSeconds(1));

        progress.Report(Status(9, 900, TimeSpan.FromSeconds(10)));
        progress.Report(restorePhase);
        _ = context.RunPending();

        Assert.Equal([restorePhase], delivered);
    }

    [Fact]
    internal async Task DeliversOnTheThreadPoolWhenNoContextWasCapturedInsteadOfOnTheReportingThread()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var reportReturned = new ManualResetEventSlim();
        var delivery = new TaskCompletionSource<(BackupStatus Status, bool ReportHadReturned)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var progress = SynchronizationContexts.RunWithin(null, () => new CoalescingStatusProgress(status =>
            delivery.SetResult((status, reportReturned.Wait(TimeSpan.FromSeconds(10), cancellationToken)))
        ));

        progress.Report(Status(2, 20, TimeSpan.FromSeconds(1)));
        reportReturned.Set();

        var (status, reportHadReturned) = await delivery.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

        Assert.True(reportHadReturned);
        Assert.Equal(Status(2, 20, TimeSpan.FromSeconds(1)), status);
    }

    [Theory]
    [MemberData(nameof(MergeCases))]
    internal void MergesTwoReportsIntoTheFurthestProgressOfTheirPhase(BackupStatus? current, BackupStatus next, BackupStatus expected)
    {
        Assert.Equal(expected, CoalescingStatusProgress.Furthest(current, next));
    }

    [Fact]
    internal void RejectsAMissingHandlerOrStatus()
    {
        var handlerException = Assert.Throws<ArgumentNullException>(static () => new CoalescingStatusProgress(null!));
        var statusException = Assert.Throws<ArgumentNullException>(static () => new CoalescingStatusProgress(static _ => { }).Report(null!));
        var furthestException = Assert.Throws<ArgumentNullException>(static () => CoalescingStatusProgress.Furthest(null, null!));

        Assert.Equal("handler", handlerException.ParamName);
        Assert.Equal("value", statusException.ParamName);
        Assert.Equal("next", furthestException.ParamName);
    }

    /// <summary>
    /// Gets pairs of reports with the status they merge into.
    /// </summary>
    public static TheoryData<BackupStatus?, BackupStatus, BackupStatus> MergeCases => new()
    {
        { null, new(1, 10, 5, 50, TimeSpan.FromSeconds(1)), new(1, 10, 5, 50, TimeSpan.FromSeconds(1)) },
        { new(4, 10, 10, 50, TimeSpan.FromSeconds(1)), new(2, 10, 30, 50, TimeSpan.FromSeconds(3)), new(4, 10, 30, 50, TimeSpan.FromSeconds(3)) },
        { new(2, 10, 30, 50, TimeSpan.FromSeconds(3)), new(4, 10, 10, 50, TimeSpan.FromSeconds(1)), new(4, 10, 30, 50, TimeSpan.FromSeconds(3)) },
        { new(9, 10, 45, 50, TimeSpan.FromSeconds(9)), new(1, 11, 5, 50, TimeSpan.FromSeconds(1)), new(1, 11, 5, 50, TimeSpan.FromSeconds(1)) },
        { new(9, 10, 45, 50, TimeSpan.FromSeconds(9)), new(1, 10, 5, 60, TimeSpan.FromSeconds(1)), new(1, 10, 5, 60, TimeSpan.FromSeconds(1)) },
    };

    private static BackupStatus Status(int processedFiles, long processedBytes, TimeSpan elapsed)
    {
        return new(processedFiles, 10, processedBytes, 1000, elapsed);
    }
}
