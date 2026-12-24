using System.Collections.Concurrent;

using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Desktop.ViewModels.Operations;

namespace BackupZCrypt.UITests.Hosting;

/// <summary>
/// An operation whose every run plays the next scripted step: an outcome returned at once, or a step that reports
/// a status and then holds until the test completes it or the user cancels it. It records whether each run was
/// told to proceed past warnings.
/// </summary>
internal sealed class ScriptedOperation
{
    public const string SuccessTitle = "Scripted success";

    public const string PartialTitle = "Scripted partial success";

    public const string FailureTitle = "Scripted failure";

    private readonly ConcurrentQueue<ScriptedStep> steps = new();

    private readonly ConcurrentQueue<bool> proceedFlags = new();

    public IReadOnlyList<bool> ProceedFlags => [.. this.proceedFlags];

    public static Result<BackupOutcome> Succeeded(
        int files = 3,
        long bytes = 5 * 1024 * 1024,
        UpdateSummary? update = null,
        MessageCode[]? warnings = null
    )
    {
        return Result<BackupOutcome>.Success(
            BackupOutcome.Completed(
                new BackupResult(
                    TimeSpan.FromSeconds(83),
                    bytes,
                    files,
                    files,
                    warnings: [.. (warnings ?? []).Select(code => new LocalizableMessage(code))],
                    update: update
                )
            )
        );
    }

    public static Result<BackupOutcome> PartlySucceeded(params MessageCode[] errors)
    {
        return Result<BackupOutcome>.Success(
            BackupOutcome.Completed(
                new BackupResult(TimeSpan.FromSeconds(2), 2048, 2, 3, errors: [.. errors.Select(code => new LocalizableMessage(code))])
            )
        );
    }

    public static Result<BackupOutcome> PartlySucceeded(IEnumerable<MessageCode> errors, IEnumerable<MessageCode> warnings)
    {
        return Result<BackupOutcome>.Success(
            BackupOutcome.Completed(
                new BackupResult(
                    TimeSpan.FromSeconds(2),
                    2048,
                    2,
                    3,
                    errors.Select(static code => new LocalizableMessage(code)),
                    warnings.Select(static code => new LocalizableMessage(code)),
                    new UpdateSummary(5, 1)
                )
            )
        );
    }

    public static Result<BackupOutcome> Failed(params MessageCode[] errors)
    {
        return Result<BackupOutcome>.Failure([.. errors.Select(code => new LocalizableMessage(code))]);
    }

    public static Result<BackupOutcome> Warned(params MessageCode[] warnings)
    {
        return Result<BackupOutcome>.Success(
            BackupOutcome.AwaitingConfirmation([.. warnings.Select(code => new LocalizableMessage(code))])
        );
    }

    public ScriptedOperation Then(Result<BackupOutcome> outcome)
    {
        var step = new ScriptedStep(null);
        step.Complete(outcome);
        this.steps.Enqueue(step);
        return this;
    }

    public ScriptedStep ThenHold(BackupStatus? report = null)
    {
        var step = new ScriptedStep(report);
        this.steps.Enqueue(step);
        return step;
    }

    public OperationRun Run()
    {
        return new OperationRun(this.ExecuteAsync, SuccessTitle, PartialTitle, FailureTitle);
    }

    private Task<Result<BackupOutcome>> ExecuteAsync(
        bool proceedOnWarnings,
        IProgress<BackupStatus> progress,
        CancellationToken cancellationToken
    )
    {
        this.proceedFlags.Enqueue(proceedOnWarnings);

        return this.steps.TryDequeue(out var step)
            ? step.PlayAsync(progress, cancellationToken)
            : throw new InvalidOperationException("The operation ran more often than the test scripted.");
    }
}
