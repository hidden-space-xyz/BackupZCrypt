using BackupZCrypt.Application.Passwords;

using Passium;

using PassiumStrength = Passium.PasswordStrength;
using PasswordStrength = BackupZCrypt.Application.Passwords.PasswordStrength;

namespace BackupZCrypt.Infrastructure.Passwords;

/// <summary>
/// Rates password strength with Passium, taking the grade of the lower of its zxcvbn and Markov model
/// estimates as the <see cref="PasswordStrength"/> rating.
/// </summary>
internal sealed class PassiumPasswordStrengthEstimator : IPasswordStrengthEstimator
{
    /// <summary>
    /// The longest prefix of a password that is rated: the longest password Passium measures. Ignoring
    /// the rest of a longer password, which the request validator refuses anyway, can only understate
    /// it, never overrate it.
    /// </summary>
    internal const int MaxAnalyzedLength = PasswordToolkit.MaxLength;

    /// <summary>
    /// The first UTF-16 surrogate code unit.
    /// </summary>
    private const char FirstSurrogate = '\uD800';

    /// <summary>
    /// The last UTF-16 surrogate code unit.
    /// </summary>
    private const char LastSurrogate = '\uDFFF';

    /// <summary>
    /// The Unicode replacement character, which stands in for an unpaired surrogate.
    /// </summary>
    private const char ReplacementCharacter = '�';

    /// <inheritdoc/>
    public PasswordStrength Estimate(string password)
    {
        ArgumentNullException.ThrowIfNull(password);

        var analyzed = password.AsSpan(0, Math.Min(password.Length, MaxAnalyzedLength));

        if (!analyzed.ContainsAnyInRange(FirstSurrogate, LastSurrogate))
        {
            return Measure(analyzed);
        }

        var wellFormed = analyzed.ToArray();

        try
        {
            ReplaceUnpairedSurrogates(wellFormed);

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
    /// Rates a well-formed password with both of Passium's estimators.
    /// </summary>
    /// <param name="password">The password, at most <see cref="MaxAnalyzedLength"/> characters.</param>
    /// <returns>The rating of the lower estimate.</returns>
    private static PasswordStrength Measure(ReadOnlySpan<char> password)
    {
        return ToPasswordStrength(PasswordToolkit.MeasureStrength(password, AnalysisMethod.Both).Strength);
    }

    /// <summary>
    /// Replaces every unpaired surrogate of a password with <see cref="ReplacementCharacter"/>, which
    /// is what the key derivation encodes it as in UTF-8, so the rated password is the one that
    /// protects the archive. Passium refuses text that is not well-formed UTF-16, and a password field
    /// that cuts a pasted password at its maximum length can split a surrogate pair.
    /// </summary>
    /// <param name="password">The password to make well-formed in place.</param>
    private static void ReplaceUnpairedSurrogates(Span<char> password)
    {
        for (var i = 0; i < password.Length; i++)
        {
            if (char.IsHighSurrogate(password[i]) && i + 1 < password.Length && char.IsLowSurrogate(password[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(password[i]))
            {
                password[i] = ReplacementCharacter;
            }
        }
    }
}
