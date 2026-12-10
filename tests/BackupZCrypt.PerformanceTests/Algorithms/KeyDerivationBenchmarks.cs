using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.PerformanceTests.Configuration;
using BackupZCrypt.PerformanceTests.Support;
using BackupZCrypt.TestUtilities.Data;

using BenchmarkDotNet.Attributes;

namespace BackupZCrypt.PerformanceTests.Algorithms;

/// <summary>
/// Measures deriving an archive's master key from its password with each key derivation function at
/// the cost new archives record, which is the wait before every create, update, restore, and verify
/// starts its real work.
/// </summary>
/// <remarks>
/// The functions are slow and memory-hard by design, filling 256 MiB each, so the class runs one
/// warm-up and five measured derivations instead of BenchmarkDotNet's adaptive count, which would
/// dwarf every other category. A change worth noticing here is large, which five samples show well;
/// a speed-up deserves as much scrutiny as a slowdown, since the cost is what an attacker pays per
/// guess.
/// </remarks>
[MemoryDiagnoser]
[BenchmarkCategory(BenchmarkCategories.KeyDerivation)]
[InvocationCount(1)]
[WarmupCount(1)]
[IterationCount(5)]
public class KeyDerivationBenchmarks
{
    /// <summary>
    /// The buffer the master key is derived into.
    /// </summary>
    private readonly byte[] masterKey = new byte[EncryptionConstants.KeySize / 8];

    /// <summary>
    /// The master salt the key is derived with.
    /// </summary>
    private readonly byte[] salt = DeterministicData.RandomBytes(EncryptionConstants.SaltSize, seed: 6);

    /// <summary>
    /// The production strategy for <see cref="Algorithm"/>.
    /// </summary>
    private IKeyDerivationAlgorithmStrategy strategy = null!;

    /// <summary>
    /// The cost parameters new archives record for <see cref="Algorithm"/>.
    /// </summary>
    private KeyDerivationParameters parameters;

    /// <summary>
    /// Gets or sets the key derivation function.
    /// </summary>
    [ParamsAllValues]
    public KeyDerivationAlgorithm Algorithm { get; set; }

    /// <summary>
    /// Resolves the production strategy and the default cost of the function.
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        this.strategy = ProductionAlgorithms.KeyDerivation(this.Algorithm);
        this.parameters = KeyDerivationPolicy.GetDefault(this.Algorithm);
    }

    /// <summary>
    /// Derives the master key from a strong password.
    /// </summary>
    /// <returns>The master key.</returns>
    [Benchmark]
    public byte[] DeriveMasterKey()
    {
        this.strategy.DeriveKey(TestPasswords.Strong, this.salt, this.parameters, this.masterKey);
        return this.masterKey;
    }
}
