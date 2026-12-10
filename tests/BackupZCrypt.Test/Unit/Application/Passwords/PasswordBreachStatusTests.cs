using BackupZCrypt.Application.Passwords;

namespace BackupZCrypt.Test.Unit.Application.Passwords;

/// <summary>
/// Unit tests for <see cref="PasswordBreachStatus"/>.
/// </summary>
public sealed class PasswordBreachStatusTests
{
    [Fact]
    internal void Default_IsUnavailable_SoAStatusNeverSetDoesNotReadAsSafe()
    {
        Assert.Equal(PasswordBreachStatus.Unavailable, default(PasswordBreachStatus));
    }
}
