namespace BackupZCrypt.PerformanceTests.Configuration;

/// <summary>
/// The categories benchmarks are grouped in, which <c>--anyCategories</c> selects on the command line.
/// </summary>
internal static class BenchmarkCategories
{
    /// <summary>
    /// FastCDC content-defined chunking.
    /// </summary>
    internal const string Chunking = "Chunking";

    /// <summary>
    /// Keyed BLAKE2b chunk hashing.
    /// </summary>
    internal const string Hashing = "Hashing";

    /// <summary>
    /// AEAD sealing and opening of chunks.
    /// </summary>
    internal const string Encryption = "Encryption";

    /// <summary>
    /// Zstandard compression and decompression of chunks.
    /// </summary>
    internal const string Compression = "Compression";

    /// <summary>
    /// The whole per-chunk path of a backup and of a restore.
    /// </summary>
    internal const string Pipeline = "Pipeline";

    /// <summary>
    /// Encoding and decoding of the encrypted manifest.
    /// </summary>
    internal const string Manifest = "Manifest";

    /// <summary>
    /// Password-based key derivation at the production cost, slow by design.
    /// </summary>
    internal const string KeyDerivation = "KeyDerivation";

    /// <summary>
    /// Create, update, and restore of a folder on disk through the application's use cases.
    /// </summary>
    internal const string EndToEnd = "EndToEnd";
}
