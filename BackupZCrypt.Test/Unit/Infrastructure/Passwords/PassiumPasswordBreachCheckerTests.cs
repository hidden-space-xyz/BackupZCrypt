using BackupZCrypt.Application.Passwords;
using BackupZCrypt.Infrastructure.Passwords;

using Passium;

namespace BackupZCrypt.Test.Unit.Infrastructure.Passwords;

/// <summary>
/// Unit tests for the Passium breach checker, run against the real Passium library.
/// </summary>
/// <remarks>
/// Tests must not depend on the network, so every check that reaches Passium is cancelled before it
/// starts. Passium validates the password before it looks at the token, which lets a cancelled check
/// show whether the password it was handed was well-formed. Unpaired surrogates are built in the test
/// body, because theory data is serialized as UTF-8, which cannot carry them.
/// </remarks>
public sealed class PassiumPasswordBreachCheckerTests
{
    /// <summary>
    /// The checker under test.
    /// </summary>
    private readonly PassiumPasswordBreachChecker sut = new();

    [Fact]
    internal async Task CheckAsync_NullPassword_Throws()
    {
        _ = await Assert.ThrowsAsync<ArgumentNullException>(
            () => this.sut.CheckAsync(null!, TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    internal async Task CheckAsync_PasswordLongerThanPassiumChecks_Throws()
    {
        var exception = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => this.sut.CheckAsync(
                new string('a', PasswordToolkit.MaxLength + 1),
                TestContext.Current.CancellationToken
            )
        );

        Assert.Equal("password", exception.ParamName);
    }

    [Theory]
    [InlineData("")]
    [InlineData("correct horse battery staple")]
    [InlineData("\U0001F409\U0001F525")]
    internal async Task CheckAsync_CancelledBeforeItStarts_Throws(string password)
    {
        using CancellationTokenSource cancellation = new();
        await cancellation.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => this.sut.CheckAsync(password, cancellation.Token)
        );
    }

    [Theory]
    [InlineData("password", 0xD83D, "")]
    [InlineData("", 0xDE00, "password")]
    [InlineData("\U0001F409", 0xD83D, "\U0001F525")]
    internal async Task CheckAsync_UnpairedSurrogate_IsMadeWellFormedBeforePassiumSeesIt(
        string before,
        int surrogate,
        string after
    )
    {
        using CancellationTokenSource cancellation = new();
        await cancellation.CancelAsync();
        var password = before + (char)surrogate + after;

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => this.sut.CheckAsync(password, cancellation.Token)
        );
    }

    [Fact]
    internal async Task CheckAsync_LongestPasswordEndingInASplitSurrogatePair_IsAccepted()
    {
        using CancellationTokenSource cancellation = new();
        await cancellation.CancelAsync();
        var password = new string('a', PasswordToolkit.MaxLength - 1) + '\uD83D';

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => this.sut.CheckAsync(password, cancellation.Token)
        );
    }

    [Theory]
    [InlineData(BreachStatus.Unavailable, PasswordBreachStatus.Unavailable)]
    [InlineData(BreachStatus.NotBreached, PasswordBreachStatus.NotBreached)]
    [InlineData(BreachStatus.Breached, PasswordBreachStatus.Breached)]
    internal void ToPasswordBreachStatus_PassiumStatus_KeepsItsMeaning(
        BreachStatus status,
        PasswordBreachStatus expected
    )
    {
        Assert.Equal(expected, PassiumPasswordBreachChecker.ToPasswordBreachStatus(status));
    }

    [Fact]
    internal void ToPasswordBreachStatus_UndefinedStatus_Throws()
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => PassiumPasswordBreachChecker.ToPasswordBreachStatus((BreachStatus)3)
        );

        Assert.Equal("status", exception.ParamName);
    }

    [Fact]
    internal void ToPasswordBreachStatus_PassiumStatuses_AreTheThreeTheTheoryMaps()
    {
        BreachStatus[] mapped = [BreachStatus.Unavailable, BreachStatus.NotBreached, BreachStatus.Breached];

        Assert.Equivalent(mapped, Enum.GetValues<BreachStatus>(), strict: true);
    }
}
