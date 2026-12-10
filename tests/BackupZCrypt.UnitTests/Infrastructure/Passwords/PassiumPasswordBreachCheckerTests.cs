using BackupZCrypt.Application.Passwords;
using BackupZCrypt.Infrastructure.Passwords;

using Passium;

namespace BackupZCrypt.UnitTests.Infrastructure.Passwords;

/// <summary>
/// Tests the breach checker without ever reaching the network: its argument checks, that it hands
/// Passium a well-formed password, and the mapping of Passium's answers. Every check that would query
/// the service runs under a token cancelled beforehand, which Passium honours before sending anything.
/// </summary>
public sealed class PassiumPasswordBreachCheckerTests
{
    private readonly PassiumPasswordBreachChecker checker = new();

    [Theory]
    [InlineData(BreachStatus.Unavailable, PasswordBreachStatus.Unavailable)]
    [InlineData(BreachStatus.NotBreached, PasswordBreachStatus.NotBreached)]
    [InlineData(BreachStatus.Breached, PasswordBreachStatus.Breached)]
    internal void ToPasswordBreachStatus_MapsEachAnswerOntoTheSameStatus(BreachStatus status, PasswordBreachStatus expected)
    {
        Assert.Equal(expected, PassiumPasswordBreachChecker.ToPasswordBreachStatus(status));
    }

    [Fact]
    internal void ToPasswordBreachStatus_OfAnUndefinedAnswer_Throws()
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => PassiumPasswordBreachChecker.ToPasswordBreachStatus((BreachStatus)3)
        );

        Assert.Equal("status", exception.ParamName);
    }

    [Fact]
    internal async Task CheckAsync_WithoutAPassword_Throws()
    {
        var exception = await Assert.ThrowsAsync<ArgumentNullException>(
            () => this.checker.CheckAsync(null!, TestContext.Current.CancellationToken)
        );

        Assert.Equal("password", exception.ParamName);
    }

    [Fact]
    internal async Task CheckAsync_OfAPasswordLongerThanPassiumChecks_Throws()
    {
        var exception = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => this.checker.CheckAsync(new string('a', PasswordToolkit.MaxLength + 1), TestContext.Current.CancellationToken)
        );

        Assert.Equal("password", exception.ParamName);
    }

    [Theory]
    [InlineData("well-formed")]
    [InlineData("longest")]
    [InlineData("unpaired high surrogate")]
    [InlineData("unpaired low surrogate")]
    [InlineData("surrogate pair")]
    internal async Task CheckAsync_HandsPassiumAWellFormedPasswordItAccepts(string shape)
    {
        var typed = shape switch
        {
            "longest" => new string('a', PasswordToolkit.MaxLength),
            "unpaired high surrogate" => "password" + (char)0xD800,
            "unpaired low surrogate" => (char)0xDC00 + "password",
            "surrogate pair" => "password" + char.ConvertFromUtf32(0x1F511),
            _ => "password",
        };
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        _ = await Assert.ThrowsAsync<TaskCanceledException>(() => this.checker.CheckAsync(typed, cancelled.Token));
    }
}
