using BackupZCrypt.Application.Passwords;
using BackupZCrypt.Infrastructure.Passwords;

namespace BackupZCrypt.Test.Unit.Infrastructure.Passwords;

/// <summary>
/// Unit tests for the zxcvbn guess estimator, run against the real zxcvbn library.
/// </summary>
/// <remarks>
/// zxcvbn is deterministic, so the estimates asserted here are exact. Non-ASCII test data is written
/// as a Unicode escape so the fixture stays pure ASCII on disk.
/// </remarks>
public sealed class ZxcvbnPasswordGuessEstimatorTests
{
    /// <summary>
    /// A random password zxcvbn finds no pattern in, so it prices every character as brute force.
    /// </summary>
    private const string RandomPassword = "Kq7#mvBzR2!wpX9a";

    /// <summary>
    /// The estimator under test; it is stateless.
    /// </summary>
    private readonly ZxcvbnPasswordGuessEstimator sut = new();

    [Fact]
    internal void Estimate_NullPassword_Throws()
    {
        _ = Assert.Throws<ArgumentNullException>(() => this.sut.Estimate(null!));
    }

    [Fact]
    internal void Estimate_EmptyPassword_NeedsASingleGuessAndHasNoPattern()
    {
        Assert.Equal(new PasswordGuessEstimate(0, PasswordPatterns.None), this.sut.Estimate(string.Empty));
    }

    [Fact]
    internal void Estimate_OnlyWhitespace_NeedsASingleGuess()
    {
        Assert.Equal(0, this.sut.Estimate("   ").GuessesLog10);
    }

    [Fact]
    internal void Estimate_RandomPassword_IsPricedAsBruteForceWithoutPatterns()
    {
        Assert.Equal(new PasswordGuessEstimate(16, PasswordPatterns.None), this.sut.Estimate(RandomPassword));
    }

    [Theory]
    [InlineData("password", PasswordPatterns.CommonWord)]
    [InlineData("drowssap", PasswordPatterns.CommonWord)]
    [InlineData("p@ssw0rd", PasswordPatterns.CommonWord)]
    [InlineData("abcdefgh", PasswordPatterns.Sequence)]
    [InlineData("xdr5tgbhu8", PasswordPatterns.KeyboardPattern)]
    [InlineData("aaaaaaaa", PasswordPatterns.Repetition)]
    [InlineData("19/12/1990", PasswordPatterns.Date)]
    [InlineData("Kq7mvB#1984x6835", PasswordPatterns.Date)]
    internal void Estimate_PredictablePassword_NamesItsPattern(string password, PasswordPatterns expected)
    {
        Assert.Equal(expected, this.sut.Estimate(password).Patterns);
    }

    [Fact]
    internal void Estimate_MatchShorterThanThreeCharacters_IsNotReportedAsAPattern()
    {
        var estimate = this.sut.Estimate("zz");

        Assert.Multiple(
            () => Assert.True(estimate.GuessesLog10 < 2, $"zxcvbn priced zz at 10^{estimate.GuessesLog10}."),
            () => Assert.Equal(PasswordPatterns.None, estimate.Patterns)
        );
    }

    [Theory]
    [InlineData("Contraseña2024!")]
    [InlineData("contrasena")]
    [InlineData("MiClave2024")]
    [InlineData("BackupZCrypt2024!")]
    internal void Estimate_ApplicationContextWord_IsPricedAsACommonWord(string password)
    {
        var estimate = this.sut.Estimate(password);

        Assert.Multiple(
            () => Assert.True(estimate.GuessesLog10 < 9, $"{password} was priced at 10^{estimate.GuessesLog10}."),
            () => Assert.True(estimate.Patterns.HasFlag(PasswordPatterns.CommonWord))
        );
    }

    [Theory]
    [InlineData("te quiero mucho mi amor", "tequieromuchomiamor")]
    [InlineData("correct horse battery staple", "correcthorsebatterystaple")]
    [InlineData("Kq7#mvB on R2!wpX9", "Kq7#mvBonR2!wpX9")]
    internal void Estimate_WordsSeparatedByWhitespace_CostNoMoreThanTheWordsJoined(
        string spaced,
        string joined
    )
    {
        var spacedEstimate = this.sut.Estimate(spaced);
        var joinedEstimate = this.sut.Estimate(joined);

        Assert.Multiple(
            () => Assert.Equal(joinedEstimate.GuessesLog10, spacedEstimate.GuessesLog10),
            () => Assert.True(spacedEstimate.Patterns.HasFlag(joinedEstimate.Patterns))
        );
    }

    [Fact]
    internal void Estimate_PasswordLongerThanTheAnalyzedPrefix_IsEstimatedFromThePrefixAlone()
    {
        var prefix = string.Concat(Enumerable.Repeat(RandomPassword, 4));
        var longPassword = prefix + string.Concat(Enumerable.Repeat("4@8(3601!|7$+2%", 60));

        var estimate = this.sut.Estimate(longPassword);

        Assert.Multiple(
            () => Assert.Equal(ZxcvbnPasswordGuessEstimator.MaxAnalyzedLength, prefix.Length),
            () => Assert.Equal(this.sut.Estimate(prefix), estimate)
        );
    }
}
