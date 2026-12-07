using BackupZCrypt.Application.Passwords;
using BackupZCrypt.Test.Common;

using Microsoft.Extensions.DependencyInjection;

namespace BackupZCrypt.Test.Integration;

/// <summary>
/// End-to-end tests of password strength as the application wires it: the password service rating
/// the estimates of the real zxcvbn estimator.
/// </summary>
/// <remarks>
/// Non-ASCII test data is written as a Unicode escape so the fixture stays pure ASCII on disk.
/// </remarks>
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
    [InlineData("Summer2024!")]
    [InlineData("P@ssw0rd2024!")]
    [InlineData("Password123456789!")]
    [InlineData("Qwertyuiop1234567890!")]
    [InlineData("Barcelona2010!!")]
    [InlineData("Liverpool1892!")]
    [InlineData("Adm1n2024!")]
    [InlineData("Contraseña2024!")]
    [InlineData("BackupZCrypt2024!")]
    [InlineData("1qaz2wsx3edc4rfv")]
    [InlineData("!QAZ2wsx#EDC4rfv")]
    [InlineData("Tr0ub4dor&3")]
    [InlineData("te quiero mucho mi amor")]
    [InlineData("i love my dog so much")]
    [InlineData("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789")]
    internal async Task AnalyzePasswordStrength_WellKnownPasswordPattern_DrawsTheWeakPasswordWarning(
        string password
    )
    {
        await using var provider = TestHost.CreateProvider();

        var analysis = provider.GetRequiredService<IPasswordService>().AnalyzePasswordStrength(password);

        Assert.True(
            analysis.Strength < PasswordStrength.Good,
            $"{password} was rated {analysis.Strength} at {analysis.Entropy:0.0} bits."
        );
    }

    [Fact]
    internal async Task AnalyzePasswordStrength_FamousPassphrase_IsNotRatedStrong()
    {
        await using var provider = TestHost.CreateProvider();

        var analysis = provider
            .GetRequiredService<IPasswordService>()
            .AnalyzePasswordStrength("correct horse battery staple");

        Assert.True(analysis.Strength < PasswordStrength.Strong, $"Rated {analysis.Strength}.");
    }

    [Theory]
    [InlineData("Tq9#bxW2!kR5@m", PasswordStrength.Good)]
    [InlineData("Kq7#mvBzR2!wpX9a", PasswordStrength.Strong)]
    internal async Task AnalyzePasswordStrength_RandomPassword_IsRatedByItsLength(
        string password,
        PasswordStrength expected
    )
    {
        await using var provider = TestHost.CreateProvider();

        var analysis = provider.GetRequiredService<IPasswordService>().AnalyzePasswordStrength(password);

        Assert.Equal(expected, analysis.Strength);
    }

    [Fact]
    internal async Task GeneratePassword_CreatePageLength_IsRatedStrongWithoutTips()
    {
        await using var provider = TestHost.CreateProvider();
        var service = provider.GetRequiredService<IPasswordService>();

        var analysis = service.AnalyzePasswordStrength(service.GeneratePassword(50, GeneratorOptions));

        Assert.Multiple(
            () => Assert.Equal(PasswordStrength.Strong, analysis.Strength),
            () => Assert.Empty(analysis.Tips)
        );
    }
}
