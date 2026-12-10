using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.PerformanceTests.Configuration;
using BackupZCrypt.PerformanceTests.Support;

using BenchmarkDotNet.Attributes;

namespace BackupZCrypt.PerformanceTests.Algorithms;

/// <summary>
/// Measures the keyed BLAKE2b-256 hash that identifies every chunk. A backup hashes every chunk it
/// reads, stored or deduplicated, and a restore or verify hashes every chunk again to check it, so this
/// cost is paid on every byte in both directions.
/// </summary>
[MemoryDiagnoser]
[BenchmarkCategory(BenchmarkCategories.Hashing)]
[Throughput(nameof(ChunkSize))]
public class ChunkHashBenchmarks
{
    /// <summary>
    /// The production chunk hash strategy.
    /// </summary>
    private readonly IChunkHashStrategy strategy = ProductionAlgorithms.ChunkHash;

    /// <summary>
    /// The buffer the hash is written to.
    /// </summary>
    private readonly byte[] hash = new byte[EncryptionConstants.ChunkHashSize];

    /// <summary>
    /// The archive keys whose chunk hash sub-key the hash is computed under.
    /// </summary>
    private ArchiveKeys? keys;

    /// <summary>
    /// The chunk to hash.
    /// </summary>
    private byte[] chunk = [];

    /// <summary>
    /// Gets or sets the length of the hashed chunk: the shortest, the average, and the longest chunk
    /// the chunker cuts.
    /// </summary>
    [Params(ChunkSizes.Minimum, ChunkSizes.Average, ChunkSizes.Maximum)]
    public int ChunkSize { get; set; }

    /// <summary>
    /// Expands the keys and generates the chunk.
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        this.keys = ProductionAlgorithms.Keys(EncryptionAlgorithm.Aegis256);
        this.chunk = ChunkContent.Random.Generate(this.ChunkSize, seed: 2);
    }

    /// <summary>
    /// Wipes the keys.
    /// </summary>
    [GlobalCleanup]
    public void Cleanup()
    {
        this.keys?.Dispose();
    }

    /// <summary>
    /// Computes the keyed hash of the chunk.
    /// </summary>
    /// <returns>The hash.</returns>
    [Benchmark]
    public byte[] HashChunk()
    {
        this.strategy.ComputeHash(this.chunk, this.keys!.ChunkHashKey, this.hash);
        return this.hash;
    }
}
