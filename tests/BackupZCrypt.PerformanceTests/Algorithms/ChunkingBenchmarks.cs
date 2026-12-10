using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.PerformanceTests.Configuration;
using BackupZCrypt.PerformanceTests.Support;

using BenchmarkDotNet.Attributes;

namespace BackupZCrypt.PerformanceTests.Algorithms;

/// <summary>
/// Measures FastCDC content-defined chunking, which every byte a create or update reads passes
/// through before anything else, so its throughput caps theirs whatever the cipher.
/// </summary>
/// <remarks>
/// The stream is 64 MiB of random bytes in memory, so the figure is the chunker's own: the rolling
/// hash, the copy of every chunk into a pooled buffer, and the wipe of that buffer, with no disk in the
/// way. Random content spreads the cut points around the average chunk size as real data does.
/// </remarks>
[MemoryDiagnoser]
[BenchmarkCategory(BenchmarkCategories.Chunking)]
[Throughput(StreamLength)]
public class ChunkingBenchmarks
{
    /// <summary>
    /// The length of the chunked stream, long enough to hold dozens of chunks.
    /// </summary>
    private const int StreamLength = 64 * 1024 * 1024;

    /// <summary>
    /// The production chunker.
    /// </summary>
    private readonly IChunkingStrategy chunker = ProductionAlgorithms.Chunking;

    /// <summary>
    /// The bytes every invocation chunks.
    /// </summary>
    private byte[] content = [];

    /// <summary>
    /// Generates the stream's content.
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        this.content = ChunkContent.Random.Generate(StreamLength, seed: 1);
    }

    /// <summary>
    /// Splits the whole stream into chunks and disposes of each as a backup does once it is stored.
    /// </summary>
    /// <returns>The number of chunks, which also keeps the work from being optimized away.</returns>
    [Benchmark]
    public async Task<int> ChunkRandomStream()
    {
        using var source = new MemoryStream(this.content, writable: false);
        var chunks = 0;

        await foreach (var chunk in this.chunker.ChunkAsync(source))
        {
            chunk.Dispose();
            chunks++;
        }

        return chunks;
    }
}
