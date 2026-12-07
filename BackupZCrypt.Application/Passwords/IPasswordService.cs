namespace BackupZCrypt.Application.Passwords;

/// <summary>
/// Rates password strength and generates random passwords from configurable character sets.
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
