using BackupZCrypt.Application.Passwords;

using Passium;

namespace BackupZCrypt.Infrastructure.Passwords;

/// <summary>
/// Checks passwords against the Have I Been Pwned Pwned Passwords corpus with Passium, which sends only
/// the first 5 hexadecimal characters of the password's SHA-1 hash over HTTPS and reports any failure
/// of the service as <see cref="PasswordBreachStatus.Unavailable"/>, never as
/// <see cref="PasswordBreachStatus.NotBreached"/>.
/// </summary>
internal sealed class PassiumPasswordBreachChecker : IPasswordBreachChecker
{
    /// <inheritdoc/>
    public async Task<PasswordBreachStatus> CheckAsync(string password, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(password.Length, PasswordToolkit.MaxLength, nameof(password));

        if (!WellFormedPassword.HasSurrogates(password))
        {
            return ToPasswordBreachStatus(await PasswordToolkit.CheckBreachAsync(password, cancellationToken));
        }

        var wellFormed = password.ToCharArray();

        try
        {
            WellFormedPassword.ReplaceUnpairedSurrogates(wellFormed);

            return ToPasswordBreachStatus(await PasswordToolkit.CheckBreachAsync(wellFormed, cancellationToken));
        }
        finally
        {
            Array.Clear(wellFormed);
        }
    }

    /// <summary>
    /// Converts a Passium breach status to the application's.
    /// </summary>
    /// <param name="status">The Passium status.</param>
    /// <returns>The same status.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="status"/> is not a defined status.</exception>
    internal static PasswordBreachStatus ToPasswordBreachStatus(BreachStatus status)
    {
        return status switch
        {
            BreachStatus.Unavailable => PasswordBreachStatus.Unavailable,
            BreachStatus.NotBreached => PasswordBreachStatus.NotBreached,
            BreachStatus.Breached => PasswordBreachStatus.Breached,
            _ => throw new ArgumentOutOfRangeException(
                nameof(status),
                status,
                "The breach status is not defined."
            ),
        };
    }
}
