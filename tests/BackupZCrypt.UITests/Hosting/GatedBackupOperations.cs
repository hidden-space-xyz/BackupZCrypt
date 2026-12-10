using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Manifest;

namespace BackupZCrypt.UITests.Hosting;

/// <summary>
/// The real backup operations behind a gate a test can close, so an operation started from the UI stays in its
/// running phase, optionally after reporting a status, until the test opens the gate or the user cancels it.
/// </summary>
/// <param name="inner">The real operations every call ends up in.</param>
internal sealed class GatedBackupOperations(IBackupOperations inner) : IBackupOperations
{
    private readonly Lock gate = new();

    private TaskCompletionSource? release;

    private TaskCompletionSource held = NewSignal();

    private BackupStatus? statusWhileHeld;

    public void Close(BackupStatus? reportWhileHeld = null)
    {
        lock (this.gate)
        {
            this.release = NewSignal();
            this.held = NewSignal();
            this.statusWhileHeld = reportWhileHeld;
        }
    }

    public void Open()
    {
        TaskCompletionSource? toRelease;

        lock (this.gate)
        {
            toRelease = this.release;
            this.release = null;
        }

        _ = toRelease?.TrySetResult();
    }

    public Task WaitUntilHeldAsync()
    {
        lock (this.gate)
        {
            return this.held.Task;
        }
    }

    public async Task<Result<BackupOutcome>> CreateAsync(
        CreateBackupRequest request,
        IProgress<BackupStatus>? progress = null,
        CancellationToken cancellationToken = default
    )
    {
        await this.PassAsync(progress, cancellationToken);
        return await inner.CreateAsync(request, progress, cancellationToken);
    }

    public async Task<Result<BackupOutcome>> UpdateAsync(
        UpdateBackupRequest request,
        IProgress<BackupStatus>? progress = null,
        CancellationToken cancellationToken = default
    )
    {
        await this.PassAsync(progress, cancellationToken);
        return await inner.UpdateAsync(request, progress, cancellationToken);
    }

    public async Task<Result<BackupOutcome>> RestoreAsync(
        RestoreBackupRequest request,
        IProgress<BackupStatus>? progress = null,
        CancellationToken cancellationToken = default
    )
    {
        await this.PassAsync(progress, cancellationToken);
        return await inner.RestoreAsync(request, progress, cancellationToken);
    }

    public async Task<Result<BackupOutcome>> VerifyAsync(
        VerifyBackupRequest request,
        IProgress<BackupStatus>? progress = null,
        CancellationToken cancellationToken = default
    )
    {
        await this.PassAsync(progress, cancellationToken);
        return await inner.VerifyAsync(request, progress, cancellationToken);
    }

    public Task<ManifestKind> DetectManifestKindAsync(string backupPath, CancellationToken cancellationToken = default)
    {
        return inner.DetectManifestKindAsync(backupPath, cancellationToken);
    }

    private static TaskCompletionSource NewSignal()
    {
        return new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private async Task PassAsync(IProgress<BackupStatus>? progress, CancellationToken cancellationToken)
    {
        TaskCompletionSource? toAwait;
        TaskCompletionSource heldSignal;
        BackupStatus? status;

        lock (this.gate)
        {
            toAwait = this.release;
            heldSignal = this.held;
            status = this.statusWhileHeld;
        }

        if (toAwait is null)
        {
            return;
        }

        if (status is not null)
        {
            progress?.Report(status);
        }

        _ = heldSignal.TrySetResult();
        await toAwait.Task.WaitAsync(cancellationToken);
    }
}
