using BackupZCrypt.Application.Passwords;

namespace BackupZCrypt.TestUtilities.Fakes;

/// <summary>
/// An offline breach checker that answers with a fixed status and counts the passwords it was asked about.
/// </summary>
public sealed class StubPasswordBreachChecker : IPasswordBreachChecker
{
    private int callCount;

    /// <summary>
    /// Gets or sets the status every check returns.
    /// </summary>
    public PasswordBreachStatus Status { get; set; } = PasswordBreachStatus.NotBreached;

    /// <summary>
    /// Gets how many checks were made.
    /// </summary>
    public int CallCount => Volatile.Read(ref this.callCount);

    /// <inheritdoc />
    public Task<PasswordBreachStatus> CheckAsync(string password, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(password);
        cancellationToken.ThrowIfCancellationRequested();

        _ = Interlocked.Increment(ref this.callCount);
        return Task.FromResult(this.Status);
    }
}
