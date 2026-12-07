using System.Globalization;

using BackupZCrypt.Application.Passwords;

using Zxcvbn;

namespace BackupZCrypt.Infrastructure.Passwords;

/// <summary>
/// Rates password strength with Zxcvbn.NET, a port of the zxcvbn-ts pattern-matching estimator,
/// taking its 0 to 4 score as the <see cref="PasswordStrength"/> rating. The dictionaries follow the
/// language the application is shown in: Spanish for a Spanish UI culture, English otherwise, which is
/// also the language the application falls back to.
/// </summary>
internal sealed class ZxcvbnPasswordStrengthEstimator : IPasswordStrengthEstimator
{
    /// <summary>
    /// The longest prefix of a password that is analyzed: the longest password accepted. zxcvbn's
    /// matching grows much faster than the length, and the rating runs on every keystroke, so this
    /// bounds the time a keystroke can take, up to about 300 milliseconds at this length, while text
    /// typed beyond the limit is still being rejected. Ignoring the rest of a longer password can only
    /// understate it, never overrate it.
    /// </summary>
    internal const int MaxAnalyzedLength = PasswordConstants.MaxLength;

    /// <summary>
    /// The words an attacker on this application's archives would try before any dictionary: the
    /// product's own name, and the Spanish words for "password", which the English dictionaries lack.
    /// </summary>
    private static readonly string[] ContextWords =
    [
        "contraseña",
        "contrasena",
        "clave",
        "backupzcrypt",
        "backup",
        "zcrypt",
    ];

    /// <summary>
    /// The analyzer with the English dictionaries, built on first use.
    /// </summary>
    private readonly Lazy<ZxcvbnAnalyzer> englishAnalyzer = new(static () => new ZxcvbnAnalyzer());

    /// <summary>
    /// The analyzer with the Spanish dictionaries, built on first use.
    /// </summary>
    private readonly Lazy<ZxcvbnAnalyzer> spanishAnalyzer = new(static () =>
        new ZxcvbnAnalyzer(new ZxcvbnOptions { Language = ZxcvbnLanguage.Spanish })
    );

    /// <inheritdoc/>
    public PasswordStrength Estimate(string password)
    {
        return this.Estimate(password, CultureInfo.CurrentUICulture);
    }

    /// <summary>
    /// Rates the strength of a password with the dictionaries of the given UI culture.
    /// </summary>
    /// <param name="password">The password to rate; an empty password is <see cref="PasswordStrength.VeryWeak"/>.</param>
    /// <param name="culture">The UI culture whose language selects the dictionaries.</param>
    /// <returns>The strength rating.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="password"/> or <paramref name="culture"/> is <see langword="null"/>.</exception>
    internal PasswordStrength Estimate(string password, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentNullException.ThrowIfNull(culture);

        var analyzer = string.Equals(culture.TwoLetterISOLanguageName, "es", StringComparison.Ordinal)
            ? this.spanishAnalyzer.Value
            : this.englishAnalyzer.Value;
        var analyzed = password[..Math.Min(password.Length, MaxAnalyzedLength)];

        return (PasswordStrength)analyzer.Evaluate(analyzed, ContextWords).Score;
    }
}
