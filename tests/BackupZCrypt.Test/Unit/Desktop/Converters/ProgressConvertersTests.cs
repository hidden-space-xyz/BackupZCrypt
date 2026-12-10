using System.Globalization;

using BackupZCrypt.Desktop.Converters;

namespace BackupZCrypt.Test.Unit.Desktop.Converters;

/// <summary>
/// Unit tests for <see cref="ProgressConverters"/>. The chunk meter of the operation dialog lights a segment
/// only once the progress has filled it, so it never claims more work than was done, stays within its
/// segments for any reported value, and draws nothing when it is not told how many segments it has.
/// </summary>
public sealed class ProgressConvertersTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(3.1, 0)]
    [InlineData(3.125, 1)]
    [InlineData(62, 19)]
    [InlineData(99.9, 31)]
    [InlineData(100, 32)]
    internal void Segments_LightOnlyTheSegmentsTheProgressHasFilled(double percent, int expected)
    {
        var segments = ProgressConverters.Segments(percent, "32");

        Assert.Multiple(
            () => Assert.Equal(32, segments.Length),
            () => Assert.Equal(expected, segments.Count(static lit => lit)),
            () => Assert.All(segments.Take(expected), Assert.True),
            () => Assert.All(segments.Skip(expected), Assert.False)
        );
    }

    [Theory]
    [InlineData(-5, 0)]
    [InlineData(150, 32)]
    [InlineData(double.NaN, 0)]
    [InlineData(double.PositiveInfinity, 32)]
    internal void Segments_ClampProgressOutsideTheMeter(double percent, int expected)
    {
        var segments = ProgressConverters.Segments(percent, "32");

        Assert.Multiple(
            () => Assert.Equal(32, segments.Length),
            () => Assert.Equal(expected, segments.Count(static lit => lit))
        );
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("many")]
    [InlineData("0")]
    [InlineData("-4")]
    [InlineData("2.5")]
    internal void Segments_WithoutAUsableSegmentCount_DrawNothing(string? count)
    {
        Assert.Empty(ProgressConverters.Segments(50, count));
    }

    [Fact]
    internal void ToSegments_AsABinding_ConvertsTheProgressValue()
    {
        var converted = ProgressConverters.ToSegments.Convert(50d, typeof(IReadOnlyList<bool>), "8", CultureInfo.InvariantCulture);

        Assert.Equal([true, true, true, true, false, false, false, false], Assert.IsType<bool[]>(converted));
    }
}
