using System.Globalization;

using BackupZCrypt.Application.Passwords;
using BackupZCrypt.Desktop.Converters;

namespace BackupZCrypt.UITests.Converters;

/// <summary>
/// Tests the converters that mask password fields and colour and fill the password strength meter.
/// </summary>
public sealed class PasswordConvertersTests
{
    private const PasswordStrength UndefinedStrength = (PasswordStrength)42;

    [Theory]
    [InlineData(true, '\0')]
    [InlineData(false, '●')]
    internal void RevealToPasswordCharClearsTheMaskOnlyWhenRevealed(bool reveal, char expected)
    {
        var result = PasswordConverters.RevealToPasswordChar.Convert(reveal, typeof(char), null, CultureInfo.InvariantCulture);

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(PasswordStrength.VeryWeak, "danger")]
    [InlineData(PasswordStrength.Weak, "danger")]
    [InlineData(PasswordStrength.Fair, "warning")]
    [InlineData(PasswordStrength.Good, "good")]
    [InlineData(PasswordStrength.Strong, "strong")]
    [InlineData(UndefinedStrength, "danger")]
    internal void StrengthIsBandMatchesExactlyOneBandPerStrength(PasswordStrength strength, string expectedBand)
    {
        string[] bands = ["danger", "warning", "good", "strong"];

        var matching = bands
            .Where(band => (bool)PasswordConverters.StrengthIsBand.Convert(strength, typeof(bool), band, CultureInfo.InvariantCulture)!)
            .ToList();

        Assert.Equal([expectedBand], matching);
    }

    [Theory]
    [InlineData(null, "danger")]
    [InlineData("VeryWeak", "danger")]
    [InlineData(PasswordStrength.VeryWeak, null)]
    [InlineData(PasswordStrength.VeryWeak, "Danger")]
    [InlineData(PasswordStrength.Strong, 4)]
    internal void StrengthIsBandRejectsAnythingButAStrengthAndAnExactBandName(object? value, object? parameter)
    {
        var result = PasswordConverters.StrengthIsBand.Convert(value, typeof(bool), parameter, CultureInfo.InvariantCulture);

        Assert.Equal(false, result);
    }

    [Theory]
    [InlineData(PasswordStrength.VeryWeak, 1)]
    [InlineData(PasswordStrength.Weak, 2)]
    [InlineData(PasswordStrength.Fair, 3)]
    [InlineData(PasswordStrength.Good, 4)]
    [InlineData(PasswordStrength.Strong, 5)]
    [InlineData(UndefinedStrength, 1)]
    internal void StrengthReachesLightsTheSegmentsUpToTheStrengthLevel(PasswordStrength strength, int litSegments)
    {
        var lit = Enumerable.Range(1, 5)
            .Select(level =>
                (bool)PasswordConverters.StrengthReaches.Convert(
                    strength,
                    typeof(bool),
                    level.ToString(CultureInfo.InvariantCulture),
                    CultureInfo.InvariantCulture
                )!
            )
            .ToList();

        Assert.Equal([.. Enumerable.Range(1, 5).Select(level => level <= litSegments)], lit);
    }

    [Theory]
    [InlineData(null, "1")]
    [InlineData(4, "1")]
    [InlineData(PasswordStrength.Strong, null)]
    [InlineData(PasswordStrength.Strong, "high")]
    [InlineData(PasswordStrength.Strong, 1)]
    internal void StrengthReachesRejectsAnythingButAStrengthAndAWholeLevel(object? value, object? parameter)
    {
        var result = PasswordConverters.StrengthReaches.Convert(value, typeof(bool), parameter, CultureInfo.InvariantCulture);

        Assert.Equal(false, result);
    }

    [Fact]
    internal void StrengthConvertersNeverWriteBack()
    {
        Assert.Throws<NotSupportedException>(() =>
            PasswordConverters.StrengthIsBand.ConvertBack(true, typeof(PasswordStrength), "danger", CultureInfo.InvariantCulture)
        );
        Assert.Throws<NotSupportedException>(() =>
            PasswordConverters.StrengthReaches.ConvertBack(true, typeof(PasswordStrength), "1", CultureInfo.InvariantCulture)
        );
    }
}
