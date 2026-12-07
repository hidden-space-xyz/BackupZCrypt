using BackupZCrypt.Application.Passwords;
using BackupZCrypt.Test.Common;

using Microsoft.Extensions.DependencyInjection;

namespace BackupZCrypt.Test.Integration;

/// <summary>
/// End-to-end tests of password strength as the application wires it: the password service rating
/// passwords with the real Passium estimators.
/// </summary>
public sealed class PasswordStrengthTests
{
    /// <summary>
    /// The character classes the create page's generator draws from.
    /// </summary>
    private const PasswordGenerationOptions GeneratorOptions =
        PasswordGenerationOptions.IncludeUppercase
        | PasswordGenerationOptions.IncludeLowercase
        | PasswordGenerationOptions.IncludeNumbers
        | PasswordGenerationOptions.IncludeSpecialCharacters;

    [Theory]
    [InlineData("123456", PasswordStrength.VeryWeak)]
    [InlineData("1qaz2wsx3edc4rfv", PasswordStrength.Weak)]
    [InlineData("Kq7#mvB", PasswordStrength.Fair)]
    [InlineData("Kq7#mvBzR", PasswordStrength.Good)]
    [InlineData("Tq9#bxW2!kR5@m", PasswordStrength.Strong)]
    internal async Task AnalyzePasswordStrength_Password_IsRatedByPassium(
        string password,
        PasswordStrength expected
    )
    {
        await using var provider = TestHost.CreateProvider();

        var strength = provider.GetRequiredService<IPasswordService>().AnalyzePasswordStrength(password);

        Assert.Equal(expected, strength);
    }

    [Fact]
    [SetCulture("es-ES")]
    internal async Task AnalyzePasswordStrength_SpanishUi_RatesAsTheEnglishUiDoes()
    {
        await using var provider = TestHost.CreateProvider();

        var strength = provider.GetRequiredService<IPasswordService>().AnalyzePasswordStrength("1qaz2wsx3edc4rfv");

        Assert.Equal(PasswordStrength.Weak, strength);
    }

    [Fact]
    internal async Task GeneratePassword_CreatePageLength_IsRatedStrong()
    {
        await using var provider = TestHost.CreateProvider();
        var service = provider.GetRequiredService<IPasswordService>();

        var strength = service.AnalyzePasswordStrength(service.GeneratePassword(50, GeneratorOptions));

        Assert.Equal(PasswordStrength.Strong, strength);
    }
}
