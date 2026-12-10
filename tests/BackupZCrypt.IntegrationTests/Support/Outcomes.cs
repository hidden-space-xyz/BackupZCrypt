using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Common;

namespace BackupZCrypt.IntegrationTests.Support;

/// <summary>
/// Unwraps the results <see cref="IBackupOperations"/> returns, failing the test with every message
/// the operation reported when the result is not of the expected kind.
/// </summary>
internal static class Outcomes
{
    internal static BackupResult Completed(this Result<BackupOutcome> result)
    {
        ArgumentNullException.ThrowIfNull(result);

        Assert.True(result.IsSuccess, "The operation failed: " + string.Join("; ", Messages.Describe(result.Errors)));
        Assert.False(
            result.Value.NeedsWarningConfirmation,
            "The operation stopped at warnings: " + string.Join("; ", Messages.Describe(result.Value.PendingWarnings))
        );

        return result.Value.Completion!;
    }

    internal static string[] PendingWarnings(this Result<BackupOutcome> result)
    {
        ArgumentNullException.ThrowIfNull(result);

        Assert.True(result.IsSuccess, "The operation failed: " + string.Join("; ", Messages.Describe(result.Errors)));
        Assert.True(result.Value.NeedsWarningConfirmation, "The operation ran instead of stopping at warnings.");

        return Messages.Describe(result.Value.PendingWarnings);
    }

    internal static string[] FailureMessages(this Result<BackupOutcome> result)
    {
        ArgumentNullException.ThrowIfNull(result);

        Assert.False(result.IsSuccess, "The operation succeeded where it was expected to fail.");

        return Messages.Describe(result.Errors);
    }
}
