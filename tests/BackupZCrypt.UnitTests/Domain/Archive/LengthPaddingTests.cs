using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.UnitTests.Domain.Archive;

/// <summary>
/// Tests the Padmé padding rule pack files and manifest payloads are padded with.
/// </summary>
public sealed class LengthPaddingTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 3)]
    [InlineData(7, 7)]
    [InlineData(8, 8)]
    [InlineData(9, 10)]
    [InlineData(15, 16)]
    [InlineData(33, 36)]
    [InlineData(65, 72)]
    [InlineData(129, 144)]
    [InlineData(257, 272)]
    [InlineData(1000, 1024)]
    [InlineData(1025, 1088)]
    [InlineData((16 * 1024 * 1024) - 1, 16 * 1024 * 1024)]
    [InlineData(16 * 1024 * 1024, 16 * 1024 * 1024)]
    [InlineData((16 * 1024 * 1024) + 1, (16 * 1024 * 1024) + (512 * 1024))]
    [InlineData(2_113_929_216, 2_113_929_216)]
    internal void GetPaddedLength_RoundsUpToTheNextLengthWithOnlyTheTopBitsFree(int length, int expected)
    {
        Assert.Equal(expected, LengthPadding.GetPaddedLength(length));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    internal void GetPaddedLength_OfANonPositiveLength_Throws(int length)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => LengthPadding.GetPaddedLength(length));

        Assert.Equal("length", exception.ParamName);
    }

    [Theory]
    [InlineData(2_113_929_217)]
    [InlineData(int.MaxValue)]
    internal void GetPaddedLength_PastTheLargestRepresentablePaddedLength_Throws(int length)
    {
        _ = Assert.Throws<OverflowException>(() => LengthPadding.GetPaddedLength(length));
    }

    [Fact]
    internal void GetPaddedLength_NeverShrinksIsStableAndCostsAtMostTwelvePercent()
    {
        var worstOverhead = 0.0;

        for (var length = 1; length <= 1 << 16; length++)
        {
            var padded = LengthPadding.GetPaddedLength(length);

            Assert.True(padded >= length);
            Assert.Equal(padded, LengthPadding.GetPaddedLength(padded));
            worstOverhead = Math.Max(worstOverhead, (padded - length) / (double)length);
        }

        Assert.InRange(worstOverhead, 0.11, 0.12);
    }

    [Theory]
    [InlineData(8 * 1024 * 1024)]
    [InlineData((8 * 1024 * 1024) + 1)]
    [InlineData((12 * 1024 * 1024) + 12_345)]
    [InlineData((16 * 1024 * 1024) - 3)]
    internal void GetPaddedLength_OfAPackOfAtLeastEightMebibytes_CostsAtMostAboutThreePercentWithoutPassingTheMaximumPackSize(
        int length
    )
    {
        var padded = LengthPadding.GetPaddedLength(length);

        Assert.InRange(padded, length, length + (length * 0.032));
        Assert.InRange(padded, length, BackupConstants.MaximumPackSize);
    }

    [Fact]
    internal void GetPaddedLength_MapsLengthsOfTheSameMagnitudeOntoFewDistinctSizes()
    {
        var distinct = Enumerable.Range(1 << 20, 1 << 20).Select(LengthPadding.GetPaddedLength).Distinct().Count();

        Assert.Equal(33, distinct);
    }
}
