using BackupZCrypt.Application.Passwords;

using Zxcvbn.Matcher.Matches;

namespace BackupZCrypt.Infrastructure.Passwords;

/// <summary>
/// Estimates password guesses with zxcvbn, Dropbox's pattern-matching estimator, which prices a
/// password at the cheapest way to build it from dictionary words, well-known passwords, names,
/// keyboard patterns, sequences, repeats, and dates, falling back to brute force only for what
/// matches none of them.
/// </summary>
/// <remarks>
/// zxcvbn prices every space between words as a brute-forced character, so a sentence of common
/// words is credited with thousands of times the guesses its words alone need. A password with
/// whitespace is therefore also estimated with its whitespace removed, and the cheaper of the two
/// estimates is kept: an attacker combining words tries the usual separators for little extra cost.
/// </remarks>
internal sealed class ZxcvbnPasswordGuessEstimator : IPasswordGuessEstimator
{
    /// <summary>
    /// The longest prefix of a password that is analyzed. zxcvbn's matching grows much faster than
    /// the length: 64 characters take tens of milliseconds at worst, a few hundred take seconds, and
    /// the estimate runs on every keystroke. Ignoring the rest of a longer password can only
    /// understate it, never overrate it.
    /// </summary>
    internal const int MaxAnalyzedLength = 64;

    /// <summary>
    /// The shortest matched stretch reported as a pattern: a doubled letter or a two-letter word
    /// turns up in random passwords too, and is not worth a tip.
    /// </summary>
    private const int MinimumPatternLength = 3;

    /// <summary>
    /// The words an attacker on this application's archives would try before any dictionary: the
    /// product's own name, and the Spanish words for "password", which zxcvbn's English dictionaries
    /// lack. They are ranked from most to least likely.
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

    /// <inheritdoc/>
    public PasswordGuessEstimate Estimate(string password)
    {
        ArgumentNullException.ThrowIfNull(password);

        var analyzed = password[..Math.Min(password.Length, MaxAnalyzedLength)];
        var whole = Evaluate(analyzed);

        if (!analyzed.Any(char.IsWhiteSpace))
        {
            return whole;
        }

        var joined = Evaluate(string.Concat(analyzed.Where(static c => !char.IsWhiteSpace(c))));

        return new PasswordGuessEstimate(
            Math.Min(whole.GuessesLog10, joined.GuessesLog10),
            whole.Patterns | joined.Patterns
        );
    }

    /// <summary>
    /// Runs zxcvbn over a password, which it cannot do for an empty one.
    /// </summary>
    /// <param name="password">The password to evaluate.</param>
    /// <returns>The estimated guesses and the patterns zxcvbn priced the password with.</returns>
    private static PasswordGuessEstimate Evaluate(string password)
    {
        if (password.Length == 0)
        {
            return new PasswordGuessEstimate(0, PasswordPatterns.None);
        }

        var result = Zxcvbn.Core.EvaluatePassword(password, ContextWords);
        var patterns = result
            .MatchSequence.Where(static match => match.Token.Length >= MinimumPatternLength)
            .Aggregate(PasswordPatterns.None, static (found, match) => found | PatternOf(match));

        return new PasswordGuessEstimate(result.GuessesLog10, patterns);
    }

    /// <summary>
    /// Names the pattern a zxcvbn match stands for.
    /// </summary>
    /// <param name="match">A match from the sequence zxcvbn priced the password with.</param>
    /// <returns>The pattern, or <see cref="PasswordPatterns.None"/> for a brute-forced stretch.</returns>
    private static PasswordPatterns PatternOf(Match match)
    {
        return match switch
        {
            DictionaryMatch => PasswordPatterns.CommonWord,
            SequenceMatch => PasswordPatterns.Sequence,
            SpatialMatch => PasswordPatterns.KeyboardPattern,
            RepeatMatch => PasswordPatterns.Repetition,
            DateMatch or RegexMatch => PasswordPatterns.Date,
            _ => PasswordPatterns.None,
        };
    }
}
