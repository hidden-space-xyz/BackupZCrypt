using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.PerformanceTests.Configuration;
using BackupZCrypt.PerformanceTests.Support;

using BenchmarkDotNet.Attributes;

namespace BackupZCrypt.PerformanceTests.Algorithms;

/// <summary>
/// Measures sealing and opening one chunk with each AEAD cipher an archive can use, through
/// <see cref="ChunkCrypto"/>, the layout every stored chunk is written in: a fresh random nonce,
/// the ciphertext, and the tag, with the chunk hash bound in as associated data.
/// </summary>
/// <remarks>
/// AEGIS-256 is the cipher recommended on a processor with AES instructions and XChaCha20-Poly1305
/// the one recommended without, so the pair shows both what a user gains from the recommendation and
/// whether either cipher regressed. Sealing runs once for every chunk a backup stores, and opening
/// once for every chunk a restore or verify reads.
/// </remarks>
[MemoryDiagnoser]
[BenchmarkCategory(BenchmarkCategories.Encryption)]
[Throughput(nameof(ChunkSize))]
public class EncryptionBenchmarks
{
    /// <summary>
    /// The cipher under measurement.
    /// </summary>
    private IEncryptionAlgorithmStrategy strategy = null!;

    /// <summary>
    /// The archive keys whose chunk encryption sub-key the chunk is sealed with.
    /// </summary>
    private ArchiveKeys? keys;

    /// <summary>
    /// The chunk to seal.
    /// </summary>
    private byte[] plaintext = [];

    /// <summary>
    /// The chunk hash bound into the stored chunk as associated data.
    /// </summary>
    private byte[] chunkHash = [];

    /// <summary>
    /// The buffer sealing writes the stored chunk to.
    /// </summary>
    private byte[] sealedChunk = [];

    /// <summary>
    /// The stored chunk opening reads, sealed once during setup.
    /// </summary>
    private byte[] storedChunk = [];

    /// <summary>
    /// The buffer opening writes the plaintext to.
    /// </summary>
    private byte[] openedChunk = [];

    /// <summary>
    /// Gets or sets the cipher the chunk is sealed with.
    /// </summary>
    [ParamsAllValues]
    public EncryptionAlgorithm Algorithm { get; set; }

    /// <summary>
    /// Gets or sets the length of the chunk: the shortest, the average, and the longest chunk the
    /// chunker cuts.
    /// </summary>
    [Params(ChunkSizes.Minimum, ChunkSizes.Average, ChunkSizes.Maximum)]
    public int ChunkSize { get; set; }

    /// <summary>
    /// Expands the keys, generates the chunk, seals it once for the opening benchmark, and checks that
    /// it opens back to the same bytes, so neither benchmark measures a broken path.
    /// </summary>
    /// <exception cref="InvalidOperationException">The sealed chunk does not open back to the plaintext.</exception>
    [GlobalSetup]
    public void Setup()
    {
        this.strategy = ProductionAlgorithms.Encryption(this.Algorithm);
        this.keys = ProductionAlgorithms.Keys(this.Algorithm);
        this.plaintext = ChunkContent.Random.Generate(this.ChunkSize, seed: 3);
        this.chunkHash = ChunkContent.Random.Generate(EncryptionConstants.ChunkHashSize, seed: 4);

        var storedLength = this.ChunkSize + ChunkCrypto.GetSealOverhead(this.Algorithm);
        this.sealedChunk = new byte[storedLength];
        this.storedChunk = new byte[storedLength];
        this.openedChunk = new byte[this.ChunkSize];

        ChunkCrypto.Seal(this.plaintext, this.chunkHash, this.keys.ChunkEncryptionKey, this.strategy, this.storedChunk);
        ChunkCrypto.Open(this.storedChunk, this.chunkHash, this.keys.ChunkEncryptionKey, this.strategy, this.openedChunk);

        if (!this.openedChunk.AsSpan().SequenceEqual(this.plaintext))
        {
            throw new InvalidOperationException("The sealed chunk did not open back to its plaintext.");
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
    /// Seals the chunk under a fresh nonce, as a backup stores it.
    /// </summary>
    /// <returns>The stored chunk.</returns>
    [Benchmark]
    public byte[] SealChunk()
    {
        ChunkCrypto.Seal(this.plaintext, this.chunkHash, this.keys!.ChunkEncryptionKey, this.strategy, this.sealedChunk);
        return this.sealedChunk;
    }

    /// <summary>
    /// Authenticates and decrypts the stored chunk, as a restore or verify reads it.
    /// </summary>
    /// <returns>The plaintext.</returns>
    [Benchmark]
    public byte[] OpenChunk()
    {
        ChunkCrypto.Open(this.storedChunk, this.chunkHash, this.keys!.ChunkEncryptionKey, this.strategy, this.openedChunk);
        return this.openedChunk;
    }
}
