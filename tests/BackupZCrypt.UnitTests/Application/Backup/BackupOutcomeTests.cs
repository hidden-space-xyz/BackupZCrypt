using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Common;
using BackupZCrypt.UnitTests.Application.Support;

namespace BackupZCrypt.UnitTests.Application.Backup;

/// <summary>
/// Tests for <see cref="BackupOutcome"/>.
/// </summary>
public sealed class BackupOutcomeTests
{
    [Fact]
    internal void ACompletedOutcomeCarriesTheResultAndAsksNothing()
    {
        var result = new BackupResult(TimeSpan.Zero, 10, 1, 1);

        var outcome = BackupOutcome.Completed(result);

        Assert.Same(result, outcome.Completion);
        Assert.Empty(outcome.PendingWarnings);
        Assert.False(outcome.NeedsWarningConfirmation);
    }

    [Fact]
    internal void AnOutcomeAwaitingConfirmationCarriesTheWarningsAndNoResult()
    {
        List<LocalizableMessage> warnings = [MessageAssert.Message(MessageCode.WeakPasswordWarning)];

        var outcome = BackupOutcome.AwaitingConfirmation(warnings);

        Assert.Null(outcome.Completion);
        Assert.Same(warnings, outcome.PendingWarnings);
        Assert.True(outcome.NeedsWarningConfirmation);
    }

    [Fact]
    internal void AnOutcomeAwaitingConfirmationMustCarryAWarning()
    {
        var exception = Assert.Throws<ArgumentException>(() => BackupOutcome.AwaitingConfirmation([]));

        Assert.Equal("warnings", exception.ParamName);
    }

    [Fact]
    internal void MissingArgumentsAreRejected()
    {
        Assert.Equal("result", Assert.Throws<ArgumentNullException>(() => BackupOutcome.Completed(null!)).ParamName);
        Assert.Equal(
            "warnings",
            Assert.Throws<ArgumentNullException>(() => BackupOutcome.AwaitingConfirmation(null!)).ParamName
        );
    }
}
