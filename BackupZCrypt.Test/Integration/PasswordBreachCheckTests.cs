using BackupZCrypt.Application.Passwords;
using BackupZCrypt.Test.Common;

using Microsoft.Extensions.DependencyInjection;

namespace BackupZCrypt.Test.Integration;

/// <summary>
/// End-to-end tests of the password breach check as the application wires it: the password service
/// checking passwords with the real Passium checker.
/// </summary>
/// <remarks>
/// Tests must not depend on the network, so every check is cancelled before it starts. Passium validates
/// the password before it looks at the token, so a cancellation shows the password reached it well-formed.
/// </remarks>
public sealed class PasswordBreachCheckTests
{
    [Fact]
    internal async Task CheckPasswordBreachAsync_PasswordSplitAtTheMaximumLength_ReachesPassiumWellFormed()
    {
        await using var provider = TestHost.CreateProvider();
        using CancellationTokenSource cancellation = new();
        await cancellation.CancelAsync();
        var password = new string('a', PasswordConstants.MaxLength - 1) + '\uD83D';

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => provider.GetRequiredService<IPasswordService>().CheckPasswordBreachAsync(password, cancellation.Token)
        );
    }

    [Fact]
    internal async Task CheckPasswordBreachAsync_PasswordLongerThanTheMaximum_IsRefused()
    {
        await using var provider = TestHost.CreateProvider();

        _ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => provider.GetRequiredService<IPasswordService>().CheckPasswordBreachAsync(
                new string('a', PasswordConstants.MaxLength + 1),
                TestContext.Current.CancellationToken
            )
        );
    }
}
