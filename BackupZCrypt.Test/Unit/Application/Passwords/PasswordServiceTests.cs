using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Passwords;

using NSubstitute;

namespace BackupZCrypt.Test.Unit.Application.Passwords;

/// <summary>
/// Unit tests for the password service's strength rating and password generation.
/// </summary>
/// <remarks>
/// The guess estimator is substituted, so these tests pin how an estimate becomes a rating, a score,
/// and tips; what zxcvbn estimates for real passwords is covered by the estimator's own tests and by
/// the integration tests. Non-ASCII test data is written as a Unicode escape rather than as a literal
/// character, so the fixture stays pure ASCII on disk and cannot be broken by a checkout or a build
/// that guesses the source encoding wrong.
/// </remarks>
public sealed class PasswordServiceTests
{
    /// <summary>
    /// The number of characters the composition test asks for. It is large enough that a missing class
    /// means the class is genuinely absent from the pool rather than unlucky: the scarcest class supplies
    /// ten of the eighty-eight symbols, so the odds of it never being drawn are about one in thirty billion.
    /// </summary>
    private const int CompositionSampleLength = 200;

    /// <summary>
    /// A password long enough and varied enough to earn no length or character-class tip, and free of
    /// any year, so every tip it receives comes from the estimated patterns.
    /// </summary>
    private const string RichPassword = "Kq7#mvBzR2!wpX9a";

    /// <summary>
    /// The estimate the substituted estimator returns unless a test sets another: a
    /// <see cref="PasswordStrength.Fair"/> password with no pattern.
    /// </summary>
    private const double DefaultGuessesLog10 = 12.0;

    /// <summary>
    /// The alphabet each character-class option is expected to contribute to a generated password. Driving
    /// the generation tests from this table means a new option cannot be added without deciding here which
    /// characters it brings, and a change to an existing alphabet has to be made in both places.
    /// </summary>
    private static readonly Dictionary<PasswordGenerationOptions, string> ClassAlphabets = new()
    {
        [PasswordGenerationOptions.IncludeUppercase] = "ABCDEFGHIJKLMNOPQRSTUVWXYZ",
        [PasswordGenerationOptions.IncludeLowercase] = "abcdefghijklmnopqrstuvwxyz",
        [PasswordGenerationOptions.IncludeNumbers] = "0123456789",
        [PasswordGenerationOptions.IncludeSpecialCharacters] = "!@#$%^&*()-_=+[]{}|;:,.<>?",
    };

    /// <summary>
    /// The substituted guess estimator the service rates passwords with.
    /// </summary>
    private readonly IPasswordGuessEstimator estimator = Substitute.For<IPasswordGuessEstimator>();

    /// <summary>
    /// The password service under test, built over <see cref="estimator"/>.
    /// </summary>
    private readonly PasswordService sut;

    /// <summary>
    /// Initializes a new instance of the <see cref="PasswordServiceTests"/> class, with an estimator
    /// that reports <see cref="DefaultGuessesLog10"/> and no pattern for every password.
    /// </summary>
    public PasswordServiceTests()
    {
        this.sut = new PasswordService(this.estimator);
        this.Estimating(DefaultGuessesLog10);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(" \t  ")]
    internal void AnalyzePasswordStrength_NullEmptyOrWhitespace_IsVeryWeakWithoutAskingTheEstimator(
        string? password
    )
    {
        var analysis = this.sut.AnalyzePasswordStrength(password!);

        Assert.Multiple(
            () => Assert.Equal(PasswordStrength.VeryWeak, analysis.Strength),
            () => Assert.Equal(0d, analysis.Score),
            () => Assert.Equal(0d, analysis.Entropy),
            () => Assert.Empty(analysis.Tips),
            () => Assert.Empty(this.estimator.ReceivedCalls())
        );
    }

    [Fact]
    internal void AnalyzePasswordStrength_SurroundingWhitespace_IsTrimmedBeforeTheEstimate()
    {
        _ = this.sut.AnalyzePasswordStrength("  Kq7 mvB\t");

        _ = this.estimator.Received(1).Estimate("Kq7 mvB");
    }

    [Theory]
    [InlineData(0.0, PasswordStrength.VeryWeak)]
    [InlineData(5.99, PasswordStrength.VeryWeak)]
    [InlineData(6.0, PasswordStrength.Weak)]
    [InlineData(9.99, PasswordStrength.Weak)]
    [InlineData(10.0, PasswordStrength.Fair)]
    [InlineData(13.99, PasswordStrength.Fair)]
    [InlineData(14.0, PasswordStrength.Good)]
    [InlineData(15.99, PasswordStrength.Good)]
    [InlineData(16.0, PasswordStrength.Strong)]
    [InlineData(64.0, PasswordStrength.Strong)]
    internal void AnalyzePasswordStrength_EstimatedGuesses_SetTheRating(
        double guessesLog10,
        PasswordStrength expected
    )
    {
        this.Estimating(guessesLog10);

        Assert.Equal(expected, this.sut.AnalyzePasswordStrength(RichPassword).Strength);
    }

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(7.0, 35.0)]
    [InlineData(12.3456, 61.73)]
    [InlineData(20.0, 100.0)]
    [InlineData(51.5, 100.0)]
    internal void AnalyzePasswordStrength_EstimatedGuesses_ScaleTheScoreUpToItsCeiling(
        double guessesLog10,
        double expectedScore
    )
    {
        this.Estimating(guessesLog10);

        Assert.Equal(expectedScore, this.sut.AnalyzePasswordStrength(RichPassword).Score, 1e-9);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(12.0)]
    [InlineData(51.5)]
    internal void AnalyzePasswordStrength_EstimatedGuesses_AreReportedAsBitsOfEntropy(double guessesLog10)
    {
        this.Estimating(guessesLog10);

        Assert.Equal(
            Math.Log2(Math.Pow(10, guessesLog10)),
            this.sut.AnalyzePasswordStrength(RichPassword).Entropy,
            1e-9
        );
    }

    [Fact]
    internal void AnalyzePasswordStrength_NegativeEstimate_IsTreatedAsASingleGuess()
    {
        this.Estimating(-3.0);

        var analysis = this.sut.AnalyzePasswordStrength(RichPassword);

        Assert.Multiple(
            () => Assert.Equal(PasswordStrength.VeryWeak, analysis.Strength),
            () => Assert.Equal(0d, analysis.Score),
            () => Assert.Equal(0d, analysis.Entropy)
        );
    }

    [Fact]
    internal void AnalyzePasswordStrength_StrongPassword_GetsNoTipsEvenWithPatternsAndFewClasses()
    {
        this.Estimating(16.0, PasswordPatterns.CommonWord | PasswordPatterns.Date);

        Assert.Empty(this.sut.AnalyzePasswordStrength("abc 1999").Tips);
    }

    [Fact]
    internal void AnalyzePasswordStrength_GoodPasswordWithoutPatterns_GetsNoTips()
    {
        this.Estimating(15.0);

        Assert.Empty(this.sut.AnalyzePasswordStrength(RichPassword).Tips);
    }

    [Theory]
    [InlineData(PasswordPatterns.CommonWord, MessageCode.TipAvoidCommonWords)]
    [InlineData(PasswordPatterns.Sequence, MessageCode.TipAvoidSequences)]
    [InlineData(PasswordPatterns.KeyboardPattern, MessageCode.TipAvoidSequences)]
    [InlineData(PasswordPatterns.Repetition, MessageCode.TipReduceRepeats)]
    [InlineData(PasswordPatterns.Date, MessageCode.TipAvoidYears)]
    internal void AnalyzePasswordStrength_EstimatedPattern_GetsItsTip(PasswordPatterns pattern, MessageCode tip)
    {
        this.Estimating(DefaultGuessesLog10, pattern);

        Assert.Equal([tip], this.sut.AnalyzePasswordStrength(RichPassword).Tips);
    }

    [Fact]
    internal void AnalyzePasswordStrength_SequenceAndKeyboardPattern_ShareOneTip()
    {
        this.Estimating(DefaultGuessesLog10, PasswordPatterns.Sequence | PasswordPatterns.KeyboardPattern);

        Assert.Equal([MessageCode.TipAvoidSequences], this.sut.AnalyzePasswordStrength(RichPassword).Tips);
    }

    [Fact]
    internal void AnalyzePasswordStrength_ShortCommonWord_PutsThePatternTipsBeforeLengthAndClassTips()
    {
        this.Estimating(1.0, PasswordPatterns.CommonWord | PasswordPatterns.Repetition);

        var tips = this.sut.AnalyzePasswordStrength("password").Tips;

        Assert.Equal(
            [
                MessageCode.TipAvoidCommonWords,
                MessageCode.TipReduceRepeats,
                MessageCode.TipIncreaseLength,
                MessageCode.TipAddUppercase,
                MessageCode.TipAddDigits,
                MessageCode.TipAddSymbols,
                MessageCode.TipMoreVariety,
            ],
            tips
        );
    }

    [Theory]
    [InlineData("Kq7#mvBzR2!wp")]
    [InlineData("Kq7#mvBzR2!w")]
    internal void AnalyzePasswordStrength_ShorterThanFourteenCharacters_IsAdvisedToGrow(string password)
    {
        Assert.Contains(MessageCode.TipIncreaseLength, this.sut.AnalyzePasswordStrength(password).Tips);
    }

    [Fact]
    internal void AnalyzePasswordStrength_FourteenCharacters_IsNotAdvisedToGrow()
    {
        Assert.DoesNotContain(
            MessageCode.TipIncreaseLength,
            this.sut.AnalyzePasswordStrength("Kq7#mvBzR2!wpX").Tips
        );
    }

    [Fact]
    internal void AnalyzePasswordStrength_OnlySymbols_AsksForEveryOtherClass()
    {
        var tips = this.sut.AnalyzePasswordStrength("~~~~~~~~").Tips;

        Assert.Multiple(
            () => Assert.Contains(MessageCode.TipAddUppercase, tips),
            () => Assert.Contains(MessageCode.TipAddLowercase, tips),
            () => Assert.Contains(MessageCode.TipAddDigits, tips),
            () => Assert.DoesNotContain(MessageCode.TipAddSymbols, tips)
        );
    }

    [Theory]
    [InlineData("Kq7mvBzR2wpX9`")]
    [InlineData("Kq7mvBzR2wpX9~")]
    [InlineData("Kq7mvB zR2wpX9")]
    internal void AnalyzePasswordStrength_BacktickTildeOrSpace_CountAsSymbols(string password)
    {
        Assert.DoesNotContain(MessageCode.TipAddSymbols, this.sut.AnalyzePasswordStrength(password).Tips);
    }

    [Theory]
    [InlineData("Kq7mvBé", false)]
    [InlineData("Kq7mvBx", true)]
    [InlineData("kq7mvbxé", true)]
    internal void AnalyzePasswordStrength_NonAsciiCharacter_CountsAsAClassOfItsOwn(
        string password,
        bool expectsMoreVariety
    )
    {
        var tips = this.sut.AnalyzePasswordStrength(password).Tips;

        Assert.Equal(expectsMoreVariety, tips.Contains(MessageCode.TipMoreVariety));
    }

    [Fact]
    internal void AnalyzePasswordStrength_SixteenCharactersOfFewClasses_IsNotAskedForMoreVariety()
    {
        Assert.DoesNotContain(
            MessageCode.TipMoreVariety,
            this.sut.AnalyzePasswordStrength("kqmvbzrwpxagtnhd").Tips
        );
    }

    [Theory]
    [InlineData("Summer2024!")]
    [InlineData("Summer 2024!")]
    [InlineData("x1999y")]
    internal void AnalyzePasswordStrength_YearGluedToLetters_IsStillDetected(string password)
    {
        Assert.Contains(MessageCode.TipAvoidYears, this.sut.AnalyzePasswordStrength(password).Tips);
    }

    [Theory]
    [InlineData("1999summer!")]
    [InlineData("Summer!2024")]
    [InlineData("2024")]
    internal void AnalyzePasswordStrength_YearAtEitherEnd_IsStillDetected(string password)
    {
        Assert.Contains(MessageCode.TipAvoidYears, this.sut.AnalyzePasswordStrength(password).Tips);
    }

    [Theory]
    [InlineData("Ab#120245xyQ")]
    [InlineData("Ab#19999xyQ")]
    [InlineData("Ab#199xyQ")]
    [InlineData("Ab#1234xyQ")]
    [InlineData("Ab#2199xyQ")]
    [InlineData("Ab#1899xyQ")]
    internal void AnalyzePasswordStrength_NumberThatIsNotAFourDigitYear_IsNotMistakenForAYear(string password)
    {
        Assert.DoesNotContain(MessageCode.TipAvoidYears, this.sut.AnalyzePasswordStrength(password).Tips);
    }

    [Fact]
    internal void AnalyzePasswordStrength_YearAndEstimatedDate_GiveTheTipOnce()
    {
        this.Estimating(DefaultGuessesLog10, PasswordPatterns.Date);

        var tips = this.sut.AnalyzePasswordStrength("Kq7#mvBzR2!w1984").Tips;

        Assert.Single(tips, MessageCode.TipAvoidYears);
    }

    [Fact]
    internal void GeneratePassword_UppercaseOnly_ProducesOnlyUppercaseLetters()
    {
        var password = this.sut.GeneratePassword(40, PasswordGenerationOptions.IncludeUppercase);

        Assert.All(password, static c => Assert.InRange(c, 'A', 'Z'));
    }

    [Fact]
    internal void GeneratePassword_NumbersOnly_ProducesOnlyDigits()
    {
        var password = this.sut.GeneratePassword(40, PasswordGenerationOptions.IncludeNumbers);

        Assert.All(password, static c => Assert.InRange(c, '0', '9'));
    }

    [Fact]
    internal void GeneratePassword_ExcludeSimilarCharacters_OmitsAmbiguousCharacters()
    {
        const string Ambiguous = "il1Lo0O";

        var password = this.sut.GeneratePassword(
            200,
            PasswordGenerationOptions.IncludeUppercase
                | PasswordGenerationOptions.IncludeLowercase
                | PasswordGenerationOptions.IncludeNumbers
                | PasswordGenerationOptions.ExcludeSimilarCharacters
        );

        Assert.DoesNotContain(password, c => Ambiguous.Contains(c, StringComparison.Ordinal));
    }

    [Fact]
    internal void GeneratePassword_NoneOption_Throws()
    {
        _ = Assert.Throws<ArgumentException>(
            () => this.sut.GeneratePassword(16, PasswordGenerationOptions.None)
        );
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    internal void GeneratePassword_NonPositiveLength_Throws(int length)
    {
        _ = Assert.Throws<ArgumentOutOfRangeException>(
            () => this.sut.GeneratePassword(length, PasswordGenerationOptions.IncludeLowercase)
        );
    }

    [Fact]
    internal void GeneratePassword_SuccessiveCalls_ProduceDifferentResults()
    {
        const PasswordGenerationOptions Options =
            PasswordGenerationOptions.IncludeUppercase
            | PasswordGenerationOptions.IncludeLowercase
            | PasswordGenerationOptions.IncludeNumbers
            | PasswordGenerationOptions.IncludeSpecialCharacters;

        var first = this.sut.GeneratePassword(32, Options);
        var second = this.sut.GeneratePassword(32, Options);

        Assert.NotEqual(first, second);
    }

    [Fact]
    internal void GeneratePassword_EveryClassRequested_DrawsFromEachOfThemAndFromNothingElse()
    {
        var options = ClassAlphabets.Keys.Aggregate(
            PasswordGenerationOptions.None,
            static (combined, option) => combined | option
        );
        var unionAlphabet = string.Concat(ClassAlphabets.Values);

        var password = this.sut.GeneratePassword(CompositionSampleLength, options);

        Assert.Multiple(
            () => Assert.Equal(CompositionSampleLength, password.Length),
            () =>
                Assert.DoesNotContain(
                    password,
                    c => !unionAlphabet.Contains(c, StringComparison.Ordinal)
                ),
            () =>
                Assert.All(
                    ClassAlphabets.Values,
                    alphabet =>
                        Assert.Contains(password, c => alphabet.Contains(c, StringComparison.Ordinal))
                )
        );
    }

    [Fact]
    internal void GeneratePassword_OnlyTheExclusionOptionRequested_ThrowsInsteadOfReturningAnEmptyPassword()
    {
        var exception = Assert.Throws<ArgumentException>(
            () => this.sut.GeneratePassword(16, PasswordGenerationOptions.ExcludeSimilarCharacters)
        );

        Assert.Multiple(
            () => Assert.Equal("options", exception.ParamName),
            () =>
                Assert.Contains(
                    "No characters available",
                    exception.Message,
                    StringComparison.Ordinal
                )
        );
    }

    [Fact]
    internal void GeneratePassword_EveryGenerationOption_IsAccountedForByTheAlphabetTable()
    {
        var accountedFor = ClassAlphabets
            .Keys.Append(PasswordGenerationOptions.None)
            .Append(PasswordGenerationOptions.ExcludeSimilarCharacters);

        Assert.Equivalent(accountedFor, Enum.GetValues<PasswordGenerationOptions>(), strict: true);
    }

    /// <summary>
    /// Makes the substituted estimator report the given estimate for every password.
    /// </summary>
    /// <param name="guessesLog10">The estimated guesses, as a base-10 logarithm.</param>
    /// <param name="patterns">The patterns the estimate reports.</param>
    private void Estimating(double guessesLog10, PasswordPatterns patterns = PasswordPatterns.None)
    {
        _ = this.estimator.Estimate(Arg.Any<string>())
            .Returns(new PasswordGuessEstimate(guessesLog10, patterns));
    }
}
