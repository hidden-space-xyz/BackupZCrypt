using System.Collections.ObjectModel;

using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Test.Common;

using Microsoft.Extensions.DependencyInjection;

using NSubstitute;

namespace BackupZCrypt.Test.Unit.Application.Algorithms;

/// <summary>
/// Unit tests for <see cref="AlgorithmCatalog"/>, the list of algorithms a front end offers for a new
/// archive.
/// </summary>
/// <remarks>
/// A front end shows these lists as they come, so the catalog must offer exactly what the engine's
/// registries resolve, and every compression mode, which the one registered compressor serves.
/// </remarks>
public sealed class AlgorithmCatalogTests
{
    [Fact]
    internal void RegisteredCatalog_OffersEveryAlgorithmInIdentifierOrderAndEveryCompressionModeOnce()
    {
        using var provider = TestHost.CreateProvider();

        var catalog = provider.GetRequiredService<IAlgorithmCatalog>();

        Assert.Multiple(
            () => Assert.Equal(Enum.GetValues<EncryptionAlgorithm>(), catalog.EncryptionAlgorithms),
            () => Assert.Equal(Enum.GetValues<KeyDerivationAlgorithm>(), catalog.KeyDerivationAlgorithms),
            () => Assert.Equal(Enum.GetValues<CompressionMode>(), catalog.CompressionModes.Order())
        );
    }

    [Fact]
    internal void Catalog_OffersWhatTheRegistriesHoldAndTheCompressionModesAutomaticNoneAndFullInThatOrder()
    {
        AlgorithmCatalog catalog = new(
            Registry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>(EncryptionAlgorithm.XChaCha20Poly1305),
            Registry<KeyDerivationAlgorithm, IKeyDerivationAlgorithmStrategy>(KeyDerivationAlgorithm.Argon2id)
        );

        Assert.Multiple(
            () => Assert.Equal([EncryptionAlgorithm.XChaCha20Poly1305], catalog.EncryptionAlgorithms),
            () => Assert.Equal([KeyDerivationAlgorithm.Argon2id], catalog.KeyDerivationAlgorithms),
            () =>
                Assert.Equal(
                    [CompressionMode.Selective, CompressionMode.None, CompressionMode.Full],
                    catalog.CompressionModes
                )
        );
    }

    [Fact]
    internal void Lists_CannotBeChangedThroughTheSharedInstance()
    {
        using var provider = TestHost.CreateProvider();

        var catalog = provider.GetRequiredService<IAlgorithmCatalog>();

        Assert.Multiple(
            () => Assert.IsType<ReadOnlyCollection<EncryptionAlgorithm>>(catalog.EncryptionAlgorithms),
            () => Assert.IsType<ReadOnlyCollection<KeyDerivationAlgorithm>>(catalog.KeyDerivationAlgorithms),
            () => Assert.IsType<ReadOnlyCollection<CompressionMode>>(catalog.CompressionModes)
        );
    }

    [Fact]
    internal void MissingRegistry_IsRejected()
    {
        Assert.Multiple(
            () => Assert.Throws<ArgumentNullException>(
                () =>
                    new AlgorithmCatalog(
                        null!,
                        Registry<KeyDerivationAlgorithm, IKeyDerivationAlgorithmStrategy>(KeyDerivationAlgorithm.Argon2id)
                    )
            ),
            () => Assert.Throws<ArgumentNullException>(
                () =>
                    new AlgorithmCatalog(
                        Registry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>(EncryptionAlgorithm.Aegis256),
                        null!
                    )
            )
        );
    }

    /// <summary>
    /// Creates a registry that reports the given identifiers as registered.
    /// </summary>
    /// <typeparam name="TId">The enum naming the family's implementations.</typeparam>
    /// <typeparam name="TStrategy">The strategy family.</typeparam>
    /// <param name="ids">The identifiers reported, in the order the registry would list them.</param>
    /// <returns>The substituted registry.</returns>
    private static IStrategyRegistry<TId, TStrategy> Registry<TId, TStrategy>(params TId[] ids)
        where TId : struct, Enum
        where TStrategy : IAlgorithmStrategy<TId>
    {
        var registry = Substitute.For<IStrategyRegistry<TId, TStrategy>>();
        _ = registry.Ids.Returns(Array.AsReadOnly(ids));

        return registry;
    }
}
