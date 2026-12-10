using System.Buffers;
using System.Security.Cryptography;

using BackupZCrypt.Infrastructure.Algorithms.Chunking;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.UnitTests.Infrastructure.Support;

namespace BackupZCrypt.UnitTests.Infrastructure.Algorithms.Chunking;

/// <summary>
/// Tests content-defined chunking: the size bounds, the boundaries every archive already written was
/// deduplicated against, their stability around an edit, and their independence from how the stream
/// delivers its bytes.
/// </summary>
public sealed class FastCdcChunkingStrategyTests
{
    private const int KiB = 1024;

    private const int MiB = 1024 * KiB;

    private const int MinimumSize = 256 * KiB;

    private const int MaximumSize = 4 * MiB;

    private const int StrictMaskMatch = 1_131_828;

    private const int LenientMaskMatch = 3_003_710;

    private static readonly byte[] RandomData = DeterministicData.RandomBytes(12 * MiB, 20_241_210);

    private readonly FastCdcChunkingStrategy strategy = new();

    [Fact]
    internal async Task ChunkAsync_OfAnEmptyStream_YieldsNoChunk()
    {
        Assert.Empty(await this.ChunkLengthsAsync(new MemoryStream([])));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1000)]
    [InlineData(MinimumSize)]
    internal async Task ChunkAsync_OfAStreamNoLongerThanTheMinimumSize_YieldsItWhole(int length)
    {
        var data = DeterministicData.RandomBytes(length, length);

        var chunks = await this.ChunkAllAsync(new MemoryStream(data));

        Assert.Equal(data, Assert.Single(chunks));
    }

    [Fact]
    internal async Task ChunkAsync_YieldsIndependentChunksThatReassembleTheStreamWithinTheSizeBounds()
    {
        List<IMemoryOwner<byte>> owners = [];

        try
        {
            await foreach (var chunk in this.strategy.ChunkAsync(new MemoryStream(RandomData), TestContext.Current.CancellationToken))
            {
                owners.Add(chunk);
            }

            using var reassembled = new MemoryStream();
            owners.ForEach(owner => reassembled.Write(owner.Memory.Span));

            Assert.True(reassembled.ToArray().AsSpan().SequenceEqual(RandomData));
            Assert.All(owners[..^1], static owner => Assert.InRange(owner.Memory.Length, MinimumSize, MaximumSize));
            Assert.InRange(owners[^1].Memory.Length, 1, MaximumSize);
        }
        finally
        {
            owners.ForEach(static owner => owner.Dispose());
        }
    }

    [Fact]
    internal async Task ChunkAsync_CutsAtTheBoundariesEveryArchiveAlreadyWrittenWasDeduplicatedAgainst()
    {
        int[] expected = [1_131_828, 1_871_882, 1_062_071, 1_074_269, 1_854_838, 1_936_572, 1_466_095, 1_454_757, 730_600];

        Assert.Equal(expected, await this.ChunkLengthsAsync(new MemoryStream(RandomData)));
    }

    [Theory]
    [InlineData(StrictMaskMatch, 200 * KiB, false)]
    [InlineData(StrictMaskMatch, MinimumSize + 64, true)]
    [InlineData(StrictMaskMatch, 600 * KiB, true)]
    [InlineData(StrictMaskMatch, (600 * KiB) + 1, true)]
    [InlineData(LenientMaskMatch, 600 * KiB, false)]
    [InlineData(LenientMaskMatch, MiB - 1, false)]
    [InlineData(LenientMaskMatch, MiB, true)]
    [InlineData(LenientMaskMatch, (1536 * KiB) + 1, true)]
    [InlineData(LenientMaskMatch, 3 * MiB, true)]
    [InlineData(LenientMaskMatch, MaximumSize - 1, true)]
    internal async Task ChunkAsync_CutsWhereTheLast64BytesMatchTheMaskOfTheChunksSize_NeverBeforeTheMinimum(
        int cutInRandomData,
        int position,
        bool cuts
    )
    {
        var data = new byte[MaximumSize];
        RandomData.AsSpan((cutInRandomData - 63)..(cutInRandomData + 1)).CopyTo(data.AsSpan(position - 63));

        var lengths = await this.ChunkLengthsAsync(new MemoryStream(data));

        Assert.Equal(cuts ? [position, MaximumSize - position] : [MaximumSize], lengths);
    }

    [Fact]
    internal async Task ChunkAsync_OfDataThatNeverMatchesTheCutMask_ForcesBoundariesAtTheMaximumSize()
    {
        var lengths = await this.ChunkLengthsAsync(new MemoryStream(new byte[(2 * MaximumSize) + 12_345]));

        Assert.Equal([MaximumSize, MaximumSize, 12_345], lengths);
    }

    [Theory]
    [InlineData("insert one byte at the start")]
    [InlineData("insert a kilobyte in the middle")]
    [InlineData("delete a byte in the middle")]
    [InlineData("overwrite a byte in the middle")]
    internal async Task ChunkAsync_AfterALocalEdit_ReusesEveryChunkButTheOnesAroundTheEdit(string edit)
    {
        var middle = 5 * MiB;
        var edited = edit switch
        {
            "insert one byte at the start" => [0x5A, .. RandomData],
            "insert a kilobyte in the middle" => [.. RandomData[..middle], .. new byte[KiB], .. RandomData[middle..]],
            "delete a byte in the middle" => [.. RandomData[..middle], .. RandomData[(middle + 1)..]],
            _ => Overwrite(RandomData, middle),
        };

        var original = await this.ChunkHashesAsync(new MemoryStream(RandomData));
        var changed = await this.ChunkHashesAsync(new MemoryStream(edited));

        var reused = changed.Count(original.Contains);
        Assert.InRange(changed.Count - reused, 1, 2);
        Assert.InRange(original.Count - reused, 1, 2);
        Assert.Equal(original[^1], changed[^1]);
    }

    [Theory]
    [InlineData("seekable")]
    [InlineData("non-seekable, odd-sized reads")]
    [InlineData("non-seekable, seven bytes per read")]
    [InlineData("announces fewer bytes than it holds")]
    [InlineData("announces more bytes than it holds")]
    internal async Task ChunkAsync_FindsTheSameBoundariesHoweverTheStreamDeliversItsBytes(string delivery)
    {
        var data = RandomData[..(7 * MiB)];
        Stream stream = delivery switch
        {
            "seekable" => new MemoryStream(data),
            "non-seekable, odd-sized reads" => new TricklingStream(data, 65_537),
            "non-seekable, seven bytes per read" => new TricklingStream(data, 7),
            "announces fewer bytes than it holds" => new AnnouncedLengthStream(data, 10),
            _ => new AnnouncedLengthStream(data, 20 * MiB),
        };

        var lengths = await this.ChunkLengthsAsync(stream);

        Assert.Equal(await this.ChunkLengthsAsync(new MemoryStream(data)), lengths);
        Assert.Equal(data.Length, lengths.Sum());
        Assert.True(lengths.Length > 2);
    }

    [Fact]
    internal async Task ChunkAsync_StartsAtTheStreamsCurrentPosition()
    {
        var data = DeterministicData.RandomBytes(1000, 1);
        var stream = new MemoryStream(data) { Position = 600 };

        var chunks = await this.ChunkAllAsync(stream);

        Assert.Equal(data[600..], Assert.Single(chunks));
    }

    [Fact]
    internal void ChunkAsync_WithoutAStream_ThrowsBeforeEnumerating()
    {
        var exception = Assert.Throws<ArgumentNullException>(() => this.strategy.ChunkAsync(null!, TestContext.Current.CancellationToken));

        Assert.Equal("source", exception.ParamName);
    }

    [Fact]
    internal async Task ChunkAsync_WhenAlreadyCancelled_ThrowsBeforeReading()
    {
        var stream = new TricklingStream(RandomData, int.MaxValue);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await using var chunks = this.strategy.ChunkAsync(stream, cancellation.Token).GetAsyncEnumerator(TestContext.Current.CancellationToken);

        _ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await chunks.MoveNextAsync());
    }

    [Fact]
    internal async Task ChunkAsync_CancelledBetweenChunks_StopsBeforeTheNextOne()
    {
        using var cancellation = new CancellationTokenSource();
        await using var chunks = this.strategy.ChunkAsync(new MemoryStream(RandomData), cancellation.Token).GetAsyncEnumerator(TestContext.Current.CancellationToken);

        Assert.True(await chunks.MoveNextAsync());
        chunks.Current.Dispose();
        await cancellation.CancelAsync();

        _ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await chunks.MoveNextAsync());
    }

    [Theory]
    [InlineData(0, 0, 1)]
    [InlineData(100, 0, 101)]
    [InlineData(1000, 600, 401)]
    [InlineData(1000, 1000, 1)]
    [InlineData(1000, 5000, 1)]
    [InlineData(MaximumSize - 2, 0, MaximumSize - 1)]
    [InlineData(MaximumSize - 1, 0, MaximumSize)]
    [InlineData(MaximumSize, 0, MaximumSize)]
    [InlineData(10L * 1024 * MiB, 0, MaximumSize)]
    internal void InitialWindowSize_OfASeekableStream_CoversWhatIsLeftPlusOneUpToTheMaximumChunk(
        long length,
        long position,
        int expected
    )
    {
        using var stream = new AnnouncedLengthStream([], length) { Position = position };

        Assert.Equal(expected, FastCdcChunkingStrategy.InitialWindowSize(stream));
    }

    [Fact]
    internal void InitialWindowSize_OfAStreamThatCannotSeek_IsTheMaximumChunk()
    {
        using var stream = new TricklingStream([1, 2, 3], 1);

        Assert.Equal(MaximumSize, FastCdcChunkingStrategy.InitialWindowSize(stream));
    }

    private static byte[] Overwrite(byte[] data, int index)
    {
        var copy = (byte[])data.Clone();
        copy[index] ^= 0xFF;
        return copy;
    }

    private async Task<List<byte[]>> ChunkAllAsync(Stream stream)
    {
        List<byte[]> chunks = [];

        await foreach (var chunk in this.strategy.ChunkAsync(stream, TestContext.Current.CancellationToken))
        {
            using (chunk)
            {
                chunks.Add(chunk.Memory.ToArray());
            }
        }

        return chunks;
    }

    private async Task<int[]> ChunkLengthsAsync(Stream stream)
    {
        List<int> lengths = [];

        await foreach (var chunk in this.strategy.ChunkAsync(stream, TestContext.Current.CancellationToken))
        {
            using (chunk)
            {
                lengths.Add(chunk.Memory.Length);
            }
        }

        return [.. lengths];
    }

    private async Task<List<string>> ChunkHashesAsync(Stream stream)
    {
        List<string> hashes = [];

        await foreach (var chunk in this.strategy.ChunkAsync(stream, TestContext.Current.CancellationToken))
        {
            using (chunk)
            {
                hashes.Add(Convert.ToHexString(SHA256.HashData(chunk.Memory.Span)));
            }
        }

        return hashes;
    }
}
