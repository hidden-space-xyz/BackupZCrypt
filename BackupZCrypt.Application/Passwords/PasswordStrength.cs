namespace BackupZCrypt.Application.Passwords;

/// <summary>
/// Rates the strength of a password from weakest to strongest, matching zxcvbn's 0 to 4 score.
/// </summary>
public enum PasswordStrength
{
    /// <summary>
    /// Too guessable: fewer than 10^3 guesses.
    /// </summary>
    VeryWeak = 0,

    /// <summary>
    /// Very guessable: fewer than 10^6 guesses.
    /// </summary>
    Weak = 1,

    /// <summary>
    /// Somewhat guessable: fewer than 10^8 guesses.
    /// </summary>
    Fair = 2,

    /// <summary>
    /// Safely unguessable: fewer than 10^10 guesses.
    /// </summary>
    Good = 3,

    /// <summary>
    /// Very unguessable: 10^10 guesses or more.
    /// </summary>
    Strong = 4,
}
