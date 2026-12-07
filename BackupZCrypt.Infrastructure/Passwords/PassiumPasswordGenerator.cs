using BackupZCrypt.Application.Passwords;

using Passium;

namespace BackupZCrypt.Infrastructure.Passwords;

/// <summary>
/// Generates passwords with Passium, which draws every character from the operating system's
/// cryptographic random number generator without modulo bias.
/// </summary>
internal sealed class PassiumPasswordGenerator : IPasswordGenerator
{
    /// <inheritdoc/>
    public string Generate(int length, PasswordGenerationOptions options)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(length, PasswordConstants.MinLength);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, PasswordConstants.MaxLength);

        using var generated = PasswordToolkit.Generate(length, ToCharacterSets(options));

        return new string(generated.AsSpan());
    }

    /// <summary>
    /// Selects the Passium character sets the given options include; any other flag is ignored.
    /// </summary>
    /// <param name="options">The flags selecting which character classes to include.</param>
    /// <returns>The selected character sets, which may be <see cref="CharacterSets.None"/>.</returns>
    private static CharacterSets ToCharacterSets(PasswordGenerationOptions options)
    {
        var characterSets = CharacterSets.None;

        if (options.HasFlag(PasswordGenerationOptions.IncludeUppercase))
        {
            characterSets |= CharacterSets.Uppercase;
        }

        if (options.HasFlag(PasswordGenerationOptions.IncludeLowercase))
        {
            characterSets |= CharacterSets.Lowercase;
        }

        if (options.HasFlag(PasswordGenerationOptions.IncludeNumbers))
        {
            characterSets |= CharacterSets.Digits;
        }

        if (options.HasFlag(PasswordGenerationOptions.IncludeSpecialCharacters))
        {
            characterSets |= CharacterSets.Symbols;
        }

        return characterSets;
    }
}
