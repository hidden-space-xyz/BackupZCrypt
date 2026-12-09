namespace BackupZCrypt.Application.Passwords;

/// <summary>
/// Rates password strength, checks passwords against known data breaches, and generates random
/// passwords from configurable character sets.
/// </summary>
public interface IPasswordService
{
    /// <summary>
    /// Rates how hard a password would be to guess.
    /// </summary>
    /// <param name="password">The password to rate; an empty password is <see cref="PasswordStrength.VeryWeak"/>.</param>
    /// <returns>The strength rating.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="password"/> is <see langword="null"/>.</exception>
    public PasswordStrength AnalyzePasswordStrength(string password);

    /// <summary>
    /// Checks whether a password appears in a public corpus of passwords exposed in data breaches,
    /// disclosing no more than a short prefix of its hash. Check a password once, when it is submitted,
    /// never on every keystroke.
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
    public Task<PasswordBreachStatus> CheckPasswordBreachAsync(string password, CancellationToken cancellationToken);

    /// <summary>
    /// Generates a cryptographically random password of the requested length in which every selected
    /// character class appears at least once.
    /// </summary>
    /// <param name="length">
    /// The number of characters the generated password must contain, from
    /// <see cref="PasswordConstants.MinLength"/> to <see cref="PasswordConstants.MaxLength"/>.
    /// </param>
    /// <param name="options">The flags selecting which character classes to include.</param>
    /// <returns>A randomly generated password.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="length"/> is outside the accepted password lengths.
    /// </exception>
    /// <exception cref="ArgumentException"><paramref name="options"/> selects no character class.</exception>
    public string GeneratePassword(int length, PasswordGenerationOptions options);
}
