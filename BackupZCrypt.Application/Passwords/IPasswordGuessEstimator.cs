namespace BackupZCrypt.Application.Passwords;

/// <summary>
/// Estimates how many guesses an attacker would need to find a password, pricing it the way a
/// cracker orders its guesses: dictionary words, well-known passwords, names, keyboard patterns,
/// sequences, repeats, and dates before blind brute force.
/// </summary>
public interface IPasswordGuessEstimator
{
    /// <summary>
    /// Estimates the guesses needed to find the password and names the predictable patterns found in it.
    /// </summary>
    /// <param name="password">The password to estimate; an empty password needs a single guess.</param>
    /// <returns>The estimated guesses, as a base-10 logarithm, and the patterns found.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="password"/> is <see langword="null"/>.</exception>
    public PasswordGuessEstimate Estimate(string password);
}
