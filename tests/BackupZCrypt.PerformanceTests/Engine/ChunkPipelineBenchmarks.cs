using BackupZCrypt.Application.Engine;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.PerformanceTests.Configuration;
using BackupZCrypt.PerformanceTests.Support;

using BenchmarkDotNet.Attributes;

namespace BackupZCrypt.PerformanceTests.Engine;

/// <summary>
/// Measures the inner loop of a backup and of a restore on one average-sized chunk, through the
/// engine's own <see cref="ChunkSealer"/>: hashing, compressing when the policy says so, and sealing a
/// chunk on the way in; opening, decompressing, and checking its hash on the way out.
/// </summary>
/// <remarks>
/// These are the steps the engine runs in parallel for every chunk it stores or reads, so their sum
/// bounds the speed of a create or restore on a fast disk. Reading and writing packs are left to the
/// end-to-end benchmarks.
/// </remarks>
[MemoryDiagnoser]
[BenchmarkCategory(BenchmarkCategories.Pipeline)]
[Throughput(ChunkSizes.Average)]
public class ChunkPipelineBenchmarks
{
    /// <summary>
    /// The archive keys the sealer hashes and encrypts with.
    /// </summary>
    private ArchiveKeys? keys;

    /// <summary>
    /// The engine's sealer, built as an archive's operations build it.
    /// </summary>
    private ChunkSealer sealer = null!;

    /// <summary>
    /// Whether the chunk is compressed before it is sealed.
    /// </summary>
    private ChunkCompression compression;

    /// <summary>
    /// The chunk to store.
    /// </summary>
    private byte[] chunk = [];

    /// <summary>
    /// The keyed hash of the chunk, computed once during setup for the read path.
    /// </summary>
    private byte[] chunkHash = [];

    /// <summary>
    /// The stored bytes of the chunk, sealed once during setup for the read path.
    /// </summary>
    private byte[] storedChunk = [];

    /// <summary>
    /// Whether <see cref="storedChunk"/> holds the chunk compressed.
    /// </summary>
    private bool storedCompressed;

    /// <summary>
    /// Gets or sets the cipher the archive is written with.
    /// </summary>
    [ParamsAllValues]
    public EncryptionAlgorithm Algorithm { get; set; }

    /// <summary>
    /// Gets or sets what the chunk holds and whether it is compressed.
    /// </summary>
    [ParamsAllValues]
    public ChunkScenario Scenario { get; set; }

    /// <summary>
    /// Builds the sealer, generates the chunk, and stores it once for the read path, checking that it
    /// reads back to the same bytes.
    /// </summary>
    /// <exception cref="InvalidOperationException">The stored chunk does not read back to the chunk.</exception>
    [GlobalSetup]
    public void Setup()
    {
        this.keys = ProductionAlgorithms.Keys(this.Algorithm);
        this.sealer = ChunkCipherSet
            .For(
                this.keys,
                ProductionAlgorithms.Encryption(this.Algorithm),
                ProductionAlgorithms.Compression,
                ProductionAlgorithms.ChunkHash
            )
            .Sealer;

        var content = this.Scenario is ChunkScenario.TextCompressed ? ChunkContent.Text : ChunkContent.Random;
        this.chunk = content.Generate(ChunkSizes.Average, seed: 8);
        this.compression = this.Scenario is ChunkScenario.RandomStored ? ChunkCompression.Never : ChunkCompression.Always;
        this.chunkHash = this.sealer.Hash(this.chunk);

        var (stored, compressed) = this.sealer.Seal(this.chunk, this.chunkHash, this.compression);

        using (stored)
        {
            this.storedChunk = stored.Span.ToArray();
            this.storedCompressed = compressed;
        }

        using var plaintext = this.sealer.Open(this.storedChunk, this.chunkHash, this.chunk.Length, this.storedCompressed);

        if (!plaintext.Span.SequenceEqual(this.chunk))
        {
            throw new InvalidOperationException("The stored chunk did not read back to its content.");
        }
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
    /// Hashes the chunk and seals it, compressed or not as the scenario says, as a backup stores a
    /// chunk it has not stored before.
    /// </summary>
    /// <returns>The length of the stored chunk.</returns>
    [Benchmark]
    public int HashAndSeal()
    {
        var hash = this.sealer.Hash(this.chunk);
        var (stored, _) = this.sealer.Seal(this.chunk, hash, this.compression);

        using (stored)
        {
            return stored.Length;
        }
    }

    /// <summary>
    /// Opens the stored chunk, decompresses it when it is stored compressed, and checks its hash, as a
    /// restore or verify reads a chunk.
    /// </summary>
    /// <returns>The length of the plaintext.</returns>
    [Benchmark]
    public int OpenAndVerify()
    {
        using var plaintext = this.sealer.Open(this.storedChunk, this.chunkHash, this.chunk.Length, this.storedCompressed);
        return plaintext.Length;
    }
}
