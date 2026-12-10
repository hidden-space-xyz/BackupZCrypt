using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.PerformanceTests.Configuration;
using BackupZCrypt.PerformanceTests.Support;

using BenchmarkDotNet.Attributes;

namespace BackupZCrypt.PerformanceTests.Algorithms;

/// <summary>
/// Measures Zstandard compression and decompression of an average-sized chunk, on text that
/// compresses well and on random bytes that do not compress at all.
/// </summary>
/// <remarks>
/// The automatic compression mode decides by the file's extension alone and compresses every chunk of
/// a file whose extension it does not know, so the random case is what a backup pays for each chunk of
/// such a file that turns out to be incompressible. The decision itself is a set lookup per file, too
/// cheap to measure apart from the compression it leads to.
/// </remarks>
[MemoryDiagnoser]
[BenchmarkCategory(BenchmarkCategories.Compression)]
[Throughput(ChunkSizes.Average)]
public class CompressionBenchmarks
{
    /// <summary>
    /// The production compressor.
    /// </summary>
    private readonly ICompressionStrategy strategy = ProductionAlgorithms.Compression;

    /// <summary>
    /// The chunk to compress.
    /// </summary>
    private byte[] chunk = [];

    /// <summary>
    /// The buffer compression writes to, as long as the compressor's bound for the chunk.
    /// </summary>
    private byte[] compressionBuffer = [];

    /// <summary>
    /// The compressed frame decompression reads, compressed once during setup.
    /// </summary>
    private byte[] frame = [];

    /// <summary>
    /// The buffer decompression writes to.
    /// </summary>
    private byte[] decompressed = [];

    /// <summary>
    /// Gets or sets the kind of bytes the chunk holds.
    /// </summary>
    [ParamsAllValues]
    public ChunkContent Content { get; set; }

    /// <summary>
    /// Generates the chunk, compresses it once for the decompression benchmark, and checks that the
    /// frame decompresses back to the same bytes.
    /// </summary>
    /// <exception cref="InvalidOperationException">The frame does not decompress back to the chunk.</exception>
    [GlobalSetup]
    public void Setup()
    {
        this.chunk = this.Content.Generate(ChunkSizes.Average, seed: 5);
        this.compressionBuffer = new byte[this.strategy.GetMaximumCompressedLength(this.chunk.Length)];
        this.frame = this.compressionBuffer.AsSpan(0, this.strategy.Compress(this.chunk, this.compressionBuffer)).ToArray();
        this.decompressed = new byte[this.chunk.Length];

        if (
            this.strategy.Decompress(this.frame, this.decompressed) != this.chunk.Length
            || !this.decompressed.AsSpan().SequenceEqual(this.chunk)
        )
        {
            throw new InvalidOperationException("The compressed chunk did not decompress back to its content.");
        }
    }

    /// <summary>
    /// Compresses the chunk into a single frame, as a backup does before sealing it.
    /// </summary>
    /// <returns>The length of the frame.</returns>
    [Benchmark]
    public int CompressChunk()
    {
        return this.strategy.Compress(this.chunk, this.compressionBuffer);
    }

    /// <summary>
    /// Decompresses the frame, as a restore or verify does after opening a chunk stored compressed.
    /// </summary>
    /// <returns>The length of the decompressed chunk.</returns>
    [Benchmark]
    public int DecompressChunk()
    {
        return this.strategy.Decompress(this.frame, this.decompressed);
    }
}
