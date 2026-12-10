using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Common;

namespace BackupZCrypt.UnitTests.Desktop.Support;

/// <summary>
/// Builds the results the backup operations hand back to a page.
/// </summary>
internal static class Outcomes
{
    /// <summary>
    /// Gets an operation that finished and processed every file without an error.
    /// </summary>
    /// <param name="files">The number of files processed.</param>
    /// <returns>The successful result.</returns>
    public static Result<BackupOutcome> Succeeded(int files = 3)
    {
        return Completed(new BackupResult(TimeSpan.FromSeconds(5), 4096, files, files));
    }

    /// <summary>
    /// Gets an operation that finished with the given summary.
    /// </summary>
    /// <param name="result">The summary of the operation.</param>
    /// <returns>The completed result.</returns>
    public static Result<BackupOutcome> Completed(BackupResult result)
    {
        return Result<BackupOutcome>.Success(BackupOutcome.Completed(result));
    }

    /// <summary>
    /// Gets an operation that finished but could not process one file.
    /// </summary>
    /// <returns>The partial result.</returns>
    public static Result<BackupOutcome> Partial()
    {
        return Completed(
            new BackupResult(
                TimeSpan.FromSeconds(5),
                4096,
                2,
                3,
                errors: [new LocalizableMessage(MessageCode.FileBackupErrorFormat, "c.txt", new LocalizableMessage(MessageCode.ReasonFileInUse))]
            )
        );
    }

    /// <summary>
    /// Gets an operation that stopped before running to ask the user to confirm its warnings.
    /// </summary>
    /// <param name="warnings">The warnings to confirm.</param>
    /// <returns>The result awaiting confirmation.</returns>
    public static Result<BackupOutcome> AwaitingConfirmation(params LocalizableMessage[] warnings)
    {
        return Result<BackupOutcome>.Success(BackupOutcome.AwaitingConfirmation(warnings));
    }

    /// <summary>
    /// Gets an operation that could not be performed.
    /// </summary>
    /// <param name="errors">The reasons it failed.</param>
    /// <returns>The failed result.</returns>
    public static Result<BackupOutcome> Failed(params LocalizableMessage[] errors)
    {
        return Result<BackupOutcome>.Failure(errors);
    }
}
