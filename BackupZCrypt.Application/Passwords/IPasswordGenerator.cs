namespace BackupZCrypt.Application.Passwords;

/// <summary>
/// Generates random passwords from selectable character classes.
/// </summary>
public interface IPasswordGenerator
{
    /// <summary>
    /// Generates a cryptographically random password in which every selected character class appears
    /// at least once.
    /// </summary>
    /// <param name="length">
    /// The number of characters, from <see cref="PasswordConstants.MinLength"/> to
    /// <see cref="PasswordConstants.MaxLength"/>.
    /// </param>
    /// <param name="options">The flags selecting which character classes to include; at least one.</param>
    /// <returns>A randomly generated password.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="length"/> is outside the accepted password lengths, or <paramref name="options"/>
    /// selects no character class.
    /// </exception>
    public string Generate(int length, PasswordGenerationOptions options);
}
