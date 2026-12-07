using BackupZCrypt.Application.Passwords;

using NSubstitute;

namespace BackupZCrypt.Test.Unit.Application.Passwords;

/// <summary>
/// Unit tests for the password service's strength rating and password generation.
/// </summary>
/// <remarks>
/// The strength estimator is substituted; what zxcvbn rates real passwords is covered by the
/// estimator's own tests and by the integration tests.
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
    /// The substituted strength estimator the service rates passwords with.
    /// </summary>
    private readonly IPasswordStrengthEstimator estimator = Substitute.For<IPasswordStrengthEstimator>();

    /// <summary>
    /// The password service under test, built over <see cref="estimator"/>.
    /// </summary>
    private readonly PasswordService sut;

    /// <summary>
    /// Initializes a new instance of the <see cref="PasswordServiceTests"/> class.
    /// </summary>
    public PasswordServiceTests()
    {
        this.sut = new PasswordService(this.estimator);
    }

    [Theory]
    [InlineData(PasswordStrength.VeryWeak)]
    [InlineData(PasswordStrength.Weak)]
    [InlineData(PasswordStrength.Fair)]
    [InlineData(PasswordStrength.Good)]
    [InlineData(PasswordStrength.Strong)]
    internal void AnalyzePasswordStrength_ReturnsTheEstimatorsRatingForTheExactPassword(PasswordStrength strength)
    {
        _ = this.estimator.Estimate(" Kq7 mvB\t").Returns(strength);

        Assert.Equal(strength, this.sut.AnalyzePasswordStrength(" Kq7 mvB\t"));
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
}
