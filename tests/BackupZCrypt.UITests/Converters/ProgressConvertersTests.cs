using System.Globalization;

using BackupZCrypt.Desktop.Converters;

namespace BackupZCrypt.UITests.Converters;

/// <summary>
/// Tests the converter that splits an operation's progress into the lit segments of the chunk meter.
/// </summary>
public sealed class ProgressConvertersTests
{
    [Theory]
    [InlineData(0d, "32", 0, 32)]
    [InlineData(50d, "32", 16, 32)]
    [InlineData(100d, "32", 32, 32)]
    [InlineData(99.9d, "4", 3, 4)]
    [InlineData(25d, "4", 1, 4)]
    [InlineData(24.99d, "4", 0, 4)]
    [InlineData(-10d, "4", 0, 4)]
    [InlineData(250d, "4", 4, 4)]
    [InlineData(double.NaN, "4", 0, 4)]
    [InlineData(double.PositiveInfinity, "4", 4, 4)]
    internal void ToSegmentsLightsOnlyTheSegmentsTheProgressHasFilled(double percent, string count, int lit, int total)
    {
        var result = ProgressConverters.ToSegments.Convert(percent, typeof(IReadOnlyList<bool>), count, CultureInfo.InvariantCulture);

        var segments = Assert.IsType<IReadOnlyList<bool>>(result, exactMatch: false);
        Assert.Equal([.. Enumerable.Repeat(true, lit), .. Enumerable.Repeat(false, total - lit)], segments);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("-4")]
    [InlineData("+4")]
    [InlineData(" 4")]
    [InlineData("4.0")]
    [InlineData("four")]
    internal void ToSegmentsDrawsNoSegmentsWithoutAPositiveWholeCount(string? count)
    {
        var result = ProgressConverters.ToSegments.Convert(50d, typeof(IReadOnlyList<bool>), count, CultureInfo.InvariantCulture);

        Assert.Empty(Assert.IsType<IReadOnlyList<bool>>(result, exactMatch: false));
    }

    [Theory]
    [InlineData(50d, "32", true)]
    [InlineData(53d, "32", true)]
    [InlineData(53.125d, "32", false)]
    [InlineData(49.9d, "32", false)]
    [InlineData(100d, "16", false)]
    internal void ToSegmentsReturnsTheLastSegmentsAgainWhileNoneOfThemChanges(double percent, string count, bool isSame)
    {
        var last = ProgressConverters.ToSegments.Convert(50d, typeof(IReadOnlyList<bool>), "32", CultureInfo.InvariantCulture);

        var next = ProgressConverters.ToSegments.Convert(percent, typeof(IReadOnlyList<bool>), count, CultureInfo.InvariantCulture);

        Assert.Equal(isSame, ReferenceEquals(last, next));
    }

    [Fact]
    internal void ToSegmentsParsesTheCountIndependentlyOfTheCulture()
    {
        var segments = ProgressConverters.Segments(50, "1000");

        Assert.Equal(1000, segments.Length);
        Assert.Equal(500, segments.Count(lit => lit));
    }
}
