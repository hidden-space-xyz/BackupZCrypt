using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Test.Unit.Domain.Archive;

/// <summary>
/// Unit tests for <see cref="LengthPadding"/>, the Padmé rule that decides how large a pack file is
/// written. The padded length is part of the on-disk format: it bounds what a pack's size reveals and
/// must never take a pack past <see cref="BackupConstants.MaximumPackSize"/>.
/// </summary>
public sealed class LengthPaddingTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(9, 10)]
    [InlineData(129, 144)]
    [InlineData(1000, 1024)]
    [InlineData(1_000_000, 1_015_808)]
    [InlineData((8 * 1024 * 1024) + 1, (8 * 1024 * 1024) + (256 * 1024))]
    [InlineData((16 * 1024 * 1024) - 1, 16 * 1024 * 1024)]
    [InlineData(16 * 1024 * 1024, 16 * 1024 * 1024)]
    internal void GetPaddedLength_RoundsUpToTheNextPadmeLength(int length, int expected)
    {
        Assert.Equal(expected, LengthPadding.GetPaddedLength(length));
    }

    [Fact]
    internal void GetPaddedLength_EveryPackLength_NeverShrinksNorPassesTheLargestPackNorAddsMoreThanTwelvePercent()
    {
        for (var length = 1; length <= BackupConstants.MaximumPackSize; length += Step(length))
        {
            var padded = LengthPadding.GetPaddedLength(length);

            Assert.InRange(padded, length, Math.Min(BackupConstants.MaximumPackSize, length + (length * 0.12)));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    internal void GetPaddedLength_NonPositiveLength_Throws(int length)
    {
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => LengthPadding.GetPaddedLength(length));
    }

    /// <summary>
    /// Returns how far the exhaustive check moves on from a length, every length while it is small and
    /// a few thousand samples per power of two beyond.
    /// </summary>
    /// <param name="length">The length just checked.</param>
    /// <returns>The distance to the next length to check.</returns>
    private static int Step(int length)
    {
        return Math.Max(1, length / 4096) | 1;
    }
}
