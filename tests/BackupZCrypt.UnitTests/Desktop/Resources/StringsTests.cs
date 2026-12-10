using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;

using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Passwords;
using BackupZCrypt.Desktop.Resources;
using BackupZCrypt.UnitTests.Desktop.Support;

namespace BackupZCrypt.UnitTests.Desktop.Resources;

/// <summary>
/// Tests for <see cref="Strings"/> and the <c>Strings.resx</c> and <c>Strings.es.resx</c> resources behind it.
/// </summary>
public sealed class StringsTests
{
    private static readonly PropertyInfo[] Accessors = typeof(Strings).GetProperties(BindingFlags.Public | BindingFlags.Static);

    /// <summary>
    /// Gets each UI culture a user may run with, paired with the shipped language whose texts that user reads.
    /// </summary>
    public static TheoryData<string, string> UserCultures => new()
    {
        { "", "" },
        { "en-GB", "" },
        { "fr-FR", "" },
        { "es", "es" },
        { "es-ES", "es" },
        { "es-AR", "es" },
    };

    [Fact]
    internal void HasANeutralTextForEveryAccessorAndMessageCodeAndForNothingElse()
    {
        HashSet<string> expected =
        [
            .. Accessors.Select(static accessor => accessor.Name),
            .. Enum.GetNames<MessageCode>(),
        ];
        var actual = DesktopResources.Neutral.Keys.ToHashSet(StringComparer.Ordinal);

        Assert.Empty(expected.Except(actual).Order(StringComparer.Ordinal));
        Assert.Empty(actual.Except(expected).Order(StringComparer.Ordinal));
    }

    [Fact]
    internal void TranslatesExactlyTheNeutralTextsIntoSpanish()
    {
        var neutral = DesktopResources.Neutral.Keys.ToHashSet(StringComparer.Ordinal);
        var spanish = DesktopResources.Spanish.Keys.ToHashSet(StringComparer.Ordinal);

        Assert.Empty(neutral.Except(spanish).Order(StringComparer.Ordinal));
        Assert.Empty(spanish.Except(neutral).Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(DesktopResources.CultureNames), MemberType = typeof(DesktopResources))]
    internal void LeavesNoTextEmpty(string cultureName)
    {
        var empty = DesktopResources.Of(cultureName)
            .Where(static entry => string.IsNullOrWhiteSpace(entry.Value))
            .Select(static entry => entry.Key)
            .Order(StringComparer.Ordinal);

        Assert.Empty(empty);
    }

    [Fact]
    internal void KeepsThePlaceholdersOfEveryTextInTheTranslation()
    {
        var mismatched = DesktopResources.Neutral
            .Where(static entry =>
                DesktopResources.Spanish.TryGetValue(entry.Key, out var translation)
                && !FormatPlaceholders.IndicesOf(entry.Value).SequenceEqual(FormatPlaceholders.IndicesOf(translation))
            )
            .Select(static entry => entry.Key)
            .Order(StringComparer.Ordinal);

        Assert.Empty(mismatched);
    }

    [Theory]
    [MemberData(nameof(DesktopResources.CultureNames), MemberType = typeof(DesktopResources))]
    internal void TakesArgumentsOnlyInTextsNamedAsFormats(string cultureName)
    {
        var misnamed = DesktopResources.Of(cultureName)
            .Where(static entry =>
                entry.Key.EndsWith("Format", StringComparison.Ordinal) != FormatPlaceholders.IndicesOf(entry.Value).Count > 0
            )
            .Select(static entry => entry.Key)
            .Order(StringComparer.Ordinal);

        Assert.Empty(misnamed);
    }

    [Theory]
    [MemberData(nameof(UserCultures))]
    internal void ReadsEveryAccessorInTheLanguageOfTheUser(string uiCultureName, string shippedCultureName)
    {
        var expected = DesktopResources.Of(shippedCultureName);
        using var culture = CultureScope.Use(uiCultureName);

        Assert.All(Accessors, accessor => Assert.Equal(expected[accessor.Name], (string?)accessor.GetValue(null)));
    }

    [Fact]
    internal void ReadsAMessageCodeByItsNameInTheLanguageOfTheUser()
    {
        using var culture = CultureScope.Use("es-ES");

        Assert.Equal(DesktopResources.Spanish[nameof(MessageCode.PasswordRequired)], Strings.GetByKey(nameof(MessageCode.PasswordRequired)));
    }

    [Fact]
    internal void ReturnsTheKeyItselfWhenNoTextExistsForIt()
    {
        Assert.Equal("NoSuchText", Strings.GetByKey("NoSuchText"));
    }

    [Theory]
    [InlineData(nameof(Strings.PasswordHint), true, true)]
    [InlineData(nameof(Strings.PasswordHintTooShort), true, false)]
    [InlineData(nameof(Strings.PasswordHintTooLong), false, true)]
    [InlineData(nameof(MessageCode.PasswordTooShort), true, false)]
    [InlineData(nameof(MessageCode.PasswordTooLong), false, true)]
    internal void StatesThePasswordLengthBoundsTheValidatorEnforces(string key, bool statesMinimum, bool statesMaximum)
    {
        foreach (var entries in (IReadOnlyDictionary<string, string>[])[DesktopResources.Neutral, DesktopResources.Spanish])
        {
            var numbers = Regex.Matches(entries[key], @"\d+")
                .Select(static match => int.Parse(match.Value, CultureInfo.InvariantCulture))
                .ToHashSet();

            Assert.Equal(statesMinimum, numbers.Contains(PasswordConstants.MinLength));
            Assert.Equal(statesMaximum, numbers.Contains(PasswordConstants.MaxLength));
        }
    }
}
