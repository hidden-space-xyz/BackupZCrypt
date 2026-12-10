using BackupZCrypt.Application.Passwords;

using Passium;

using PassiumStrength = Passium.PasswordStrength;
using PasswordStrength = BackupZCrypt.Application.Passwords.PasswordStrength;

namespace BackupZCrypt.Infrastructure.Passwords;

/// <summary>
/// Rates password strength with Passium's zxcvbn estimator, which knows the common words and names of
/// 23 languages, taking its grade as the <see cref="PasswordStrength"/> rating.
/// </summary>
internal sealed class PassiumPasswordStrengthEstimator : IPasswordStrengthEstimator
{
    /// <summary>
    /// The longest prefix of a password that is rated: the longest password Passium measures. Ignoring
    /// the rest of a longer password, which the request validator refuses anyway, can only understate
    /// it, never overrate it.
    /// </summary>
    internal const int MaxAnalyzedLength = PasswordToolkit.MaxLength;

    /// <inheritdoc/>
    public PasswordStrength Estimate(string password)
    {
        ArgumentNullException.ThrowIfNull(password);

        var analyzed = password.AsSpan(0, Math.Min(password.Length, MaxAnalyzedLength));

        if (!WellFormedPassword.HasSurrogates(analyzed))
        {
            return Measure(analyzed);
        }

        var wellFormed = analyzed.ToArray();

        try
        {
            WellFormedPassword.ReplaceUnpairedSurrogates(wellFormed);

            return Measure(wellFormed);
        }
        finally
        {
            Array.Clear(wellFormed);
        }
    }

    /// <summary>
    /// Converts a Passium strength grade to the application's rating. Both follow the zxcvbn 0 to 4
    /// scale, under different names for the two highest grades.
    /// </summary>
    /// <param name="strength">The Passium grade.</param>
    /// <returns>The rating on the same scale.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="strength"/> is not a defined grade.</exception>
    internal static PasswordStrength ToPasswordStrength(PassiumStrength strength)
    {
        return strength switch
        {
            PassiumStrength.VeryWeak => PasswordStrength.VeryWeak,
            PassiumStrength.Weak => PasswordStrength.Weak,
            PassiumStrength.Fair => PasswordStrength.Fair,
            PassiumStrength.Strong => PasswordStrength.Good,
            PassiumStrength.VeryStrong => PasswordStrength.Strong,
            _ => throw new ArgumentOutOfRangeException(
                nameof(strength),
                strength,
                "The strength grade is not defined."
            ),
        };
    }

    /// <summary>
    /// Rates a well-formed password with Passium.
    /// </summary>
    /// <param name="password">The password, at most <see cref="MaxAnalyzedLength"/> characters.</param>
    /// <returns>The rating of Passium's estimate.</returns>
    private static PasswordStrength Measure(ReadOnlySpan<char> password)
    {
        return ToPasswordStrength(PasswordToolkit.MeasureStrength(password).Strength);
    }
}
