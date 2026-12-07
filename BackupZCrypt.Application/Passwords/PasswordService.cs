using System.Security.Cryptography;
using System.Text;

using BackupZCrypt.Application.Common;

namespace BackupZCrypt.Application.Passwords;

/// <summary>
/// Rates password strength from the number of guesses an attacker would need, as priced by a
/// pattern-aware <see cref="IPasswordGuessEstimator"/>, and generates random passwords from
/// selectable character classes using a cryptographic RNG.
/// </summary>
/// <remarks>
/// The ratings are set for the threat an archive faces: an offline attack on a stolen copy that
/// nothing throttles but the key derivation, and that can run for as long as the attacker likes.
/// An attacker testing a million guesses a second, a large GPU farm against a memory-hard
/// derivation, needs about three years for 10^14 guesses and three centuries for 10^16; anything
/// below 10^10 falls within hours.
/// </remarks>
/// <param name="guessEstimator">Estimates how many guesses a password would take to find.</param>
internal sealed class PasswordService(IPasswordGuessEstimator guessEstimator) : IPasswordService
{
    /// <summary>
    /// The upper bound of the strength score scale reported to the user.
    /// </summary>
    private const double MaxScore = 100.0;

    /// <summary>
    /// The estimated guesses, as a base-10 logarithm, at which the score reaches its maximum.
    /// </summary>
    private const double PerfectGuessesLog10 = 20.0;

    /// <summary>
    /// The fewest estimated guesses, as a base-10 logarithm, rated <see cref="PasswordStrength.Strong"/>:
    /// out of reach for centuries.
    /// </summary>
    private const double StrongGuessesLog10 = 16.0;

    /// <summary>
    /// The fewest estimated guesses, as a base-10 logarithm, rated <see cref="PasswordStrength.Good"/>:
    /// years of work for a large attacker. Every weaker rating draws a warning before a backup is created.
    /// </summary>
    private const double GoodGuessesLog10 = 14.0;

    /// <summary>
    /// The fewest estimated guesses, as a base-10 logarithm, rated <see cref="PasswordStrength.Fair"/>:
    /// beyond a quick offline attack, though not beyond a determined one.
    /// </summary>
    private const double FairGuessesLog10 = 10.0;

    /// <summary>
    /// The fewest estimated guesses, as a base-10 logarithm, rated <see cref="PasswordStrength.Weak"/>;
    /// anything fewer could be guessed even online and is <see cref="PasswordStrength.VeryWeak"/>.
    /// </summary>
    private const double WeakGuessesLog10 = 6.0;

    /// <summary>
    /// The length below which a password is advised to grow: the shortest random password that reaches
    /// <see cref="GoodGuessesLog10"/> on its length alone.
    /// </summary>
    private const int RecommendedLength = 14;

    /// <summary>
    /// The length below which a password drawn from fewer than <see cref="MinCategoriesForVariety"/>
    /// character classes is advised to use more of them.
    /// </summary>
    private const int VarietyLength = 16;

    /// <summary>
    /// The number of character classes a password shorter than <see cref="VarietyLength"/> should use.
    /// </summary>
    private const int MinCategoriesForVariety = 4;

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

    /// <summary>
    /// The pattern tips, in the order they are shown: what makes a password guessable comes before
    /// advice on its length and character classes.
    /// </summary>
    private static readonly (PasswordPatterns Patterns, MessageCode Tip)[] PatternTips =
    [
        (PasswordPatterns.CommonWord, MessageCode.TipAvoidCommonWords),
        (PasswordPatterns.Sequence | PasswordPatterns.KeyboardPattern, MessageCode.TipAvoidSequences),
        (PasswordPatterns.Repetition, MessageCode.TipReduceRepeats),
        (PasswordPatterns.Date, MessageCode.TipAvoidYears),
    ];

    /// <summary>
    /// Rates a password by the guesses an attacker would need to find it, with tips for a password
    /// short of <see cref="PasswordStrength.Strong"/>.
    /// </summary>
    /// <param name="password">The password to analyze; leading and trailing whitespace is ignored.</param>
    /// <returns>
    /// The strength rating, a score from 0 to 100, the estimated guesses expressed as bits of entropy,
    /// and localizable tips.
    /// </returns>
    public PasswordStrengthAnalysis AnalyzePasswordStrength(string password)
    {
        if (string.IsNullOrWhiteSpace(password))
        {
            return new PasswordStrengthAnalysis(PasswordStrength.VeryWeak, 0, 0, []);
        }

        var trimmed = password.Trim();
        var estimate = guessEstimator.Estimate(trimmed);
        var guessesLog10 = Math.Max(0, estimate.GuessesLog10);
        var strength = GetStrength(guessesLog10);
        var score = Math.Min(MaxScore, guessesLog10 / PerfectGuessesLog10 * MaxScore);
        IReadOnlyList<MessageCode> tips =
            strength is PasswordStrength.Strong ? [] : BuildTips(trimmed, estimate.Patterns);

        return new PasswordStrengthAnalysis(
            strength,
            Math.Round(score, 2, MidpointRounding.ToEven),
            guessesLog10 * Math.Log2(10),
            tips
        );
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

    /// <summary>
    /// Maps the estimated guesses onto the coarse strength rating shown to the user.
    /// </summary>
    /// <param name="guessesLog10">The estimated guesses, as a base-10 logarithm.</param>
    /// <returns>The rating the estimate falls into.</returns>
    private static PasswordStrength GetStrength(double guessesLog10)
    {
        return guessesLog10 switch
        {
            >= StrongGuessesLog10 => PasswordStrength.Strong,
            >= GoodGuessesLog10 => PasswordStrength.Good,
            >= FairGuessesLog10 => PasswordStrength.Fair,
            >= WeakGuessesLog10 => PasswordStrength.Weak,
            _ => PasswordStrength.VeryWeak,
        };
    }

    /// <summary>
    /// Reports which character classes a password uses.
    /// </summary>
    /// <param name="password">The password to inspect.</param>
    /// <returns>The character classes present in the password.</returns>
    private static PasswordComposition Compose(string password)
    {
        return new PasswordComposition(
            password.Any(char.IsAsciiLetterUpper),
            password.Any(char.IsAsciiLetterLower),
            password.Any(char.IsAsciiDigit),
            password.Any(static c => c is >= ' ' and <= '~' && !char.IsAsciiLetterOrDigit(c)),
            password.Any(static c => !char.IsAscii(c))
        );
    }

    /// <summary>
    /// Counts the four-digit years in the 1900-2099 range that are not part of a longer number,
    /// wherever they sit — <c>Summer2024</c> included — since birth and current years are among the
    /// most guessable substrings a password can contain.
    /// </summary>
    /// <param name="password">The password to inspect.</param>
    /// <returns>The number of runs of exactly four ASCII digits that begin with 19 or 20.</returns>
    private static int CountYears(string password)
    {
        var count = 0;
        var start = 0;

        while (start < password.Length)
        {
            var end = start;
            while (end < password.Length && char.IsAsciiDigit(password[end]))
            {
                end++;
            }

            if (end - start == 4 && password.AsSpan(start, 2) is "19" or "20")
            {
                count++;
            }

            start = end + 1;
        }

        return count;
    }

    /// <summary>
    /// Selects the message codes for the improvement advice that applies to this password, which the Desktop
    /// layer resolves into translated text.
    /// </summary>
    /// <param name="password">The password the advice is about.</param>
    /// <param name="patterns">The predictable patterns the guess estimate found.</param>
    /// <returns>The applicable tips, in the order they are shown.</returns>
    private static List<MessageCode> BuildTips(string password, PasswordPatterns patterns)
    {
        if (CountYears(password) > 0)
        {
            patterns |= PasswordPatterns.Date;
        }

        List<MessageCode> tips =
        [
            .. PatternTips.Where(entry => (patterns & entry.Patterns) != 0).Select(static entry => entry.Tip),
        ];

        if (password.Length < RecommendedLength)
        {
            tips.Add(MessageCode.TipIncreaseLength);
        }

        var composition = Compose(password);

        if (!composition.HasUpper)
        {
            tips.Add(MessageCode.TipAddUppercase);
        }

        if (!composition.HasLower)
        {
            tips.Add(MessageCode.TipAddLowercase);
        }

        if (!composition.HasDigit)
        {
            tips.Add(MessageCode.TipAddDigits);
        }

        if (!composition.HasSpecial)
        {
            tips.Add(MessageCode.TipAddSymbols);
        }

        if (composition.CategoryCount < MinCategoriesForVariety && password.Length < VarietyLength)
        {
            tips.Add(MessageCode.TipMoreVariety);
        }

        return tips;
    }
}
