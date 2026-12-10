using BackupZCrypt.Application.Passwords;
using BackupZCrypt.Infrastructure.Passwords;

namespace BackupZCrypt.UnitTests.Infrastructure.Passwords;

/// <summary>
/// Tests password generation: the length bounds, and that a password holds every selected character
/// class and nothing else.
/// </summary>
public sealed class PassiumPasswordGeneratorTests
{
    private const string Uppercase = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";

    private const string Lowercase = "abcdefghijklmnopqrstuvwxyz";

    private const string Digits = "0123456789";

    private const string Symbols = "!\"#$%&'()*+,-./:;<=>?@[\\]^_`{|}~";

    private readonly PassiumPasswordGenerator generator = new();

    [Theory]
    [InlineData(PasswordGenerationOptions.IncludeUppercase, 8)]
    [InlineData(PasswordGenerationOptions.IncludeLowercase, 64)]
    [InlineData(PasswordGenerationOptions.IncludeNumbers, 32)]
    [InlineData(PasswordGenerationOptions.IncludeSpecialCharacters, 32)]
    [InlineData(PasswordGenerationOptions.IncludeUppercase | PasswordGenerationOptions.IncludeNumbers, 8)]
    [InlineData(PasswordGenerationOptions.IncludeLowercase | PasswordGenerationOptions.IncludeSpecialCharacters, 40)]
    [InlineData(
        PasswordGenerationOptions.IncludeUppercase
            | PasswordGenerationOptions.IncludeLowercase
            | PasswordGenerationOptions.IncludeNumbers
            | PasswordGenerationOptions.IncludeSpecialCharacters,
        8
    )]
    [InlineData(
        PasswordGenerationOptions.IncludeUppercase
            | PasswordGenerationOptions.IncludeLowercase
            | PasswordGenerationOptions.IncludeNumbers
            | PasswordGenerationOptions.IncludeSpecialCharacters,
        256
    )]
    internal void Generate_DrawsEverySelectedClassAndNoOtherCharacter(PasswordGenerationOptions options, int length)
    {
        var password = this.generator.Generate(length, options);

        Assert.Equal(length, password.Length);
        var classes = Classes(options);
        Assert.All(password, character => Assert.Contains(classes, set => set.Contains(character, StringComparison.Ordinal)));
        Assert.All(classes, set => Assert.True(password.AsSpan().ContainsAny(set), "A selected class is missing."));
    }

    [Fact]
    internal void Generate_IgnoresFlagsThatNameNoCharacterClass()
    {
        var password = this.generator.Generate(32, (PasswordGenerationOptions)(16 | 32) | PasswordGenerationOptions.IncludeNumbers);

        Assert.All(password, static character => Assert.True(char.IsAsciiDigit(character)));
    }

    [Theory]
    [InlineData(PasswordGenerationOptions.None)]
    [InlineData((PasswordGenerationOptions)16)]
    internal void Generate_WithoutAnyCharacterClass_Throws(PasswordGenerationOptions options)
    {
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => this.generator.Generate(16, options));
    }

    [Theory]
    [InlineData(PasswordConstants.MinLength - 1)]
    [InlineData(PasswordConstants.MaxLength + 1)]
    [InlineData(0)]
    [InlineData(-1)]
    internal void Generate_OutsideTheAcceptedPasswordLength_Throws(int length)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => this.generator.Generate(length, PasswordGenerationOptions.IncludeLowercase)
        );

        Assert.Equal("length", exception.ParamName);
    }

    [Fact]
    internal void Generate_DrawsADifferentPasswordEachTime()
    {
        var passwords = Enumerable
            .Range(0, 20)
            .Select(_ => this.generator.Generate(PasswordConstants.MinLength, PasswordGenerationOptions.IncludeLowercase))
            .ToHashSet(StringComparer.Ordinal);

        Assert.Equal(20, passwords.Count);
    }

    private static List<string> Classes(PasswordGenerationOptions options)
    {
        List<string> classes = [];

        if (options.HasFlag(PasswordGenerationOptions.IncludeUppercase))
        {
            classes.Add(Uppercase);
        }

        if (options.HasFlag(PasswordGenerationOptions.IncludeLowercase))
        {
            classes.Add(Lowercase);
        }

        if (options.HasFlag(PasswordGenerationOptions.IncludeNumbers))
        {
            classes.Add(Digits);
        }

        if (options.HasFlag(PasswordGenerationOptions.IncludeSpecialCharacters))
        {
            classes.Add(Symbols);
        }

        return classes;
    }
}
