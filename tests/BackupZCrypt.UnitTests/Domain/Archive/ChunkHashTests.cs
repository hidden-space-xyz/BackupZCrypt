using BackupZCrypt.Domain.Archive;
using BackupZCrypt.UnitTests.Domain.Support;

namespace BackupZCrypt.UnitTests.Domain.Archive;

/// <summary>
/// Tests the chunk hash value: its bytes, its canonical Base64 form, and its equality.
/// </summary>
public sealed class ChunkHashTests
{
    private static readonly byte[] Bytes = TestCrypto.Bytes(EncryptionConstants.ChunkHashSize, 7);

    [Fact]
    internal void FromBytes_ThenToArray_ReturnsACopyOfTheSameBytes()
    {
        var hash = ChunkHash.FromBytes(Bytes);

        var copy = hash.ToArray();
        copy[0] ^= 0xFF;

        Assert.Equal(Bytes, hash.ToArray());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(31)]
    [InlineData(33)]
    internal void FromBytes_OfAnotherLengthThanAChunkHash_Throws(int length)
    {
        _ = Assert.Throws<ArgumentException>(() => ChunkHash.FromBytes(new byte[length]));
    }

    [Fact]
    internal void ToString_IsTheCanonicalBase64OfTheBytes()
    {
        var text = ChunkHash.FromBytes(Bytes).ToString();

        Assert.Equal(Convert.ToBase64String(Bytes), text);
        Assert.Equal(ChunkHash.Base64Length, text.Length);
    }

    [Fact]
    internal void TryParse_OfTheCanonicalBase64_ReadsTheSameHash()
    {
        Assert.True(ChunkHash.TryParse(Convert.ToBase64String(Bytes), out var hash));
        Assert.Equal(ChunkHash.FromBytes(Bytes), hash);
    }

    [Theory]
    [InlineData("")]
    [InlineData("AQID")]
    [InlineData("AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQE")]
    [InlineData("AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQE==")]
    [InlineData("AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQF=")]
    [InlineData("AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEB AQ=")]
    [InlineData("AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQ!=")]
    [InlineData("AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEB")]
    internal void TryParse_OfTextThatIsNotTheCanonicalFormOfAHash_Fails(string text)
    {
        Assert.False(ChunkHash.TryParse(text, out var hash));
        Assert.Equal(default(ChunkHash), hash);
    }

    [Fact]
    internal void TryFormat_IntoTooSmallABuffer_Fails()
    {
        var hash = ChunkHash.FromBytes(Bytes);

        Assert.False(hash.TryFormat(new char[ChunkHash.Base64Length - 1], out var written));
        Assert.Equal(0, written);
    }

    [Fact]
    internal void Equality_OfHashesOfTheSameBytes_Holds()
    {
        var hash = ChunkHash.FromBytes(Bytes);
        var same = ChunkHash.FromBytes([.. Bytes]);

        Assert.True(hash == same);
        Assert.False(hash != same);
        Assert.True(hash.Equals(same));
        Assert.True(hash.Equals((object)same));
        Assert.Equal(hash.GetHashCode(), same.GetHashCode());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(31)]
    internal void Equality_OfHashesDifferingInOneByte_Fails(int index)
    {
        var other = Bytes.ToArray();
        other[index] ^= 0x01;
        var hash = ChunkHash.FromBytes(Bytes);
        var different = ChunkHash.FromBytes(other);

        Assert.False(hash == different);
        Assert.True(hash != different);
        Assert.False(hash.Equals(different));
        Assert.False(hash.Equals((object)different));
    }

    [Fact]
    internal void Equals_OfAnObjectThatIsNotAHash_IsFalse()
    {
        var hash = ChunkHash.FromBytes(Bytes);

        Assert.False(hash.Equals(Convert.ToBase64String(Bytes)));
        Assert.False(hash.Equals(null));
    }
}
