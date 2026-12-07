using BackupZCrypt.Application.Passwords;
using BackupZCrypt.Test.Common;

using Microsoft.Extensions.DependencyInjection;

namespace BackupZCrypt.Test.Integration;

/// <summary>
/// End-to-end tests of password strength as the application wires it: the password service rating
/// passwords with the real zxcvbn estimator.
/// </summary>
/// <remarks>
/// The UI culture is pinned because it selects the dictionaries.
/// </remarks>
[SetCulture("en-US")]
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
    [InlineData("P@ssw0rd2024!", PasswordStrength.Fair)]
    [InlineData("Tq9#bxW2!kR5@m", PasswordStrength.Strong)]
    internal async Task AnalyzePasswordStrength_Password_IsRatedByZxcvbn(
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
    internal async Task AnalyzePasswordStrength_SpanishUi_RatesSpanishWordsWithTheSpanishDictionaries()
    {
        await using var provider = TestHost.CreateProvider();

        var strength = provider.GetRequiredService<IPasswordService>().AnalyzePasswordStrength("desarrollador");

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
