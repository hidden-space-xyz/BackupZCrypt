using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Engine;

namespace BackupZCrypt.Application.Backup;

/// <summary>
/// Validates backup requests, separating blocking errors from advisory warnings.
/// </summary>
internal interface IBackupRequestValidator
{
    /// <summary>
    /// Analyzes a request for blocking errors that must prevent the operation from running.
    /// </summary>
    /// <param name="request">The backup request to validate.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The localizable errors found; empty when the request is valid.</returns>
    public Task<IReadOnlyList<LocalizableMessage>> AnalyzeErrorsAsync(
        BackupRequest request,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Analyzes a request for advisory warnings the user may choose to proceed past.
    /// </summary>
    /// <param name="request">The backup request to inspect.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The localizable warnings found; empty when there are none.</returns>
    public Task<IReadOnlyList<LocalizableMessage>> AnalyzeWarningsAsync(
        BackupRequest request,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Hands over the walk of a request's source this validator made while analyzing the request, so
    /// the operation that follows works from it instead of walking the source again, and forgets it,
    /// so a later analysis of the same request walks the source afresh.
    /// </summary>
    /// <param name="request">The request that was analyzed.</param>
    /// <param name="sourcePath">The normalized source path the operation reads.</param>
    /// <returns>The walk, or <see langword="null"/> when the source of that request at that path was not walked.</returns>
    public SourceSnapshot? TakeSourceSnapshot(BackupRequest request, string sourcePath);
}
