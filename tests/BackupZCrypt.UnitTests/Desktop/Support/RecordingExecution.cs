using System.Collections.Concurrent;

using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Desktop.ViewModels.Operations;

namespace BackupZCrypt.UnitTests.Desktop.Support;

/// <summary>
/// An operation that answers each call with the next scripted outcome, cancelling the wait for it when the
/// session cancels, and records how it was called.
/// </summary>
internal sealed class RecordingExecution
{
    private readonly Task<Result<BackupOutcome>>[] outcomes;

    private readonly TaskCompletionSource<ExecutionCall>[] calls;

    private readonly ConcurrentQueue<ExecutionCall> received = new();

    private int callCount;

    /// <summary>
    /// Initializes a new instance of the <see cref="RecordingExecution"/> class.
    /// </summary>
    /// <param name="outcomes">The outcome of each call, in call order; a pending task keeps the call running.</param>
    public RecordingExecution(params Task<Result<BackupOutcome>>[] outcomes)
    {
        this.outcomes = outcomes;
        this.calls = [.. outcomes.Select(static _ => new TaskCompletionSource<ExecutionCall>(TaskCreationOptions.RunContinuationsAsynchronously))];
    }

    /// <summary>
    /// Gets the delegate a session runs.
    /// </summary>
    public OperationExecution Execute => this.ExecuteAsync;

    /// <summary>
    /// Gets how many times the operation was run.
    /// </summary>
    public int CallCount => Volatile.Read(ref this.callCount);

    /// <summary>
    /// Gets the calls received so far, in order.
    /// </summary>
    public IReadOnlyList<ExecutionCall> Calls => [.. this.received];

    /// <summary>
    /// Waits until the operation has been run for the given time.
    /// </summary>
    /// <param name="index">The zero-based index of the call.</param>
    /// <returns>The arguments of that call.</returns>
    public Task<ExecutionCall> CallAsync(int index)
    {
        return this.calls[index].Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }

    private Task<Result<BackupOutcome>> ExecuteAsync(
        bool proceedOnWarnings,
        IProgress<BackupStatus> progress,
        CancellationToken cancellationToken
    )
    {
        var index = Interlocked.Increment(ref this.callCount) - 1;
        ExecutionCall call = new(proceedOnWarnings, progress, cancellationToken);
        this.received.Enqueue(call);

        if (index >= this.outcomes.Length)
        {
            throw new InvalidOperationException($"The operation was run {index + 1} times; only {this.outcomes.Length} were scripted.");
        }

        this.calls[index].SetResult(call);
        return this.outcomes[index].WaitAsync(cancellationToken);
    }
}

/// <summary>
/// The arguments one run of an operation received.
/// </summary>
/// <param name="ProceedOnWarnings">Whether the run was told to continue past warnings.</param>
/// <param name="Progress">The sink the run reports its status to.</param>
/// <param name="Token">The token that cancels the run.</param>
internal sealed record class ExecutionCall(bool ProceedOnWarnings, IProgress<BackupStatus> Progress, CancellationToken Token);
