using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Engine;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Application.Manifest;
using BackupZCrypt.Application.Passwords;
using BackupZCrypt.Application.Settings;
using BackupZCrypt.Composition;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Infrastructure.Algorithms.Chunking;
using BackupZCrypt.Infrastructure.Algorithms.Compression;
using BackupZCrypt.Infrastructure.Algorithms.Encryption;
using BackupZCrypt.Infrastructure.Algorithms.Hashing;
using BackupZCrypt.Infrastructure.Algorithms.KeyDerivation;
using BackupZCrypt.Infrastructure.FileSystem;
using BackupZCrypt.Infrastructure.Passwords;
using BackupZCrypt.Infrastructure.Settings;

using Microsoft.Extensions.DependencyInjection;

namespace BackupZCrypt.UnitTests.Composition;

/// <summary>
/// Tests the composition root: that every contract is registered once, as a singleton, against the
/// implementation meant for it, that every strategy family holds exactly one strategy per algorithm,
/// and that the whole graph builds and resolves.
/// </summary>
public sealed class DependencyInjectionTests
{
    /// <summary>
    /// Gets every contract that has a single implementation, with that implementation.
    /// </summary>
    public static TheoryData<Type, Type> SingleImplementations { get; } = new()
    {
        { typeof(ICompressionStrategy), typeof(ZstdCompressionStrategy) },
        { typeof(IChunkHashStrategy), typeof(Blake2bChunkHashStrategy) },
        { typeof(IChunkingStrategy), typeof(FastCdcChunkingStrategy) },
        { typeof(IFileOperationsService), typeof(FileOperationsService) },
        { typeof(IDirectoryScanService), typeof(DirectoryScanService) },
        { typeof(IFileMetadataService), typeof(FileMetadataService) },
        { typeof(IFileLockService), typeof(FileLockService) },
        { typeof(ISystemStorageService), typeof(SystemStorageService) },
        { typeof(ISettingsService), typeof(SettingsService) },
        { typeof(IPasswordStrengthEstimator), typeof(PassiumPasswordStrengthEstimator) },
        { typeof(IPasswordBreachChecker), typeof(PassiumPasswordBreachChecker) },
        { typeof(IPasswordGenerator), typeof(PassiumPasswordGenerator) },
        { typeof(ArchiveCipherFactory), typeof(ArchiveCipherFactory) },
        { typeof(ChunkStore), typeof(ChunkStore) },
        { typeof(BackupOpener), typeof(BackupOpener) },
        { typeof(BackupWriter), typeof(BackupWriter) },
        { typeof(BackupRestorer), typeof(BackupRestorer) },
        { typeof(BackupPreviewer), typeof(BackupPreviewer) },
        { typeof(IChunkedBackupService), typeof(ChunkedBackupService) },
        { typeof(IBackupRequestValidator), typeof(BackupRequestValidator) },
        { typeof(IManifestService), typeof(ManifestService) },
        { typeof(IPasswordService), typeof(PasswordService) },
        { typeof(IAlgorithmCatalog), typeof(AlgorithmCatalog) },
        { typeof(ISettingsStore), typeof(SettingsStore) },
        { typeof(IBackupOperations), typeof(BackupOperations) },
    };

    [Fact]
    internal void AddBackupZCryptServices_RegistersEachImplementationOnceAsASingleton()
    {
        var services = new ServiceCollection();

        var returned = services.AddBackupZCryptServices();

        string[] expected =
        [
            .. SingleImplementations.Select(static row => Describe(row.Data.Item1, row.Data.Item2)),
            Describe(typeof(IStrategyRegistry<,>), typeof(StrategyRegistry<,>)),
            Describe(typeof(IEncryptionAlgorithmStrategy), typeof(Aegis256EncryptionStrategy)),
            Describe(typeof(IEncryptionAlgorithmStrategy), typeof(XChaCha20Poly1305EncryptionStrategy)),
            Describe(typeof(IKeyDerivationAlgorithmStrategy), typeof(Argon2IdKeyDerivationStrategy)),
            Describe(typeof(IKeyDerivationAlgorithmStrategy), typeof(ScryptKeyDerivationStrategy)),
        ];
        Assert.Same(services, returned);
        Assert.Equal(
            expected.Order(StringComparer.Ordinal),
            services.Select(static d => Describe(d.ServiceType, d.ImplementationType!)).Order(StringComparer.Ordinal)
        );
        Assert.All(services, static descriptor => Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime));
    }

    [Theory]
    [MemberData(nameof(SingleImplementations))]
    internal void Provider_ResolvesEachContractToItsImplementationAsOneSharedInstance(Type contract, Type implementation)
    {
        using var provider = BuildProvider();

        var first = provider.GetRequiredService(contract);

        Assert.IsType(implementation, first);
        Assert.Same(first, provider.GetRequiredService(contract));
    }

    [Fact]
    internal void EncryptionFamily_HoldsExactlyOneStrategyPerCipherAndTheRegistryResolvesEach()
    {
        using var provider = BuildProvider();
        var strategies = provider.GetServices<IEncryptionAlgorithmStrategy>().ToArray();
        var registry = provider.GetRequiredService<IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>>();

        Assert.Equal(Enum.GetValues<EncryptionAlgorithm>(), strategies.Select(static s => s.Id).Order());
        Assert.Equal(Enum.GetValues<EncryptionAlgorithm>(), registry.Ids);
        Assert.IsType<Aegis256EncryptionStrategy>(registry.Resolve(EncryptionAlgorithm.Aegis256));
        Assert.IsType<XChaCha20Poly1305EncryptionStrategy>(registry.Resolve(EncryptionAlgorithm.XChaCha20Poly1305));
        Assert.All(strategies, strategy => Assert.Same(strategy, registry.Resolve(strategy.Id)));
        Assert.Equal(Enum.GetValues<EncryptionAlgorithm>(), provider.GetRequiredService<IAlgorithmCatalog>().EncryptionAlgorithms);
    }

    [Fact]
    internal void KeyDerivationFamily_HoldsExactlyOneStrategyPerFunctionAndTheRegistryResolvesEach()
    {
        using var provider = BuildProvider();
        var strategies = provider.GetServices<IKeyDerivationAlgorithmStrategy>().ToArray();
        var registry = provider.GetRequiredService<IStrategyRegistry<KeyDerivationAlgorithm, IKeyDerivationAlgorithmStrategy>>();

        Assert.Equal(Enum.GetValues<KeyDerivationAlgorithm>(), strategies.Select(static s => s.Id).Order());
        Assert.Equal(Enum.GetValues<KeyDerivationAlgorithm>(), registry.Ids);
        Assert.IsType<Argon2IdKeyDerivationStrategy>(registry.Resolve(KeyDerivationAlgorithm.Argon2id));
        Assert.IsType<ScryptKeyDerivationStrategy>(registry.Resolve(KeyDerivationAlgorithm.Scrypt));
        Assert.All(strategies, strategy => Assert.Same(strategy, registry.Resolve(strategy.Id)));
        Assert.Equal(Enum.GetValues<KeyDerivationAlgorithm>(), provider.GetRequiredService<IAlgorithmCatalog>().KeyDerivationAlgorithms);
    }

    [Fact]
    internal void Provider_SharesOneRegistryPerStrategyFamily()
    {
        using var provider = BuildProvider();

        Assert.Same(
            provider.GetRequiredService<IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>>(),
            provider.GetRequiredService<IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>>()
        );
        Assert.Same(
            provider.GetRequiredService<IStrategyRegistry<KeyDerivationAlgorithm, IKeyDerivationAlgorithmStrategy>>(),
            provider.GetRequiredService<IStrategyRegistry<KeyDerivationAlgorithm, IKeyDerivationAlgorithmStrategy>>()
        );
    }

    private static ServiceProvider BuildProvider()
    {
        return new ServiceCollection()
            .AddBackupZCryptServices()
            .BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    private static string Describe(Type contract, Type implementation)
    {
        return contract.FullName + " -> " + implementation.FullName;
    }
}
