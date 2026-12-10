using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.TestUtilities.Hosting;

using Microsoft.Extensions.DependencyInjection;

namespace BackupZCrypt.PerformanceTests.Support;

/// <summary>
/// The algorithm strategies the application's own service registrations resolve, the real key
/// derivation functions included, so the algorithm benchmarks measure exactly what a backup runs with.
/// </summary>
/// <remarks>
/// The provider lives as long as the process: the strategies are stateless singletons apart from the
/// compressor's pool of contexts, which a benchmark process is meant to warm up and keep.
/// </remarks>
internal static class ProductionAlgorithms
{
    /// <summary>
    /// The application's service graph with the production key derivation functions restored.
    /// </summary>
    private static readonly ServiceProvider Services = TestServices.CreateProvider(
        static services => services.UseRealKeyDerivation()
    );

    /// <summary>
    /// Gets the chunker backups split files with.
    /// </summary>
    internal static IChunkingStrategy Chunking => Services.GetRequiredService<IChunkingStrategy>();

    /// <summary>
    /// Gets the strategy that computes the keyed hash identifying each chunk.
    /// </summary>
    internal static IChunkHashStrategy ChunkHash => Services.GetRequiredService<IChunkHashStrategy>();

    /// <summary>
    /// Gets the compressor chunks and the manifest are compressed with.
    /// </summary>
    internal static ICompressionStrategy Compression => Services.GetRequiredService<ICompressionStrategy>();

    /// <summary>
    /// Returns the strategy registered for a cipher.
    /// </summary>
    /// <param name="algorithm">The cipher.</param>
    /// <returns>The strategy.</returns>
    internal static IEncryptionAlgorithmStrategy Encryption(EncryptionAlgorithm algorithm)
    {
        return Services
            .GetRequiredService<IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>>()
            .Resolve(algorithm);
    }

    /// <summary>
    /// Returns the production strategy registered for a key derivation function.
    /// </summary>
    /// <param name="algorithm">The key derivation function.</param>
    /// <returns>The strategy.</returns>
    internal static IKeyDerivationAlgorithmStrategy KeyDerivation(KeyDerivationAlgorithm algorithm)
    {
        return Services
            .GetRequiredService<IStrategyRegistry<KeyDerivationAlgorithm, IKeyDerivationAlgorithmStrategy>>()
            .Resolve(algorithm);
    }

    /// <summary>
    /// Expands an archive's key schedule for a cipher from a fixed master key, skipping the
    /// deliberately slow password-based derivation that the per-chunk benchmarks do not measure.
    /// </summary>
    /// <param name="algorithm">The cipher the encryption sub-keys are for.</param>
    /// <returns>The keys, owned and disposed of by the caller.</returns>
    internal static ArchiveKeys Keys(EncryptionAlgorithm algorithm)
    {
        return ArchiveKeys.FromMasterKey(
            DeterministicData.RandomBytes(EncryptionConstants.KeySize / 8, seed: 7),
            Encryption(algorithm),
            ChunkHash
        );
    }
}
