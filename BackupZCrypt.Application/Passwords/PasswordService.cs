using System.Security.Cryptography;
using System.Text;

namespace BackupZCrypt.Application.Passwords;

/// <summary>
/// Rates password strength with an <see cref="IPasswordStrengthEstimator"/> and generates random
/// passwords from selectable character classes using a cryptographic RNG.
/// </summary>
/// <param name="strengthEstimator">Rates how hard a password would be to guess.</param>
internal sealed class PasswordService(IPasswordStrengthEstimator strengthEstimator) : IPasswordService
{
    /// <summary>
    /// The uppercase letters the generator draws from.
    /// </summary>
    private const string UppercaseChars = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";

    /// <summary>
    /// The lowercase letters the generator draws from.
    /// </summary>
    private const string LowercaseChars = "abcdefghijklmnopqrstuvwxyz";

    /// <summary>
    /// The digits the generator draws from.
    /// </summary>
    private const string NumberChars = "0123456789";

    /// <summary>
    /// The punctuation the generator draws from.
    /// </summary>
    private const string SpecialChars = "!@#$%^&*()-_=+[]{}|;:,.<>?";

    /// <summary>
    /// The characters that are easy to confuse when read back by eye, removed from the generator alphabet when
    /// <see cref="PasswordGenerationOptions.ExcludeSimilarCharacters"/> is set.
    /// </summary>
    private const string SimilarChars = "il1Lo0O";

    /// <inheritdoc/>
    public PasswordStrength AnalyzePasswordStrength(string password)
    {
        return strengthEstimator.Estimate(password);
    }

    /// <summary>
    /// Generates a random password of the given length, drawing every character uniformly and
    /// independently from the selected character classes with the platform's cryptographic random
    /// number generator.
    /// </summary>
    /// <param name="length">The number of characters to generate; must be positive.</param>
    /// <param name="options">The flags selecting which character classes to include and exclusions to apply.</param>
    /// <returns>A cryptographically random password.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="length"/> is zero or negative.</exception>
    /// <exception cref="ArgumentException">No character class is selected, or the resulting character set is empty.</exception>
    public string GeneratePassword(int length, PasswordGenerationOptions options)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);

        if (options is PasswordGenerationOptions.None)
        {
            throw new ArgumentException(
                "At least one character type must be selected.",
                nameof(options)
            );
        }

        var availableChars = BuildCharacterSet(options);

        if (string.IsNullOrEmpty(availableChars))
        {
            throw new ArgumentException(
                "No characters available for password generation with the given options.",
                nameof(options)
            );
        }

        return RandomNumberGenerator.GetString(availableChars, length);
    }

    /// <summary>
    /// Builds the characters a generated password draws from.
    /// </summary>
    /// <param name="options">The flags selecting which character classes to include and exclusions to apply.</param>
    /// <returns>The selected characters, which may be empty.</returns>
    private static string BuildCharacterSet(PasswordGenerationOptions options)
    {
        StringBuilder charSet = new();

        if (options.HasFlag(PasswordGenerationOptions.IncludeUppercase))
        {
            _ = charSet.Append(UppercaseChars);
        }

        if (options.HasFlag(PasswordGenerationOptions.IncludeLowercase))
        {
            _ = charSet.Append(LowercaseChars);
        }

        if (options.HasFlag(PasswordGenerationOptions.IncludeNumbers))
        {
            _ = charSet.Append(NumberChars);
        }

        if (options.HasFlag(PasswordGenerationOptions.IncludeSpecialCharacters))
        {
            _ = charSet.Append(SpecialChars);
        }

        var availableChars = charSet.ToString();

        if (options.HasFlag(PasswordGenerationOptions.ExcludeSimilarCharacters))
        {
            availableChars = new string([
                .. availableChars.Where(c => !SimilarChars.Contains(c, StringComparison.Ordinal)),
            ]);
        }

        return availableChars;
    }
}
