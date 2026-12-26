using System.IO.Compression;

using BackupZCrypt.Infrastructure.Algorithms.Compression;
using BackupZCrypt.TestUtilities.Data;

namespace BackupZCrypt.UnitTests.Infrastructure.Algorithms.Compression;

/// <summary>
/// Tests the one compressor every compressed chunk and manifest is written and read with: round
/// trips, its output bound, and the refusal of damaged data and of frames that expand past their
/// destination.
/// </summary>
public sealed class ZstdCompressionStrategyTests
{
    private readonly ZstdCompressionStrategy compression = new();

    [Theory]
    [InlineData(0, 64)]
    [InlineData(1, 64)]
    [InlineData(1000, 1066)]
    [InlineData(128 * 1024, 128 * 1024 * 257 / 256)]
    [InlineData(4 * 1024 * 1024, (4 * 1024 * 1024) + (16 * 1024))]
    internal void GetMaximumCompressedLength_IsTheZstandardCompressBound(int length, int expected)
    {
        Assert.Equal(expected, this.compression.GetMaximumCompressedLength(length));
    }

    [Fact]
    internal void GetMaximumCompressedLength_OfANegativeLength_Throws()
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => this.compression.GetMaximumCompressedLength(-1));

        Assert.Equal("length", exception.ParamName);
    }

    [Theory]
    [InlineData("empty", 0)]
    [InlineData("text", 1)]
    [InlineData("text", 64 * 1024)]
    [InlineData("random", 64 * 1024)]
    internal void CompressThenDecompress_RestoresTheInput(string kind, int length)
    {
        var input = kind is "random" ? DeterministicData.RandomBytes(length, 5) : DeterministicData.CompressibleBytes(length, 5);

        var frame = this.Compress(input);
        var output = new byte[input.Length];
        var written = this.compression.Decompress(frame, output);

        Assert.Equal(input.Length, written);
        Assert.Equal(input, output);
        Assert.InRange(frame.Length, 1, this.compression.GetMaximumCompressedLength(input.Length));
    }

    [Fact]
    internal void Compress_ShrinksRedundantData()
    {
        var input = DeterministicData.CompressibleBytes(64 * 1024, 9);

        Assert.True(this.Compress(input).Length < input.Length / 3);
    }

    [Fact]
    internal void Compress_IntoADestinationTooShortForTheFrame_Throws()
    {
        var input = DeterministicData.RandomBytes(4096, 1);

        var exception = Assert.Throws<ArgumentException>(() => this.compression.Compress(input, new byte[100]));

        Assert.Equal("destination", exception.ParamName);
    }

    [Fact]
    internal void Decompress_OfAFrameThatExpandsPastTheDestination_RefusesItInsteadOfReadingItToItsEnd()
    {
        var bomb = this.Compress(new byte[4 * 1024 * 1024]);

        Assert.True(bomb.Length < 1024);
        _ = Assert.Throws<InvalidDataException>(() => this.compression.Decompress(bomb, new byte[64 * 1024]));
        _ = Assert.Throws<InvalidDataException>(() => this.compression.Decompress(bomb, new byte[(4 * 1024 * 1024) - 1]));
    }

    [Theory]
    [InlineData("damaged magic number")]
    [InlineData("truncated frame")]
    [InlineData("frame without its header")]
    [InlineData("random bytes")]
    [InlineData("nothing")]
    internal void Decompress_OfDamagedData_Throws(string damage)
    {
        var frame = this.Compress(DeterministicData.CompressibleBytes(10_000, 3));
        var source = damage switch
        {
            "damaged magic number" => [(byte)(frame[0] ^ 0xFF), .. frame[1..]],
            "truncated frame" => frame[..^1],
            "frame without its header" => frame[6..],
            "nothing" => [],
            _ => DeterministicData.RandomBytes(frame.Length, 4),
        };

        _ = Assert.Throws<InvalidDataException>(() => this.compression.Decompress(source, new byte[10_000]));
    }

    [Fact]
    internal void Decompress_ReadsFramesWrittenAtAnyLevelOrByAStreamAndConcatenatedFrames()
    {
        var first = DeterministicData.CompressibleBytes(20_000, 1);
        var second = DeterministicData.CompressibleBytes(30_000, 2);
        var highLevelBuffer = new byte[this.compression.GetMaximumCompressedLength(first.Length)];
        Assert.True(ZstandardEncoder.TryCompress(first, highLevelBuffer, out var highLevelLength, quality: 19, windowLog2: 0));
        var highLevelFrame = highLevelBuffer[..highLevelLength];
        using var streamed = new MemoryStream();
        using (var stream = new ZstandardStream(streamed, new ZstandardCompressionOptions { Quality = 1 }, leaveOpen: true))
        {
            stream.Write(second);
        }

        var output = new byte[first.Length + second.Length];
        var written = this.compression.Decompress([.. highLevelFrame, .. streamed.ToArray()], output);

        Assert.Equal(output.Length, written);
        Assert.Equal([.. first, .. second], output);
    }

    [Fact]
    internal void CompressAndDecompress_FromManyThreadsAtOnce_KeepEveryResultIntact()
    {
        var inputs = Enumerable.Range(0, 64).Select(static i => DeterministicData.CompressibleBytes((8 * 1024) + i, i)).ToArray();
        var outputs = new byte[inputs.Length][];

        Parallel.For(
            0,
            inputs.Length,
            new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = TestContext.Current.CancellationToken },
            i =>
            {
                var frame = this.Compress(inputs[i]);
                outputs[i] = new byte[inputs[i].Length];
                _ = this.compression.Decompress(frame, outputs[i]);
            }
        );

        Assert.All(Enumerable.Range(0, inputs.Length), i => Assert.Equal(inputs[i], outputs[i]));
    }

    private byte[] Compress(byte[] input)
    {
        var frame = new byte[this.compression.GetMaximumCompressedLength(input.Length)];
        return frame[..this.compression.Compress(input, frame)];
    }
}
