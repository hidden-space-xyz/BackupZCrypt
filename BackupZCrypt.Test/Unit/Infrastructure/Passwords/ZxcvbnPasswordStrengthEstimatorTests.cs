using System.Globalization;

using BackupZCrypt.Application.Passwords;
using BackupZCrypt.Infrastructure.Passwords;
using BackupZCrypt.Test.Common;

namespace BackupZCrypt.Test.Unit.Infrastructure.Passwords;

/// <summary>
/// Unit tests for the zxcvbn strength estimator, run against the real Zxcvbn.NET library.
/// </summary>
/// <remarks>
/// zxcvbn is deterministic, so the ratings asserted here are exact. The UI culture selects the
/// dictionaries, so every test names it.
/// </remarks>
public sealed class ZxcvbnPasswordStrengthEstimatorTests
{
    /// <summary>
    /// The UI culture that selects the English dictionaries.
    /// </summary>
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");

    /// <summary>
    /// The estimator under test.
    /// </summary>
    private readonly ZxcvbnPasswordStrengthEstimator sut = new();

    [Fact]
    internal void Estimate_NullPassword_Throws()
    {
        _ = Assert.Throws<ArgumentNullException>(() => this.sut.Estimate(null!, English));
    }

    [Fact]
    internal void Estimate_NullCulture_Throws()
    {
        _ = Assert.Throws<ArgumentNullException>(() => this.sut.Estimate("password", null!));
    }

    [Fact]
    internal void Estimate_EmptyPassword_IsVeryWeak()
    {
        Assert.Equal(PasswordStrength.VeryWeak, this.sut.Estimate(string.Empty, English));
    }

    [Theory]
    [InlineData("password", PasswordStrength.VeryWeak)]
    [InlineData("   ", PasswordStrength.VeryWeak)]
    [InlineData("Kq7#mv", PasswordStrength.Weak)]
    [InlineData("Summer2024!", PasswordStrength.Fair)]
    [InlineData("Barcelona2010!!", PasswordStrength.Good)]
    [InlineData("Kq7#mvBzR2!wpX9a", PasswordStrength.Strong)]
    internal void Estimate_Password_IsRatedByTheZxcvbnScore(string password, PasswordStrength expected)
    {
        Assert.Equal(expected, this.sut.Estimate(password, English));
    }

    [Theory]
    [InlineData("Contraseña")]
    [InlineData("contrasena")]
    [InlineData("clave")]
    internal void Estimate_ApplicationContextWord_IsVeryWeak(string password)
    {
        Assert.Equal(PasswordStrength.VeryWeak, this.sut.Estimate(password, English));
    }

    [Theory]
    [InlineData("es-ES", "desarrollador", PasswordStrength.Weak)]
    [InlineData("es-MX", "desarrollador", PasswordStrength.Weak)]
    [InlineData("es", "thoroughfare", PasswordStrength.Strong)]
    [InlineData("en-US", "desarrollador", PasswordStrength.Strong)]
    [InlineData("en-GB", "thoroughfare", PasswordStrength.Weak)]
    [InlineData("fr-FR", "thoroughfare", PasswordStrength.Weak)]
    [InlineData("", "thoroughfare", PasswordStrength.Weak)]
    internal void Estimate_UiCulture_UsesSpanishDictionariesForSpanishAndEnglishOtherwise(
        string culture,
        string password,
        PasswordStrength expected
    )
    {
        Assert.Equal(expected, this.sut.Estimate(password, CultureInfo.GetCultureInfo(culture)));
    }

    [Fact]
    [SetCulture("es-ES")]
    internal void Estimate_WithoutACulture_UsesTheCurrentUiCulture()
    {
        Assert.Equal(PasswordStrength.Weak, ((IPasswordStrengthEstimator)this.sut).Estimate("desarrollador"));
    }

    [Fact]
    internal void Estimate_StrengthBeyondTheFirstCharacters_IsCounted()
    {
        var password = string.Concat(Enumerable.Repeat("password", 8)) + "Kq7#mvBzR2!wpX9a";

        Assert.Equal(PasswordStrength.Strong, this.sut.Estimate(password, English));
    }

    [Fact]
    internal void Estimate_PasswordLongerThanTheMaximumLength_IsRatedFromThePrefixAlone()
    {
        var prefix = string.Concat(Enumerable.Repeat("password", 32));

        Assert.Multiple(
            () => Assert.Equal(PasswordConstants.MaxLength, ZxcvbnPasswordStrengthEstimator.MaxAnalyzedLength),
            () => Assert.Equal(PasswordConstants.MaxLength, prefix.Length),
            () => Assert.Equal(PasswordStrength.VeryWeak, this.sut.Estimate(prefix + "Kq7#mvBzR2!wpX9a", English))
        );
    }
}
