using BackupZCrypt.Infrastructure.Passwords;

using Passium;

using PassiumStrength = Passium.PasswordStrength;
using PasswordStrength = BackupZCrypt.Application.Passwords.PasswordStrength;

namespace BackupZCrypt.Test.Unit.Infrastructure.Passwords;

/// <summary>
/// Unit tests for the Passium strength estimator, run against the real Passium library.
/// </summary>
/// <remarks>
/// Passium's estimator is deterministic, so the ratings asserted here are exact. No password holds a
/// year, whose rating would drift with the current date. Unpaired surrogates are built in the test
/// body, because theory data is serialized as UTF-8, which cannot carry them.
/// </remarks>
public sealed class PassiumPasswordStrengthEstimatorTests
{
    /// <summary>
    /// The estimator under test.
    /// </summary>
    private readonly PassiumPasswordStrengthEstimator sut = new();

    [Fact]
    internal void Estimate_NullPassword_Throws()
    {
        _ = Assert.Throws<ArgumentNullException>(() => this.sut.Estimate(null!));
    }

    [Fact]
    internal void Estimate_EmptyPassword_IsVeryWeak()
    {
        Assert.Equal(PasswordStrength.VeryWeak, this.sut.Estimate(string.Empty));
    }

    [Theory]
    [InlineData("password", PasswordStrength.VeryWeak)]
    [InlineData("   ", PasswordStrength.VeryWeak)]
    [InlineData("Kq7#mv", PasswordStrength.Weak)]
    [InlineData("Kq7#mvB", PasswordStrength.Fair)]
    [InlineData("Kq7#mvBzR", PasswordStrength.Good)]
    [InlineData("Kq7#mvBzR2!wpX9a", PasswordStrength.Strong)]
    internal void Estimate_Password_IsRatedByPassium(string password, PasswordStrength expected)
    {
        Assert.Equal(expected, this.sut.Estimate(password));
    }

    [Theory]
    [InlineData("contraseña")]
    [InlineData("desarrollador")]
    [InlineData("Entwickler")]
    internal void Estimate_CommonWordOfAnotherLanguage_IsWeak(string password)
    {
        Assert.Equal(PasswordStrength.Weak, this.sut.Estimate(password));
    }

    [Fact]
    internal void Estimate_StrengthBeyondTheFirstCharacters_IsCounted()
    {
        var password = string.Concat(Enumerable.Repeat("password", 8)) + "Kq7#mvBzR2!wpX9a";

        Assert.Equal(PasswordStrength.Strong, this.sut.Estimate(password));
    }

    [Fact]
    internal void Estimate_PasswordLongerThanPassiumMeasures_IsRatedFromThePrefixAlone()
    {
        var prefix = string.Concat(Enumerable.Repeat("password", 32));

        Assert.Multiple(
            () => Assert.Equal(PasswordToolkit.MaxLength, PassiumPasswordStrengthEstimator.MaxAnalyzedLength),
            () => Assert.Equal(PassiumPasswordStrengthEstimator.MaxAnalyzedLength, prefix.Length),
            () => Assert.Equal(PasswordStrength.VeryWeak, this.sut.Estimate(prefix + "Kq7#mvBzR2!wpX9a"))
        );
    }

    [Fact]
    internal void Estimate_SurrogatePairSplitByTheMaximumLength_IsRatedWithTheReplacementCharacter()
    {
        var prefix = new string('a', PassiumPasswordStrengthEstimator.MaxAnalyzedLength - 1);

        Assert.Equal(this.sut.Estimate(prefix + '�'), this.sut.Estimate(prefix + "\U0001F600"));
    }

    [Theory]
    [InlineData("password", 0xD83D, "")]
    [InlineData("", 0xDE00, "password")]
    [InlineData("x", 0xD83D, "password")]
    [InlineData("", 0xD83D, "Kq7#mv")]
    internal void Estimate_UnpairedSurrogate_IsRatedAsTheReplacementCharacter(
        string before,
        int surrogate,
        string after
    )
    {
        var password = before + (char)surrogate + after;

        Assert.Equal(this.sut.Estimate(before + '�' + after), this.sut.Estimate(password));
    }

    [Fact]
    internal void Estimate_SurrogatePairsBesideAnUnpairedSurrogate_AreKept()
    {
        const string Pairs = "\U0001F409\U0001F525\U0001F3B8\U0001F335";

        Assert.Multiple(
            () => Assert.Equal(PasswordStrength.Weak, this.sut.Estimate(Pairs + "\uD83D")),
            () => Assert.Equal(PasswordStrength.VeryWeak, this.sut.Estimate(new string('�', Pairs.Length + 1)))
        );
    }

    [Theory]
    [InlineData(PassiumStrength.VeryWeak, PasswordStrength.VeryWeak)]
    [InlineData(PassiumStrength.Weak, PasswordStrength.Weak)]
    [InlineData(PassiumStrength.Fair, PasswordStrength.Fair)]
    [InlineData(PassiumStrength.Strong, PasswordStrength.Good)]
    [InlineData(PassiumStrength.VeryStrong, PasswordStrength.Strong)]
    internal void ToPasswordStrength_PassiumGrade_KeepsItsPlaceOnTheScale(
        PassiumStrength grade,
        PasswordStrength expected
    )
    {
        Assert.Equal(expected, PassiumPasswordStrengthEstimator.ToPasswordStrength(grade));
    }

    [Fact]
    internal void ToPasswordStrength_UndefinedGrade_Throws()
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => PassiumPasswordStrengthEstimator.ToPasswordStrength((PassiumStrength)5)
        );

        Assert.Equal("strength", exception.ParamName);
    }

    [Fact]
    internal void ToPasswordStrength_PassiumGrades_AreTheFiveTheTheoryMaps()
    {
        PassiumStrength[] mapped =
        [
            PassiumStrength.VeryWeak,
            PassiumStrength.Weak,
            PassiumStrength.Fair,
            PassiumStrength.Strong,
            PassiumStrength.VeryStrong,
        ];

        Assert.Equivalent(mapped, Enum.GetValues<PassiumStrength>(), strict: true);
    }
}
