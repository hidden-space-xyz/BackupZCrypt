namespace BackupZCrypt.Application.Passwords;

/// <summary>
/// Rates password strength with an <see cref="IPasswordStrengthEstimator"/>, checks passwords against
/// known data breaches with an <see cref="IPasswordBreachChecker"/>, and generates random passwords
/// with an <see cref="IPasswordGenerator"/>, refusing a request for a password the request validator
/// would not accept.
/// </summary>
/// <param name="strengthEstimator">Rates how hard a password would be to guess.</param>
/// <param name="breachChecker">Checks passwords against a public corpus of breached passwords.</param>
/// <param name="generator">Generates random passwords from selectable character classes.</param>
internal sealed class PasswordService(
    IPasswordStrengthEstimator strengthEstimator,
    IPasswordBreachChecker breachChecker,
    IPasswordGenerator generator
) : IPasswordService
{
    /// <summary>
    /// Every character class a generated password can draw from.
    /// </summary>
    private const PasswordGenerationOptions CharacterClasses =
        PasswordGenerationOptions.IncludeUppercase
        | PasswordGenerationOptions.IncludeLowercase
        | PasswordGenerationOptions.IncludeNumbers
        | PasswordGenerationOptions.IncludeSpecialCharacters;

    /// <inheritdoc/>
    public PasswordStrength AnalyzePasswordStrength(string password)
    {
        return strengthEstimator.Estimate(password);
    }

    /// <inheritdoc/>
    public Task<PasswordBreachStatus> CheckPasswordBreachAsync(string password, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(password.Length, PasswordConstants.MaxLength, nameof(password));

        return breachChecker.CheckAsync(password, cancellationToken);
    }

    /// <inheritdoc/>
    public string GeneratePassword(int length, PasswordGenerationOptions options)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(length, PasswordConstants.MinLength);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, PasswordConstants.MaxLength);

        if ((options & CharacterClasses) is PasswordGenerationOptions.None)
        {
            throw new ArgumentException(
                "At least one character type must be selected.",
                nameof(options)
            );
        }

        return generator.Generate(length, options & CharacterClasses);
    }
}
