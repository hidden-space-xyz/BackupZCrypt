using BackupZCrypt.Application.Passwords;

namespace BackupZCrypt.TestUtilities.Fakes;

/// <summary>
/// An offline breach checker that reports every password as not breached.
/// </summary>
public sealed class StubPasswordBreachChecker : IPasswordBreachChecker
{
    /// <inheritdoc />
    public Task<PasswordBreachStatus> CheckAsync(string password, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(password);
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult(PasswordBreachStatus.NotBreached);
    }
}
