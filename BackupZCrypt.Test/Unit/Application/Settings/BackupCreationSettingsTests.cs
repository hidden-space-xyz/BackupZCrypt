using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.Settings;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Test.Common;

namespace BackupZCrypt.Test.Unit.Application.Settings;

/// <summary>
/// Unit tests for <see cref="BackupCreationSettings.RestrictedTo"/>, which keeps stored defaults from
/// preselecting an algorithm this build cannot write.
/// </summary>
public sealed class BackupCreationSettingsTests
{
    [Fact]
    internal void DefaultValue_PreselectsTheCipherRecommendedForThisComputerArgon2idAndSelectiveCompression()
    {
        Assert.Equal(
            new BackupCreationSettings(
                RecommendedEncryption.ForThisComputer,
                KeyDerivationAlgorithm.Argon2id,
                CompressionMode.Selective
            ),
            BackupCreationSettings.DefaultValue
        );
    }

    [Fact]
    internal void RestrictedTo_EveryChoiceOffered_KeepsTheStoredChoices()
    {
        BackupCreationSettings stored = new(
            EncryptionAlgorithm.XChaCha20Poly1305,
            KeyDerivationAlgorithm.Argon2id,
            CompressionMode.Full
        );

        Assert.Equal(stored, stored.RestrictedTo(AlgorithmCatalogs.Every()));
    }

    [Fact]
    internal void RestrictedTo_ChoicesNotOffered_FallBackToTheBuiltInDefaultsOneByOne()
    {
        BackupCreationSettings stored = new(
            EncryptionAlgorithm.XChaCha20Poly1305,
            (KeyDerivationAlgorithm)77,
            CompressionMode.Full
        );
        var catalog = AlgorithmCatalogs.Offering(
            [EncryptionAlgorithm.Aegis256, EncryptionAlgorithm.XChaCha20Poly1305],
            [KeyDerivationAlgorithm.Argon2id],
            [CompressionMode.None, CompressionMode.Selective]
        );

        var restricted = stored.RestrictedTo(catalog);

        Assert.Equal(
            new BackupCreationSettings(
                EncryptionAlgorithm.XChaCha20Poly1305,
                BackupCreationSettings.DefaultValue.KeyDerivationAlgorithm,
                BackupCreationSettings.DefaultValue.CompressionMode
            ),
            restricted
        );
    }

    [Fact]
    internal void RestrictedTo_UndefinedChoices_FallBackToTheBuiltInDefaults()
    {
        BackupCreationSettings stored = new((EncryptionAlgorithm)77, (KeyDerivationAlgorithm)77, (CompressionMode)77);

        Assert.Equal(BackupCreationSettings.DefaultValue, stored.RestrictedTo(AlgorithmCatalogs.Every()));
    }

    [Fact]
    internal void RestrictedTo_DefaultsNotOfferedEither_FallBackToTheFirstOfferedChoice()
    {
        var catalog = AlgorithmCatalogs.Offering(
            [EncryptionAlgorithm.XChaCha20Poly1305],
            [(KeyDerivationAlgorithm)77],
            [CompressionMode.Full]
        );

        var restricted = BackupCreationSettings.DefaultValue.RestrictedTo(catalog);

        Assert.Equal(
            new BackupCreationSettings(EncryptionAlgorithm.XChaCha20Poly1305, (KeyDerivationAlgorithm)77, CompressionMode.Full),
            restricted
        );
    }

    [Fact]
    internal void RestrictedTo_WithoutACatalog_IsRejected()
    {
        _ = Assert.Throws<ArgumentNullException>(() => BackupCreationSettings.DefaultValue.RestrictedTo(null!));
    }
}
