using BackupZCrypt.Desktop.Models;
using BackupZCrypt.Desktop.Resources;
using BackupZCrypt.Desktop.ViewModels;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.UnitTests.Desktop.Support;

namespace BackupZCrypt.UnitTests.Desktop.ViewModels;

/// <summary>
/// Tests for <see cref="AboutViewModel"/>.
/// </summary>
public sealed class AboutViewModelTests
{
    [Fact]
    internal void DescribesTheAlgorithmsTheCatalogOffersInCatalogOrder()
    {
        var catalog = new TestAlgorithmCatalog(
            [EncryptionAlgorithm.XChaCha20Poly1305],
            [KeyDerivationAlgorithm.Scrypt, KeyDerivationAlgorithm.Argon2id],
            [CompressionMode.Full, CompressionMode.Automatic, CompressionMode.None]
        );

        var page = new AboutViewModel(catalog);

        AlgorithmInfo[] encryption =
        [
            new(Strings.XChaCha20Poly1305DisplayName, Strings.XChaCha20Poly1305Summary, Strings.XChaCha20Poly1305Description),
        ];
        AlgorithmInfo[] compression =
        [
            new(Strings.FullCompressionName, Strings.FullCompressionSummary, Strings.FullCompressionDescription),
            new(Strings.AutomaticCompressionName, Strings.AutomaticCompressionSummary, Strings.AutomaticCompressionDescription),
            new(Strings.NoneCompressionName, Strings.NoneCompressionSummary, Strings.NoneCompressionDescription),
        ];
        Assert.Equal(encryption, page.EncryptionAlgorithms);
        Assert.Equal(compression, page.CompressionAlgorithms);
        Assert.All(
            page.EncryptionAlgorithms.Concat(page.KeyDerivationAlgorithms).Concat(page.CompressionAlgorithms),
            static info => Assert.Equal(info.Name, info.ToString())
        );
    }

    [Fact]
    internal void DescribesHkdfAfterThePasswordBasedKeyDerivations()
    {
        var catalog = new TestAlgorithmCatalog(
            [EncryptionAlgorithm.Aegis256],
            [KeyDerivationAlgorithm.Scrypt, KeyDerivationAlgorithm.Argon2id],
            [CompressionMode.None]
        );

        var page = new AboutViewModel(catalog);

        AlgorithmInfo[] expected =
        [
            new(Strings.ScryptDisplayName, Strings.ScryptSummary, Strings.ScryptDescription),
            new(Strings.Argon2idDisplayName, Strings.Argon2idSummary, Strings.Argon2idDescription),
            new("HKDF-SHA256", Strings.HkdfSha256Summary, Strings.HkdfSha256Description),
        ];
        Assert.Equal(expected, page.KeyDerivationAlgorithms);
    }

    [Theory]
    [InlineData("", "Version ")]
    [InlineData("es-ES", "Versión ")]
    internal void CaptionsTheVersionOfTheApplication(string cultureName, string caption)
    {
        using var culture = CultureScope.Use(cultureName);
        var version = typeof(AboutViewModel).Assembly.GetName().Version!.ToString(3);

        var page = new AboutViewModel(TestAlgorithmCatalog.Complete);

        Assert.Equal(caption + version, page.VersionText);
    }

    [Fact]
    internal void RejectsAMissingCatalog()
    {
        var exception = Assert.Throws<ArgumentNullException>(static () => new AboutViewModel(null!));

        Assert.Equal("algorithmCatalog", exception.ParamName);
    }
}
