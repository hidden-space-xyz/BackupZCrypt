using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Domain.Algorithms;

using NSubstitute;

namespace BackupZCrypt.UnitTests.Application.Algorithms;

/// <summary>
/// Tests for <see cref="StrategyRegistry{TId, TStrategy}"/>.
/// </summary>
public sealed class StrategyRegistryTests
{
    [Fact]
    internal void IdsAreListedInIdentifierOrderWhateverTheRegistrationOrder()
    {
        var registry = new StrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>(
            [Strategy(EncryptionAlgorithm.XChaCha20Poly1305), Strategy(EncryptionAlgorithm.Aegis256)]
        );

        Assert.Equal([EncryptionAlgorithm.Aegis256, EncryptionAlgorithm.XChaCha20Poly1305], registry.Ids);
    }

    [Fact]
    internal void IdsCannotBeChangedThroughTheList()
    {
        var registry = new StrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>(
            [Strategy(EncryptionAlgorithm.Aegis256)]
        );

        var list = Assert.IsType<IList<EncryptionAlgorithm>>(registry.Ids, exactMatch: false);

        _ = Assert.Throws<NotSupportedException>(() => list[0] = EncryptionAlgorithm.XChaCha20Poly1305);
        Assert.Equal([EncryptionAlgorithm.Aegis256], registry.Ids);
    }

    [Fact]
    internal void ResolveReturnsTheRegisteredInstanceForEachId()
    {
        var aegis = Strategy(EncryptionAlgorithm.Aegis256);
        var chacha = Strategy(EncryptionAlgorithm.XChaCha20Poly1305);
        var registry = new StrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>([aegis, chacha]);

        Assert.Same(aegis, registry.Resolve(EncryptionAlgorithm.Aegis256));
        Assert.Same(chacha, registry.Resolve(EncryptionAlgorithm.XChaCha20Poly1305));
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305)]
    [InlineData((EncryptionAlgorithm)99)]
    internal void ResolvingAnIdWithNoStrategyThrowsInsteadOfFallingBack(EncryptionAlgorithm id)
    {
        var registry = new StrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>(
            [Strategy(EncryptionAlgorithm.Aegis256)]
        );

        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => registry.Resolve(id));

        Assert.Equal("id", exception.ParamName);
        Assert.Equal(id, exception.ActualValue);
    }

    [Fact]
    internal void TwoStrategiesForTheSameIdAreRejected()
    {
        _ = Assert.Throws<ArgumentException>(
            () => new StrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>(
                [Strategy(EncryptionAlgorithm.Aegis256), Strategy(EncryptionAlgorithm.Aegis256)]
            )
        );
    }

    [Fact]
    internal void AnEmptyFamilyIsRejectedWhenTheRegistryIsBuilt()
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => new StrategyRegistry<KeyDerivationAlgorithm, IKeyDerivationAlgorithmStrategy>([])
        );

        Assert.Contains(nameof(IKeyDerivationAlgorithmStrategy), exception.Message, StringComparison.Ordinal);
    }

    private static IEncryptionAlgorithmStrategy Strategy(EncryptionAlgorithm id)
    {
        var strategy = Substitute.For<IEncryptionAlgorithmStrategy>();
        _ = strategy.Id.Returns(id);
        return strategy;
    }
}
