namespace BackupZCrypt.Application.Passwords;

/// <summary>
/// Rates how hard a password would be to guess.
/// </summary>
public interface IPasswordStrengthEstimator
{
    /// <summary>
    /// Rates the strength of a password.
    /// </summary>
    /// <param name="password">The password to rate; an empty password is <see cref="PasswordStrength.VeryWeak"/>.</param>
    /// <returns>The strength rating.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="password"/> is <see langword="null"/>.</exception>
    public PasswordStrength Estimate(string password);
}
