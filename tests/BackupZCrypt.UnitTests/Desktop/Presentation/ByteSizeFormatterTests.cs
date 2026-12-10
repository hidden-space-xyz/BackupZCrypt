using BackupZCrypt.Desktop.Presentation;
using BackupZCrypt.UnitTests.Desktop.Support;

namespace BackupZCrypt.UnitTests.Desktop.Presentation;

/// <summary>
/// Tests for <see cref="ByteSizeFormatter"/>.
/// </summary>
public sealed class ByteSizeFormatterTests
{
    [Theory]
    [InlineData(0L, "0 B")]
    [InlineData(1L, "1 B")]
    [InlineData(1023L, "1023 B")]
    [InlineData(1024L, "1.0 KB")]
    [InlineData(1536L, "1.5 KB")]
    [InlineData(1_048_576L, "1.0 MB")]
    [InlineData(1_610_612_736L, "1.5 GB")]
    [InlineData(1_099_511_627_776L, "1.0 TB")]
    [InlineData(1_125_899_906_842_624L, "1024.0 TB")]
    [InlineData(long.MaxValue, "8388608.0 TB")]
    internal void FormatsInTheLargestFittingBinaryUnit(long bytes, string expected)
    {
        Assert.Equal(expected, ByteSizeFormatter.Format(bytes));
    }

    [Theory]
    [InlineData(-1L, "1 B")]
    [InlineData(-1536L, "1.5 KB")]
    [InlineData(long.MinValue, "8388608.0 TB")]
    internal void FormatsTheMagnitudeOfANegativeCount(long bytes, string expected)
    {
        Assert.Equal(expected, ByteSizeFormatter.Format(bytes));
    }

    [Theory]
    [InlineData("es-ES", "1,5 KB")]
    [InlineData("en-US", "1.5 KB")]
    internal void WritesTheDecimalSeparatorOfTheCurrentCulture(string cultureName, string expected)
    {
        using var culture = CultureScope.Use(cultureName);

        Assert.Equal(expected, ByteSizeFormatter.Format(1536));
    }
}
