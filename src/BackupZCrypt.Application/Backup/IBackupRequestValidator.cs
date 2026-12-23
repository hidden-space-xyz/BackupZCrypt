using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Engine;

namespace BackupZCrypt.Application.Backup;

/// <summary>
/// Validates backup requests, separating blocking errors from advisory warnings.
/// </summary>
internal interface IBackupRequestValidator
{
    /// <summary>
    /// Analyzes a request for blocking errors that must prevent the operation from running and, when
    /// there are none and the request does not already proceed past warnings, for advisory warnings the
    /// user may choose to proceed past.
    /// </summary>
    /// <param name="request">The backup request to validate.</param>
    /// <param name="scope">
    /// The scope of the operation, which keeps the walk of the source the analysis makes, so the steps
    /// that follow work from it instead of walking the source again.
    /// </param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>
    /// The localizable errors found, empty when the request is valid, and the localizable warnings,
    /// empty when there are none or they were not looked for.
    /// </returns>
    public Task<(IReadOnlyList<LocalizableMessage> Errors, IReadOnlyList<LocalizableMessage> Warnings)> AnalyzeAsync(
        BackupRequest request,
        OperationScope scope,
        CancellationToken cancellationToken = default
    );
}
