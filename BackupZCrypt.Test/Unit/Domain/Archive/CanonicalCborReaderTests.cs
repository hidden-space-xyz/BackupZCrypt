using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Test.Unit.Domain.Archive;

/// <summary>
/// Unit tests for <see cref="CanonicalCborReader"/>: it reads back what
/// <see cref="CanonicalCborWriter"/> writes and refuses every other encoding of the same values, so a
/// manifest document has exactly one accepted form.
/// </summary>
public sealed class CanonicalCborReaderTests
{
    /// <summary>
    /// Reads from a reader the test owns.
    /// </summary>
    /// <param name="reader">The reader.</param>
    private delegate void ReadAction(ref CanonicalCborReader reader);

    [Theory]
    [InlineData("00", 0L)]
    [InlineData("17", 23L)]
    [InlineData("1818", 24L)]
    [InlineData("190100", 256L)]
    [InlineData("1a00010000", 65536L)]
    [InlineData("1b0000000100000000", 4294967296L)]
    [InlineData("1b7fffffffffffffff", long.MaxValue)]
    [InlineData("20", -1L)]
    [InlineData("3818", -25L)]
    [InlineData("3903e7", -1000L)]
    [InlineData("3b7fffffffffffffff", long.MinValue)]
    internal void ReadInt64_ReadsUnsignedAndNegativeIntegers(string hex, long expected)
    {
        CanonicalCborReader reader = new(Convert.FromHexString(hex));

        var value = reader.ReadInt64();

        Assert.Multiple(
            () => Assert.Equal(expected, value),
            () => Assert.Equal(hex.Length / 2, Consumed(hex))
        );
    }

    [Theory]
    [InlineData("1a7fffffff", int.MaxValue)]
    [InlineData("3a7fffffff", int.MinValue)]
    [InlineData("0a", 10)]
    internal void ReadInt32_ReadsIntegersThatFitIn32Bits(string hex, int expected)
    {
        Assert.Equal(expected, new CanonicalCborReader(Convert.FromHexString(hex)).ReadInt32());
    }

    [Theory]
    [InlineData("1affffffff", uint.MaxValue)]
    [InlineData("00", 0U)]
    internal void ReadUInt32_ReadsUnsignedIntegersThatFitIn32Bits(string hex, uint expected)
    {
        Assert.Equal(expected, new CanonicalCborReader(Convert.FromHexString(hex)).ReadUInt32());
    }

    [Fact]
    internal void Read_WhatTheWriterWrote_ReadsItBack()
    {
        using CanonicalCborWriter writer = new();
        writer.WriteStartArray(5);
        writer.WriteByteString([1, 2, 3]);
        writer.WriteTextString("café");
        writer.WriteNull();
        writer.WriteInt64(-70000);
        writer.WriteUInt64(70000);

        CanonicalCborReader reader = new(writer.WrittenSpan);

        Assert.Equal(5, reader.ReadStartArray());
        Assert.Equal([1, 2, 3], reader.ReadByteString().ToArray());
        Assert.Equal("café", reader.ReadTextString());
        Assert.True(reader.TryReadNull());
        Assert.False(reader.TryReadNull());
        Assert.Equal(-70000, reader.ReadInt32());
        Assert.False(reader.TryReadNull());
        Assert.Equal(70000U, reader.ReadUInt32());
        Assert.False(reader.TryReadNull());
        Assert.Equal(writer.Length, reader.BytesConsumed);
    }

    [Theory]
    [InlineData("1800")]
    [InlineData("1817")]
    [InlineData("1900ff")]
    [InlineData("1a0000ffff")]
    [InlineData("1b00000000ffffffff")]
    [InlineData("3800")]
    internal void Read_ArgumentLongerThanItsValueNeeds_IsRefused(string hex)
    {
        AssertRefused(hex, static (ref CanonicalCborReader reader) => reader.ReadInt64());
    }

    [Theory]
    [InlineData("1c")]
    [InlineData("1d")]
    [InlineData("1e")]
    [InlineData("1f")]
    [InlineData("5f")]
    [InlineData("7f")]
    [InlineData("9f")]
    internal void Read_IndefiniteLengthOrReservedEncoding_IsRefused(string hex)
    {
        AssertRefused(hex, static (ref CanonicalCborReader reader) => reader.ReadInt64());
    }

    [Theory]
    [InlineData("40")]
    [InlineData("60")]
    [InlineData("80")]
    [InlineData("f4")]
    [InlineData("f6")]
    [InlineData("c100")]
    internal void ReadInt64_DataItemThatIsNotAnInteger_IsRefused(string hex)
    {
        AssertRefused(hex, static (ref CanonicalCborReader reader) => reader.ReadInt64());
    }

    [Theory]
    [InlineData("01")]
    [InlineData("6161")]
    [InlineData("80")]
    internal void ReadByteString_DataItemOfAnotherMajorType_IsRefused(string hex)
    {
        AssertRefused(hex, static (ref CanonicalCborReader reader) => reader.ReadByteString());
    }

    [Theory]
    [InlineData("1b8000000000000000")]
    [InlineData("3b8000000000000000")]
    internal void ReadInt64_IntegerOutsideTheSignedRange_IsRefused(string hex)
    {
        AssertRefused(hex, static (ref CanonicalCborReader reader) => reader.ReadInt64());
    }

    [Theory]
    [InlineData("1a80000000")]
    [InlineData("3a80000000")]
    internal void ReadInt32_IntegerOutsideThe32BitRange_IsRefused(string hex)
    {
        AssertRefused(hex, static (ref CanonicalCborReader reader) => reader.ReadInt32());
    }

    [Theory]
    [InlineData("1b0000000100000000")]
    [InlineData("20")]
    internal void ReadUInt32_IntegerOutsideTheUnsigned32BitRange_IsRefused(string hex)
    {
        AssertRefused(hex, static (ref CanonicalCborReader reader) => reader.ReadUInt32());
    }

    [Theory]
    [InlineData("")]
    [InlineData("18")]
    [InlineData("1901")]
    [InlineData("1a000100")]
    [InlineData("1b00000001000000")]
    internal void Read_InputEndingInsideTheHead_IsRefused(string hex)
    {
        AssertRefused(hex, static (ref CanonicalCborReader reader) => reader.ReadUInt32());
    }

    [Theory]
    [InlineData("440102")]
    [InlineData("5a00010000")]
    internal void ReadByteString_LengthBeyondTheInput_IsRefused(string hex)
    {
        AssertRefused(hex, static (ref CanonicalCborReader reader) => reader.ReadByteString());
    }

    [Theory]
    [InlineData("8301")]
    [InlineData("9a7fffffff")]
    internal void ReadStartArray_MoreItemsThanBytesRemain_IsRefused(string hex)
    {
        AssertRefused(hex, static (ref CanonicalCborReader reader) => reader.ReadStartArray());
    }

    [Theory]
    [InlineData("62c328")]
    [InlineData("61ff")]
    [InlineData("63eda080")]
    [InlineData("6402")]
    internal void ReadTextString_BytesThatAreNotUtf8OrMissing_AreRefused(string hex)
    {
        AssertRefused(hex, static (ref CanonicalCborReader reader) => reader.ReadTextString());
    }

    [Fact]
    internal void TryReadNull_OnlyConsumesNull()
    {
        CanonicalCborReader nullReader = new([0xF6]);
        CanonicalCborReader integerReader = new([0x00]);
        CanonicalCborReader emptyReader = new([]);

        Assert.True(nullReader.TryReadNull());
        Assert.Equal(1, nullReader.BytesConsumed);
        Assert.False(integerReader.TryReadNull());
        Assert.Equal(0, integerReader.BytesConsumed);
        Assert.False(emptyReader.TryReadNull());
    }

    /// <summary>
    /// Asserts that reading the given input is refused as invalid data.
    /// </summary>
    /// <param name="hex">The input as hexadecimal.</param>
    /// <param name="read">What to read.</param>
    private static void AssertRefused(string hex, ReadAction read)
    {
        var data = Convert.FromHexString(hex);

        _ = Assert.Throws<InvalidDataException>(() =>
        {
            CanonicalCborReader reader = new(data);
            read(ref reader);
        });
    }

    /// <summary>
    /// Reads one integer from the given input and returns how many bytes the read consumed.
    /// </summary>
    /// <param name="hex">The input as hexadecimal.</param>
    /// <returns>The number of bytes consumed.</returns>
    private static int Consumed(string hex)
    {
        CanonicalCborReader reader = new(Convert.FromHexString(hex));
        _ = reader.ReadInt64();
        return reader.BytesConsumed;
    }
}
