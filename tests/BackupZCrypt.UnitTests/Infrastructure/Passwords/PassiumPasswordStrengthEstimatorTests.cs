using BackupZCrypt.Infrastructure.Passwords;
using BackupZCrypt.TestUtilities.Data;

using PassiumStrength = Passium.PasswordStrength;
using PasswordStrength = BackupZCrypt.Application.Passwords.PasswordStrength;

namespace BackupZCrypt.UnitTests.Infrastructure.Passwords;

/// <summary>
/// Tests the strength rating of a password: the mapping of Passium's grades, and that a password too
/// long to measure whole or not well-formed is still rated rather than refused.
/// </summary>
public sealed class PassiumPasswordStrengthEstimatorTests
{
    private static readonly string Replacement = ((char)0xFFFD).ToString();

    private readonly PassiumPasswordStrengthEstimator estimator = new();

    [Theory]
    [InlineData(PassiumStrength.VeryWeak, PasswordStrength.VeryWeak)]
    [InlineData(PassiumStrength.Weak, PasswordStrength.Weak)]
    [InlineData(PassiumStrength.Fair, PasswordStrength.Fair)]
    [InlineData(PassiumStrength.Strong, PasswordStrength.Good)]
    [InlineData(PassiumStrength.VeryStrong, PasswordStrength.Strong)]
    internal void ToPasswordStrength_MapsEachGradeOntoTheSamePlaceOfTheZxcvbnScale(
        PassiumStrength grade,
        PasswordStrength expected
    )
    {
        Assert.Equal(expected, PassiumPasswordStrengthEstimator.ToPasswordStrength(grade));
        Assert.Equal((int)grade, (int)expected);
    }

    [Fact]
    internal void ToPasswordStrength_OfAnUndefinedGrade_Throws()
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => PassiumPasswordStrengthEstimator.ToPasswordStrength((PassiumStrength)5)
        );

        Assert.Equal("strength", exception.ParamName);
    }

    [Theory]
    [InlineData("", PasswordStrength.VeryWeak)]
    [InlineData(TestPasswords.Weak, PasswordStrength.VeryWeak)]
    [InlineData(TestPasswords.Strong, PasswordStrength.Strong)]
    [InlineData(TestPasswords.OtherStrong, PasswordStrength.Strong)]
    internal void Estimate_RatesCommonPasswordsWeakAndLongPassphrasesStrong(string password, PasswordStrength expected)
    {
        Assert.Equal(expected, this.estimator.Estimate(password));
    }

    [Fact]
    internal void Estimate_OfAPasswordLongerThanPassiumMeasures_RatesItsFirst256Characters()
    {
        var weakPrefix = new string('a', PassiumPasswordStrengthEstimator.MaxAnalyzedLength);

        var rating = this.estimator.Estimate(weakPrefix + TestPasswords.Strong);

        Assert.Equal(256, PassiumPasswordStrengthEstimator.MaxAnalyzedLength);
        Assert.Equal(this.estimator.Estimate(weakPrefix), rating);
        Assert.NotEqual(PasswordStrength.Strong, rating);
    }

    [Fact]
    internal void Estimate_OfAPasswordWithAnUnpairedSurrogate_RatesItAsTheKeyDerivationReadsIt()
    {
        var typed = TestPasswords.Strong + (char)0xD800;

        Assert.Equal(this.estimator.Estimate(TestPasswords.Strong + Replacement), this.estimator.Estimate(typed));
        Assert.Equal(this.estimator.Estimate("password" + Replacement), this.estimator.Estimate("password" + (char)0xDC00));
    }

    [Fact]
    internal void Estimate_WhenTheLengthLimitSplitsASurrogatePair_RatesTheHalfPairAsAReplacementCharacter()
    {
        var weakPrefix = new string('a', PassiumPasswordStrengthEstimator.MaxAnalyzedLength - 1);
        var emoji = char.ConvertFromUtf32(0x1F600);

        Assert.Equal(
            this.estimator.Estimate(weakPrefix + Replacement),
            this.estimator.Estimate(weakPrefix + emoji + TestPasswords.Strong)
        );
    }

    [Fact]
    internal void Estimate_WithoutAPassword_Throws()
    {
        Assert.Equal("password", Assert.Throws<ArgumentNullException>(() => this.estimator.Estimate(null!)).ParamName);
    }
}
