using BackupZCrypt.Desktop.Presentation;
using BackupZCrypt.Desktop.Resources;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.UnitTests.Desktop.Support;

namespace BackupZCrypt.UnitTests.Desktop.Presentation;

/// <summary>
/// Tests for <see cref="AlgorithmMetadataProvider"/>.
/// </summary>
public sealed class AlgorithmMetadataProviderTests
{
    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256, "AEGIS-256", nameof(Strings.Aegis256Summary), nameof(Strings.Aegis256Description))]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, "XChaCha20-Poly1305", nameof(Strings.XChaCha20Poly1305Summary), nameof(Strings.XChaCha20Poly1305Description))]
    internal void DescribesEachEncryptionAlgorithmWithItsOwnTexts(
        EncryptionAlgorithm id,
        string name,
        string summaryKey,
        string descriptionKey
    )
    {
        Assert.Equal(name, AlgorithmMetadataProvider.GetName(id));
        Assert.Equal(Strings.GetByKey(summaryKey), AlgorithmMetadataProvider.GetSummary(id));
        Assert.Equal(Strings.GetByKey(descriptionKey), AlgorithmMetadataProvider.GetDescription(id));
    }

    [Theory]
    [InlineData(KeyDerivationAlgorithm.Argon2id, "Argon2id", nameof(Strings.Argon2idSummary), nameof(Strings.Argon2idDescription))]
    [InlineData(KeyDerivationAlgorithm.Scrypt, "Scrypt", nameof(Strings.ScryptSummary), nameof(Strings.ScryptDescription))]
    internal void DescribesEachKeyDerivationAlgorithmWithItsOwnTexts(
        KeyDerivationAlgorithm id,
        string name,
        string summaryKey,
        string descriptionKey
    )
    {
        Assert.Equal(name, AlgorithmMetadataProvider.GetName(id));
        Assert.Equal(Strings.GetByKey(summaryKey), AlgorithmMetadataProvider.GetSummary(id));
        Assert.Equal(Strings.GetByKey(descriptionKey), AlgorithmMetadataProvider.GetDescription(id));
    }

    [Theory]
    [InlineData(CompressionMode.Automatic, "Automatic", nameof(Strings.AutomaticCompressionSummary), nameof(Strings.AutomaticCompressionDescription))]
    [InlineData(CompressionMode.None, "None", nameof(Strings.NoneCompressionSummary), nameof(Strings.NoneCompressionDescription))]
    [InlineData(CompressionMode.Full, "Full", nameof(Strings.FullCompressionSummary), nameof(Strings.FullCompressionDescription))]
    internal void DescribesEachCompressionModeWithItsOwnTexts(
        CompressionMode id,
        string name,
        string summaryKey,
        string descriptionKey
    )
    {
        Assert.Equal(name, AlgorithmMetadataProvider.GetName(id));
        Assert.Equal(Strings.GetByKey(summaryKey), AlgorithmMetadataProvider.GetSummary(id));
        Assert.Equal(Strings.GetByKey(descriptionKey), AlgorithmMetadataProvider.GetDescription(id));
    }

    [Fact]
    internal void LeavesAnUnknownCipherOrKeyDerivationUndescribed()
    {
        const EncryptionAlgorithm UnknownCipher = (EncryptionAlgorithm)99;
        const KeyDerivationAlgorithm UnknownKeyDerivation = (KeyDerivationAlgorithm)99;

        Assert.Equal(string.Empty, AlgorithmMetadataProvider.GetName(UnknownCipher));
        Assert.Equal(string.Empty, AlgorithmMetadataProvider.GetSummary(UnknownCipher));
        Assert.Equal(string.Empty, AlgorithmMetadataProvider.GetDescription(UnknownCipher));
        Assert.Equal(string.Empty, AlgorithmMetadataProvider.GetName(UnknownKeyDerivation));
        Assert.Equal(string.Empty, AlgorithmMetadataProvider.GetSummary(UnknownKeyDerivation));
        Assert.Equal(string.Empty, AlgorithmMetadataProvider.GetDescription(UnknownKeyDerivation));
    }

    [Fact]
    internal void DescribesAnUnknownCompressionModeAsNoCompression()
    {
        const CompressionMode Unknown = (CompressionMode)99;

        Assert.Equal(Strings.NoneCompressionName, AlgorithmMetadataProvider.GetName(Unknown));
        Assert.Equal(Strings.NoneCompressionSummary, AlgorithmMetadataProvider.GetSummary(Unknown));
        Assert.Equal(Strings.NoneCompressionDescription, AlgorithmMetadataProvider.GetDescription(Unknown));
    }

    [Theory]
    [MemberData(nameof(DesktopResources.CultureNames), MemberType = typeof(DesktopResources))]
    internal void GivesEveryAlgorithmADistinctNameSummaryAndDescriptionInEachLanguage(string cultureName)
    {
        using var culture = CultureScope.Use(cultureName);

        string[][] texts =
        [
            .. Enum.GetValues<EncryptionAlgorithm>().Select(static id => new[]
            {
                AlgorithmMetadataProvider.GetName(id),
                AlgorithmMetadataProvider.GetSummary(id),
                AlgorithmMetadataProvider.GetDescription(id),
            }),
            .. Enum.GetValues<KeyDerivationAlgorithm>().Select(static id => new[]
            {
                AlgorithmMetadataProvider.GetName(id),
                AlgorithmMetadataProvider.GetSummary(id),
                AlgorithmMetadataProvider.GetDescription(id),
            }),
            .. Enum.GetValues<CompressionMode>().Select(static id => new[]
            {
                AlgorithmMetadataProvider.GetName(id),
                AlgorithmMetadataProvider.GetSummary(id),
                AlgorithmMetadataProvider.GetDescription(id),
            }),
        ];

        Assert.All(texts, static entry => Assert.All(entry, static text => Assert.False(string.IsNullOrWhiteSpace(text))));
        Assert.Distinct(texts.Select(static entry => entry[0]));
        Assert.Distinct(texts.Select(static entry => entry[1]));
        Assert.Distinct(texts.Select(static entry => entry[2]));
    }
}
