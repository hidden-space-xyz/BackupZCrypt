using System.Buffers;
using System.Text;
using System.Text.Json;

using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.UnitTests.Domain.Archive;

/// <summary>
/// Tests how a chunk hash is read from and written to the manifest document.
/// </summary>
public sealed class ChunkHashJsonConverterTests
{
    private static readonly byte[] Bytes = [.. Enumerable.Repeat((byte)0xFB, EncryptionConstants.ChunkHashSize)];

    private static readonly string Canonical = Convert.ToBase64String(Bytes);

    [Fact]
    internal void Read_OfTheCanonicalBase64_ReadsTheHash()
    {
        Assert.Equal(ChunkHash.FromBytes(Bytes), Read(Quoted(Canonical)));
    }

    [Fact]
    internal void Read_OfTheCanonicalBase64WithEscapedCharacters_ReadsTheHash()
    {
        var escaped = Quoted(Canonical.Replace("+", "\\u002B", StringComparison.Ordinal));

        Assert.Equal(ChunkHash.FromBytes(Bytes), Read(escaped));
    }

    [Fact]
    internal void Read_OfAStringSplitAcrossSegments_ReadsTheHash()
    {
        Assert.Equal(ChunkHash.FromBytes(Bytes), ReadSplit(Quoted(Canonical)));
    }

    [Theory]
    [InlineData("12")]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("[]")]
    [InlineData("\"AQID\"")]
    [InlineData("\"AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQF=\"")]
    internal void Read_OfAValueThatIsNotTheCanonicalStringOfAHash_Throws(string json)
    {
        _ = Assert.Throws<JsonException>(() => Read(Encoding.UTF8.GetBytes(json)));
    }

    [Fact]
    internal void Read_OfAStringLongerThanAnyEscapedHash_Throws()
    {
        var json = Quoted(new string('A', (6 * ChunkHash.Base64Length) + 1));

        _ = Assert.Throws<JsonException>(() => Read(json));
        _ = Assert.Throws<JsonException>(() => ReadSplit(json));
    }

    [Fact]
    internal void Write_WritesTheCanonicalBase64EscapedAsTheSameString()
    {
        var buffer = new ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            new ChunkHashJsonConverter().Write(writer, ChunkHash.FromBytes(Bytes), JsonSerializerOptions.Default);
        }

        Assert.Equal(JsonSerializer.Serialize(Canonical), Encoding.UTF8.GetString(buffer.WrittenSpan));
        Assert.Contains("\\u002B", Encoding.UTF8.GetString(buffer.WrittenSpan), StringComparison.Ordinal);
    }

    [Fact]
    internal void Write_WithoutAWriter_Throws()
    {
        _ = Assert.Throws<ArgumentNullException>(
            () => new ChunkHashJsonConverter().Write(null!, ChunkHash.FromBytes(Bytes), JsonSerializerOptions.Default)
        );
    }

    private static byte[] Quoted(string text)
    {
        return Encoding.UTF8.GetBytes("\"" + text + "\"");
    }

    private static ChunkHash Read(byte[] json)
    {
        var reader = new Utf8JsonReader(json);
        Assert.True(reader.Read());
        return new ChunkHashJsonConverter().Read(ref reader, typeof(ChunkHash), JsonSerializerOptions.Default);
    }

    private static ChunkHash ReadSplit(byte[] json)
    {
        var first = new Segment(json.AsMemory(0, json.Length / 2));
        var last = first.Append(json.AsMemory(json.Length / 2));
        var reader = new Utf8JsonReader(new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length));
        Assert.True(reader.Read());
        Assert.True(reader.HasValueSequence);
        return new ChunkHashJsonConverter().Read(ref reader, typeof(ChunkHash), JsonSerializerOptions.Default);
    }

    /// <summary>
    /// One segment of a JSON text split across buffers.
    /// </summary>
    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        public Segment(ReadOnlyMemory<byte> memory)
        {
            this.Memory = memory;
        }

        public Segment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new Segment(memory) { RunningIndex = this.RunningIndex + this.Memory.Length };
            this.Next = next;
            return next;
        }
    }
}
