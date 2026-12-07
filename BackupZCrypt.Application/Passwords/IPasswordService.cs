namespace BackupZCrypt.Application.Passwords;

/// <summary>
/// Rates password strength and generates random passwords from configurable character sets.
/// </summary>
public interface IPasswordService
{
    /// <summary>
    /// Rates how hard a password would be to guess.
    /// </summary>
    /// <param name="password">The password to rate.</param>
    /// <returns>The strength rating.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="password"/> is <see langword="null"/>.</exception>
    public PasswordStrength AnalyzePasswordStrength(string password);

    /// <summary>
    /// Generates a cryptographically random password of the requested length.
    /// </summary>
    /// <param name="length">The number of characters the generated password must contain.</param>
    /// <param name="options">The flags selecting which character classes to include and exclusions to apply.</param>
    /// <returns>A randomly generated password.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="length"/> is zero or negative.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="options"/> selects no character class, or its exclusions leave no character to
    /// draw from.
    /// </exception>
    public string GeneratePassword(int length, PasswordGenerationOptions options);
}
