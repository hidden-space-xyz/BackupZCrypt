using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Common;

namespace BackupZCrypt.UITests.Hosting;

/// <summary>
/// One run of a <see cref="ScriptedOperation"/>: it reports its status, if it has one, and then waits for the
/// outcome the test gives it, or for the run to be cancelled. While it waits, the test can make it report again.
/// </summary>
/// <param name="report">The status reported as soon as the run starts, or <see langword="null"/>.</param>
internal sealed class ScriptedStep(BackupStatus? report)
{
    private readonly TaskCompletionSource<Result<BackupOutcome>> outcome = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly TaskCompletionSource cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private volatile IProgress<BackupStatus>? progress;

    public Task Started => this.started.Task;

    public Task Cancelled => this.cancelled.Task;

    public void Complete(Result<BackupOutcome> result)
    {
        _ = this.outcome.TrySetResult(result);
    }

    public void Report(BackupStatus status)
    {
        Assert.NotNull(this.progress);
        this.progress.Report(status);
    }

    internal async Task<Result<BackupOutcome>> PlayAsync(IProgress<BackupStatus> progress, CancellationToken cancellationToken)
    {
        await using var registration = cancellationToken.Register(() => _ = this.cancelled.TrySetResult());

        this.progress = progress;

        if (report is not null)
        {
            progress.Report(report);
        }

        _ = this.started.TrySetResult();
        return await this.outcome.Task.WaitAsync(cancellationToken);
    }
}
