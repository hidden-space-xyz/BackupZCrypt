namespace BackupZCrypt.Application.Passwords;

/// <summary>
/// Checks passwords against a public corpus of passwords exposed in data breaches.
/// </summary>
public interface IPasswordBreachChecker
{
    /// <summary>
    /// Checks whether a password appears in the corpus, disclosing no more than a short prefix of its
    /// hash.
    /// </summary>
    /// <param name="password">The password, at most <see cref="PasswordConstants.MaxLength"/> characters.</param>
    /// <param name="cancellationToken">A token to cancel the check.</param>
    /// <returns>
    /// Whether the password was breached, or <see cref="PasswordBreachStatus.Unavailable"/> when the
    /// corpus could not be consulted.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="password"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="password"/> is longer than <see cref="PasswordConstants.MaxLength"/>.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public Task<PasswordBreachStatus> CheckAsync(string password, CancellationToken cancellationToken);
}
