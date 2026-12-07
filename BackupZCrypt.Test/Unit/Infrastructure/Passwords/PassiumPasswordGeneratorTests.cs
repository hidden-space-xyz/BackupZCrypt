using BackupZCrypt.Application.Passwords;
using BackupZCrypt.Infrastructure.Passwords;

namespace BackupZCrypt.Test.Unit.Infrastructure.Passwords;

/// <summary>
/// Unit tests for the Passium password generator, run against the real Passium library.
/// </summary>
public sealed class PassiumPasswordGeneratorTests
{
    /// <summary>
    /// The alphabet each character-class option is expected to contribute to a generated password. Driving
    /// the generation tests from this table means a new option cannot be added without deciding here which
    /// characters it brings.
    /// </summary>
    private static readonly Dictionary<PasswordGenerationOptions, string> ClassAlphabets = new()
    {
        [PasswordGenerationOptions.IncludeUppercase] = "ABCDEFGHIJKLMNOPQRSTUVWXYZ",
        [PasswordGenerationOptions.IncludeLowercase] = "abcdefghijklmnopqrstuvwxyz",
        [PasswordGenerationOptions.IncludeNumbers] = "0123456789",
        [PasswordGenerationOptions.IncludeSpecialCharacters] = "!\"#$%&'()*+,-./:;<=>?@[\\]^_`{|}~",
    };

    /// <summary>
    /// Every character class combined.
    /// </summary>
    private static readonly PasswordGenerationOptions AllClasses = ClassAlphabets.Keys.Aggregate(
        PasswordGenerationOptions.None,
        static (combined, option) => combined | option
    );

    /// <summary>
    /// The generator under test.
    /// </summary>
    private readonly PassiumPasswordGenerator sut = new();

    [Theory]
    [InlineData(PasswordGenerationOptions.IncludeUppercase)]
    [InlineData(PasswordGenerationOptions.IncludeLowercase)]
    [InlineData(PasswordGenerationOptions.IncludeNumbers)]
    [InlineData(PasswordGenerationOptions.IncludeSpecialCharacters)]
    internal void Generate_OneClass_DrawsOnlyFromThatClass(PasswordGenerationOptions option)
    {
        var alphabet = ClassAlphabets[option];

        var password = this.sut.Generate(64, option);

        Assert.Multiple(
            () => Assert.Equal(64, password.Length),
            () => Assert.DoesNotContain(password, c => !alphabet.Contains(c, StringComparison.Ordinal))
        );
    }

    [Fact]
    internal void Generate_EveryClassAtTheMinimumLength_DrawsFromEachOfThemAndFromNothingElse()
    {
        var unionAlphabet = string.Concat(ClassAlphabets.Values);

        var password = this.sut.Generate(PasswordConstants.MinLength, AllClasses);

        Assert.Multiple(
            () => Assert.Equal(PasswordConstants.MinLength, password.Length),
            () => Assert.DoesNotContain(password, c => !unionAlphabet.Contains(c, StringComparison.Ordinal)),
            () =>
                Assert.All(
                    ClassAlphabets.Values,
                    alphabet => Assert.Contains(password, c => alphabet.Contains(c, StringComparison.Ordinal))
                )
        );
    }

    [Fact]
    internal void Generate_MaximumLength_IsGenerated()
    {
        Assert.Equal(PasswordConstants.MaxLength, this.sut.Generate(PasswordConstants.MaxLength, AllClasses).Length);
    }

    [Theory]
    [InlineData(PasswordConstants.MinLength - 1)]
    [InlineData(PasswordConstants.MaxLength + 1)]
    internal void Generate_LengthOutsideTheAcceptedPasswordLengths_Throws(int length)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => this.sut.Generate(length, AllClasses));

        Assert.Equal("length", exception.ParamName);
    }

    [Theory]
    [InlineData(PasswordGenerationOptions.None)]
    [InlineData((PasswordGenerationOptions)(1 << 4))]
    internal void Generate_NoCharacterClass_Throws(PasswordGenerationOptions options)
    {
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => this.sut.Generate(16, options));
    }

    [Fact]
    internal void Generate_SuccessiveCalls_ProduceDifferentResults()
    {
        var first = this.sut.Generate(32, AllClasses);
        var second = this.sut.Generate(32, AllClasses);

        Assert.NotEqual(first, second);
    }

    [Fact]
    internal void Generate_EveryGenerationOption_IsAccountedForByTheAlphabetTable()
    {
        var accountedFor = ClassAlphabets.Keys.Append(PasswordGenerationOptions.None);

        Assert.Equivalent(accountedFor, Enum.GetValues<PasswordGenerationOptions>(), strict: true);
    }
}
