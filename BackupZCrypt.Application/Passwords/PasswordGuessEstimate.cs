namespace BackupZCrypt.Application.Passwords;

/// <summary>
/// How many guesses an attacker would need to find a password, and which predictable patterns make
/// it cheaper than its length suggests.
/// </summary>
/// <param name="GuessesLog10">
/// The base-10 logarithm of the estimated number of guesses, never negative: 12 means about a
/// trillion guesses.
/// </param>
/// <param name="Patterns">The predictable patterns the estimate found in the password.</param>
public sealed record class PasswordGuessEstimate(double GuessesLog10, PasswordPatterns Patterns);
