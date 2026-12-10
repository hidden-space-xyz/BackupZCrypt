using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Domain.Algorithms;

using NSubstitute;

namespace BackupZCrypt.UnitTests.Application.Algorithms;

/// <summary>
/// Tests for <see cref="AlgorithmCatalog"/>.
/// </summary>
public sealed class AlgorithmCatalogTests
{
    [Fact]
    internal void OffersExactlyTheAlgorithmsTheRegistriesHold()
    {
        var catalog = new AlgorithmCatalog(
            Registry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>(EncryptionAlgorithm.XChaCha20Poly1305),
            Registry<KeyDerivationAlgorithm, IKeyDerivationAlgorithmStrategy>(
                KeyDerivationAlgorithm.Scrypt,
                KeyDerivationAlgorithm.Argon2id
            )
        );

        Assert.Equal([EncryptionAlgorithm.XChaCha20Poly1305], catalog.EncryptionAlgorithms);
        Assert.Equal([KeyDerivationAlgorithm.Argon2id, KeyDerivationAlgorithm.Scrypt], catalog.KeyDerivationAlgorithms);
    }

    [Fact]
    internal void OffersEveryCompressionModeLedByAutomatic()
    {
        var catalog = new AlgorithmCatalog(
            Registry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>(EncryptionAlgorithm.Aegis256),
            Registry<KeyDerivationAlgorithm, IKeyDerivationAlgorithmStrategy>(KeyDerivationAlgorithm.Argon2id)
        );

        Assert.Equal([CompressionMode.Automatic, CompressionMode.None, CompressionMode.Full], catalog.CompressionModes);
        Assert.Equal(Enum.GetValues<CompressionMode>().Order(), catalog.CompressionModes.Order());
    }

    [Fact]
    internal void MissingRegistriesAreRejected()
    {
        var encryption = Registry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>(EncryptionAlgorithm.Aegis256);
        var keyDerivation = Registry<KeyDerivationAlgorithm, IKeyDerivationAlgorithmStrategy>(KeyDerivationAlgorithm.Argon2id);

        Assert.Equal(
            "encryptionStrategies",
            Assert.Throws<ArgumentNullException>(() => new AlgorithmCatalog(null!, keyDerivation)).ParamName
        );
        Assert.Equal(
            "keyDerivationStrategies",
            Assert.Throws<ArgumentNullException>(() => new AlgorithmCatalog(encryption, null!)).ParamName
        );
    }

    private static StrategyRegistry<TId, TStrategy> Registry<TId, TStrategy>(params TId[] ids)
        where TId : struct, Enum
        where TStrategy : class, IAlgorithmStrategy<TId>
    {
        return new StrategyRegistry<TId, TStrategy>(
            ids.Select(static id =>
            {
                var strategy = Substitute.For<TStrategy>();
                _ = strategy.Id.Returns(id);
                return strategy;
            })
        );
    }
}
