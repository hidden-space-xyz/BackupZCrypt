using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.Settings;
using BackupZCrypt.Domain.Algorithms;

using NSubstitute;

namespace BackupZCrypt.UnitTests.Application.Settings;

/// <summary>
/// Tests for <see cref="BackupCreationSettings"/>.
/// </summary>
public sealed class BackupCreationSettingsTests
{
    [Fact]
    internal void TheDefaultsAreTheRecommendedChoicesWithTheBreachCheckOn()
    {
        var defaults = BackupCreationSettings.DefaultValue;

        Assert.Equal(
            new BackupCreationSettings(
                RecommendedEncryption.ForThisComputer,
                KeyDerivationAlgorithm.Argon2id,
                CompressionMode.Automatic,
                CheckPasswordBreach: true
            ),
            defaults
        );
        Assert.Equal(defaults, new BackupCreationSettings());
        Assert.Equal("backup-creation-settings.json", BackupCreationSettings.FileName);
    }

    [Fact]
    internal void ChoicesTheCatalogOffersAreKept()
    {
        var settings = new BackupCreationSettings(
            EncryptionAlgorithm.XChaCha20Poly1305,
            KeyDerivationAlgorithm.Scrypt,
            CompressionMode.None,
            CheckPasswordBreach: false
        );

        Assert.Equal(settings, settings.RestrictedTo(Catalog()));
    }

    [Fact]
    internal void AChoiceTheCatalogDoesNotOfferFallsBackToTheDefault()
    {
        var settings = new BackupCreationSettings((EncryptionAlgorithm)40, (KeyDerivationAlgorithm)41, (CompressionMode)42, false);

        var restricted = settings.RestrictedTo(Catalog());

        Assert.Equal(
            BackupCreationSettings.DefaultValue with { CheckPasswordBreach = false },
            restricted
        );
    }

    [Fact]
    internal void WhenNeitherTheChoiceNorTheDefaultIsOfferedTheFirstOfferedIsUsed()
    {
        var catalog = Catalog(
            [EncryptionAlgorithm.Aegis256 == RecommendedEncryption.ForThisComputer ? EncryptionAlgorithm.XChaCha20Poly1305 : EncryptionAlgorithm.Aegis256],
            [KeyDerivationAlgorithm.Scrypt],
            [CompressionMode.Full, CompressionMode.None]
        );
        var settings = new BackupCreationSettings((EncryptionAlgorithm)40, (KeyDerivationAlgorithm)41, (CompressionMode)42, true);

        var restricted = settings.RestrictedTo(catalog);

        Assert.Equal(catalog.EncryptionAlgorithms[0], restricted.EncryptionAlgorithm);
        Assert.Equal(KeyDerivationAlgorithm.Scrypt, restricted.KeyDerivationAlgorithm);
        Assert.Equal(CompressionMode.Full, restricted.CompressionMode);
        Assert.True(restricted.CheckPasswordBreach);
    }

    [Fact]
    internal void AMissingCatalogIsRejected()
    {
        _ = Assert.Throws<ArgumentNullException>(() => BackupCreationSettings.DefaultValue.RestrictedTo(null!));
    }

    private static IAlgorithmCatalog Catalog(
        IReadOnlyList<EncryptionAlgorithm>? encryption = null,
        IReadOnlyList<KeyDerivationAlgorithm>? keyDerivation = null,
        IReadOnlyList<CompressionMode>? compression = null
    )
    {
        var catalog = Substitute.For<IAlgorithmCatalog>();
        _ = catalog.EncryptionAlgorithms.Returns(encryption ?? Enum.GetValues<EncryptionAlgorithm>());
        _ = catalog.KeyDerivationAlgorithms.Returns(keyDerivation ?? Enum.GetValues<KeyDerivationAlgorithm>());
        _ = catalog.CompressionModes.Returns(compression ?? Enum.GetValues<CompressionMode>());
        return catalog;
    }
}
