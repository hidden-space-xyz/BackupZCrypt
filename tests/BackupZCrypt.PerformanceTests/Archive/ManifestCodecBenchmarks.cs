using System.Globalization;

using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.PerformanceTests.Configuration;
using BackupZCrypt.PerformanceTests.Support;
using BackupZCrypt.TestUtilities.Data;

using BenchmarkDotNet.Attributes;

namespace BackupZCrypt.PerformanceTests.Archive;

/// <summary>
/// Measures encoding and decoding the manifest of an archive listing a thousand and fifty thousand
/// files: serializing, compressing, padding, and encrypting it, and the reverse. Every operation
/// decodes the manifest before it starts, and a create or update encodes it before it finishes, so its
/// cost grows with the number of files whatever changed.
/// </summary>
/// <remarks>
/// The manifest is shaped like a real one: paths a few folders deep, one chunk per file with an
/// occasional large file of several, two in three chunks stored compressed, a pack per two hundred
/// files, modification times to the tick as file systems record them, and an occasional read-only
/// file. It is encrypted with the cipher recommended on this
/// machine, as a new archive is.
/// </remarks>
[MemoryDiagnoser]
[BenchmarkCategory(BenchmarkCategories.Manifest)]
public class ManifestCodecBenchmarks
{
    /// <summary>
    /// The number of files that share one pack.
    /// </summary>
    private const int FilesPerPack = 200;

    /// <summary>
    /// One file in this many is large enough to hold several chunks.
    /// </summary>
    private const int LargeFileInterval = 50;

    /// <summary>
    /// The number of chunks a large file holds.
    /// </summary>
    private const int LargeFileChunks = 4;

    /// <summary>
    /// The extensions the listed files cycle through.
    /// </summary>
    private static readonly string[] Extensions = ["txt", "docx", "jpg", "pdf", "cs", "json", "png", "xlsx"];

    /// <summary>
    /// The cipher the manifest is encrypted with.
    /// </summary>
    private readonly EncryptionAlgorithm algorithm = RecommendedEncryption.ForThisComputer;

    /// <summary>
    /// The production cipher for <see cref="algorithm"/>.
    /// </summary>
    private IEncryptionAlgorithmStrategy encryption = null!;

    /// <summary>
    /// The production compressor.
    /// </summary>
    private ICompressionStrategy compression = null!;

    /// <summary>
    /// The archive keys whose manifest sub-key the manifest is encrypted with.
    /// </summary>
    private ArchiveKeys? keys;

    /// <summary>
    /// The manifest to encode.
    /// </summary>
    private ChunkManifestData manifest = null!;

    /// <summary>
    /// The encoded manifest file to decode, encoded once during setup.
    /// </summary>
    private byte[] manifestFile = [];

    /// <summary>
    /// Gets or sets the number of files the manifest lists.
    /// </summary>
    [Params(1_000, 50_000)]
    public int FileCount { get; set; }

    /// <summary>
    /// Builds the manifest, encodes it once for the decoding benchmark, and checks that it decodes
    /// back to every file.
    /// </summary>
    /// <exception cref="InvalidOperationException">The encoded manifest does not decode to every file.</exception>
    [GlobalSetup]
    public void Setup()
    {
        this.encryption = ProductionAlgorithms.Encryption(this.algorithm);
        this.compression = ProductionAlgorithms.Compression;
        this.keys = ProductionAlgorithms.Keys(this.algorithm);
        this.manifest = this.BuildManifest();
        this.manifestFile = ManifestCodec.Encrypt(this.manifest, this.keys.ManifestEncryptionKey, this.encryption, this.compression);

        if (this.DecodeManifest() != this.FileCount)
        {
            throw new InvalidOperationException("The encoded manifest did not decode back to every file.");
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
    /// Encodes the manifest into the bytes of a manifest file, as a create or update saves it.
    /// </summary>
    /// <returns>The length of the manifest file.</returns>
    [Benchmark]
    public int Encode()
    {
        return ManifestCodec.Encrypt(this.manifest, this.keys!.ManifestEncryptionKey, this.encryption, this.compression).Length;
    }

    /// <summary>
    /// Reads the preamble of the manifest file and decodes its payload, as every operation opens an
    /// archive.
    /// </summary>
    /// <returns>The number of files the decoded manifest lists.</returns>
    /// <exception cref="InvalidOperationException">The manifest does not decode.</exception>
    [Benchmark]
    public int Decode()
    {
        return this.DecodeManifest();
    }

    /// <summary>
    /// Reads the preamble of the manifest file and decodes its payload.
    /// </summary>
    /// <returns>The number of files the decoded manifest lists.</returns>
    /// <exception cref="InvalidOperationException">The manifest does not decode.</exception>
    private int DecodeManifest()
    {
        var preamble = ManifestCodec.ReadPreamble(this.manifestFile)
            ?? throw new InvalidOperationException("The manifest preamble was not recognized.");

        var decoded = ManifestCodec.Decrypt(preamble, this.keys!.ManifestEncryptionKey, this.encryption, this.compression)
            ?? throw new InvalidOperationException("The manifest did not decrypt.");

        return decoded.Files.Count;
    }

    /// <summary>
    /// Draws the next bytes from a seeded generator.
    /// </summary>
    /// <param name="random">The generator.</param>
    /// <param name="length">The number of bytes.</param>
    /// <returns>The bytes.</returns>
    private static byte[] NextBytes(Random random, int length)
    {
        var bytes = new byte[length];
        random.NextBytes(bytes);
        return bytes;
    }

    /// <summary>
    /// Builds a manifest of <see cref="FileCount"/> files with deterministic content.
    /// </summary>
    /// <returns>The manifest.</returns>
    private ChunkManifestData BuildManifest()
    {
        var random = new Random(9);
        var packNameBytes = BackupLayout.NewPackName().Length / 2;
        var packs = Enumerable
            .Range(0, Math.Max(1, this.FileCount / FilesPerPack))
            .Select(_ => Convert.ToHexStringLower(NextBytes(random, packNameBytes)))
            .ToArray();
        var overhead = ChunkCrypto.GetSealOverhead(this.algorithm);
        var firstModified = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        List<ChunkManifestFileEntry> files = new(this.FileCount);

        for (var index = 0; index < this.FileCount; index++)
        {
            var chunkCount = index % LargeFileInterval == 0 ? LargeFileChunks : 1;
            var chunks = new ChunkManifestChunkRef[chunkCount];

            for (var chunkIndex = 0; chunkIndex < chunkCount; chunkIndex++)
            {
                var size = chunkCount == 1 ? random.Next(512, ChunkSizes.Minimum) : ChunkSizes.Average;
                var compressed = random.Next(3) != 0;
                var storedLength = (compressed ? size / 2 : size) + overhead;

                chunks[chunkIndex] = new ChunkManifestChunkRef(
                    Convert.ToBase64String(NextBytes(random, EncryptionConstants.ChunkHashSize)),
                    size,
                    packs[random.Next(packs.Length)],
                    random.Next(BackupConstants.MaximumPackSize - storedLength),
                    storedLength,
                    compressed
                );
            }

            files.Add(
                new ChunkManifestFileEntry(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Documents/Project {index / 1000:D3}/Folder {index / 25 % 40:D2}/file-{index:D6}.{Extensions[index % Extensions.Length]}"
                    ),
                    chunks,
                    firstModified.AddTicks(random.NextInt64(365 * TimeSpan.TicksPerDay)),
                    index % 40 == 0 ? ManifestFileAttributes.ReadOnly : null
                )
            );
        }

        return new ChunkManifestData(
            new ManifestHeader(
                this.algorithm,
                KeyDerivationAlgorithm.Argon2id,
                KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Argon2id),
                CompressionMode.Automatic
            ),
            DeterministicData.RandomBytes(EncryptionConstants.SaltSize, seed: 10),
            files
        );
    }
}
