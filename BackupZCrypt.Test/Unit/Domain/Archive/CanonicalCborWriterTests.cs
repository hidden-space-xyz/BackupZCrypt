using System.Text;

using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Test.Unit.Domain.Archive;

/// <summary>
/// Unit tests for <see cref="CanonicalCborWriter"/>, pinned against the encodings of RFC 8949,
/// Appendix A, which are already the deterministic ones.
/// </summary>
public sealed class CanonicalCborWriterTests
{
    [Theory]
    [InlineData(0UL, "00")]
    [InlineData(1UL, "01")]
    [InlineData(10UL, "0a")]
    [InlineData(23UL, "17")]
    [InlineData(24UL, "1818")]
    [InlineData(25UL, "1819")]
    [InlineData(100UL, "1864")]
    [InlineData(255UL, "18ff")]
    [InlineData(256UL, "190100")]
    [InlineData(1000UL, "1903e8")]
    [InlineData(65535UL, "19ffff")]
    [InlineData(65536UL, "1a00010000")]
    [InlineData(1000000UL, "1a000f4240")]
    [InlineData(4294967295UL, "1affffffff")]
    [InlineData(4294967296UL, "1b0000000100000000")]
    [InlineData(1000000000000UL, "1b000000e8d4a51000")]
    [InlineData(18446744073709551615UL, "1bffffffffffffffff")]
    internal void WriteUInt64_UsesTheShortestArgument(ulong value, string expected)
    {
        Assert.Equal(expected, Encode(writer => writer.WriteUInt64(value)));
    }

    [Theory]
    [InlineData(0L, "00")]
    [InlineData(1000000L, "1a000f4240")]
    [InlineData(long.MaxValue, "1b7fffffffffffffff")]
    [InlineData(-1L, "20")]
    [InlineData(-10L, "29")]
    [InlineData(-24L, "37")]
    [InlineData(-25L, "3818")]
    [InlineData(-100L, "3863")]
    [InlineData(-1000L, "3903e7")]
    [InlineData(long.MinValue, "3b7fffffffffffffff")]
    internal void WriteInt64_WritesNegativeValuesAsNegativeIntegers(long value, string expected)
    {
        Assert.Equal(expected, Encode(writer => writer.WriteInt64(value)));
    }

    [Theory]
    [InlineData("", "40")]
    [InlineData("01020304", "4401020304")]
    internal void WriteByteString_PrefixesTheLength(string hex, string expected)
    {
        Assert.Equal(expected, Encode(writer => writer.WriteByteString(Convert.FromHexString(hex))));
    }

    [Theory]
    [InlineData("", "60")]
    [InlineData("a", "6161")]
    [InlineData("IETF", "6449455446")]
    [InlineData("\"\\", "62225c")]
    [InlineData("ü", "62c3bc")]
    [InlineData("水", "63e6b0b4")]
    [InlineData("𐅑", "64f0908591")]
    internal void WriteTextString_WritesUtf8(string text, string expected)
    {
        Assert.Equal(expected, Encode(writer => writer.WriteTextString(text)));
    }

    [Fact]
    internal void WriteTextString_TextThatIsNotValidUnicode_IsRefused()
    {
        using CanonicalCborWriter writer = new();

        Assert.Multiple(
            () => Assert.Throws<EncoderFallbackException>(() => writer.WriteTextString("a\ud800b")),
            () => Assert.Throws<ArgumentNullException>(() => writer.WriteTextString(null!))
        );
    }

    [Fact]
    internal void WriteStartArray_AnnouncesTheItemCount()
    {
        Assert.Multiple(
            () => Assert.Equal("80", Encode(static writer => writer.WriteStartArray(0))),
            () => Assert.Equal(
                "83010203",
                Encode(static writer =>
                {
                    writer.WriteStartArray(3);
                    writer.WriteUInt64(1);
                    writer.WriteUInt64(2);
                    writer.WriteUInt64(3);
                })
            ),
            () => Assert.Equal("9819", Encode(static writer => writer.WriteStartArray(25))),
            () => Assert.Throws<ArgumentOutOfRangeException>(() => Encode(static writer => writer.WriteStartArray(-1)))
        );
    }

    [Fact]
    internal void WriteNull_WritesTheSimpleValueNull()
    {
        Assert.Equal("f6", Encode(static writer => writer.WriteNull()));
    }

    [Fact]
    internal void PadWithZerosTo_AppendsZerosUpToTheLength()
    {
        using CanonicalCborWriter writer = new();
        writer.WriteUInt64(1);

        writer.PadWithZerosTo(4);

        Assert.Multiple(
            () => Assert.Equal("01000000", Convert.ToHexStringLower(writer.WrittenSpan)),
            () => Assert.Equal(4, writer.Length),
            () => Assert.Throws<ArgumentOutOfRangeException>(() => writer.PadWithZerosTo(3))
        );
    }

    [Fact]
    internal void Write_PastTheFirstBuffer_KeepsEveryByteAndWipesTheBufferItOutgrew()
    {
        using CanonicalCborWriter writer = new();
        var first = Enumerable.Repeat((byte)0xAB, 4000).ToArray();
        var second = Enumerable.Repeat((byte)0xCD, 10000).ToArray();

        writer.WriteByteString(first);
        var outgrown = writer.WrittenSpan;
        writer.WriteByteString(second);

        Assert.Equal(
            "59" + "0fa0" + Convert.ToHexStringLower(first) + "59" + "2710" + Convert.ToHexStringLower(second),
            Convert.ToHexStringLower(writer.WrittenSpan)
        );
        Assert.False(outgrown.ContainsAnyExcept((byte)0), "The outgrown buffer still holds what was written.");
    }

    [Fact]
    internal void Dispose_WipesWhatWasWritten()
    {
        CanonicalCborWriter writer = new();
        writer.WriteByteString([1, 2, 3]);
        var written = writer.WrittenSpan;

        writer.Dispose();

        Assert.Multiple(
            () => Assert.Equal(0, writer.Length),
            () => Assert.True(writer.WrittenSpan.IsEmpty)
        );
        Assert.False(written.ContainsAnyExcept((byte)0), "Disposing left the written bytes in memory.");
    }

    /// <summary>
    /// Writes with a fresh writer and returns the bytes written as lowercase hexadecimal.
    /// </summary>
    /// <param name="write">Writes the data items.</param>
    /// <returns>The encoding.</returns>
    private static string Encode(Action<CanonicalCborWriter> write)
    {
        using CanonicalCborWriter writer = new();
        write(writer);
        return Convert.ToHexStringLower(writer.WrittenSpan);
    }
}
