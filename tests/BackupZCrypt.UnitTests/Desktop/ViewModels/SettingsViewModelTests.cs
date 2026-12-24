using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Settings;
using BackupZCrypt.Desktop.Models;
using BackupZCrypt.Desktop.Resources;
using BackupZCrypt.Desktop.ViewModels;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.UnitTests.Desktop.Support;

using NSubstitute;

namespace BackupZCrypt.UnitTests.Desktop.ViewModels;

/// <summary>
/// Tests for <see cref="SettingsViewModel"/>.
/// </summary>
public sealed class SettingsViewModelTests
{
    private static readonly BackupCreationSettings FirstOptions = new(
        EncryptionAlgorithm.Aegis256,
        KeyDerivationAlgorithm.Argon2id,
        CompressionMode.Automatic,
        CheckPasswordBreach: true
    );

    private readonly PageHarness harness = new();

    [Fact]
    internal void OffersTheCatalogAlgorithmsAndTheShippedLanguages()
    {
        this.harness.Catalog = new TestAlgorithmCatalog(
            [EncryptionAlgorithm.XChaCha20Poly1305, EncryptionAlgorithm.Aegis256],
            [KeyDerivationAlgorithm.Scrypt],
            [CompressionMode.Full, CompressionMode.None]
        );

        var page = this.harness.SettingsPage();

        EncryptionOption[] encryption =
        [
            new(EncryptionAlgorithm.XChaCha20Poly1305, Strings.XChaCha20Poly1305DisplayName, Strings.XChaCha20Poly1305Summary),
            new(EncryptionAlgorithm.Aegis256, Strings.Aegis256DisplayName, Strings.Aegis256Summary),
        ];
        KeyDerivationOption[] keyDerivation = [new(KeyDerivationAlgorithm.Scrypt, Strings.ScryptDisplayName, Strings.ScryptSummary)];
        CompressionOption[] compression =
        [
            new(CompressionMode.Full, Strings.FullCompressionName, Strings.FullCompressionSummary),
            new(CompressionMode.None, Strings.NoneCompressionName, Strings.NoneCompressionSummary),
        ];
        LanguageOption[] languages = [new(null, Strings.LanguageSystemDefault), new("en", "English"), new("es", "Español")];
        Assert.Equal(encryption, page.EncryptionOptions);
        Assert.Equal(keyDerivation, page.KeyDerivationOptions);
        Assert.Equal(compression, page.CompressionOptions);
        Assert.Equal(languages, page.LanguageOptions);
        Assert.Equal(this.harness.Settings.GetFilePath<BackupCreationSettings>(), page.SettingsFilePath);
    }

    [Fact]
    internal void AnnouncesEveryOptionByItsDisplayName()
    {
        var page = this.harness.SettingsPage();

        Assert.All(page.EncryptionOptions, static option => Assert.Equal(option.Name, option.ToString()));
        Assert.All(page.KeyDerivationOptions, static option => Assert.Equal(option.Name, option.ToString()));
        Assert.All(page.CompressionOptions, static option => Assert.Equal(option.Name, option.ToString()));
        Assert.All(page.LanguageOptions, static option => Assert.Equal(option.Name, option.ToString()));
    }

    [Fact]
    internal void StartsOnTheFirstOptionsWithoutReportingThemAsUnsaved()
    {
        var page = this.harness.SettingsPage();

        Assert.Same(page.EncryptionOptions[0], page.SelectedEncryption);
        Assert.Same(page.KeyDerivationOptions[0], page.SelectedKeyDerivation);
        Assert.Same(page.CompressionOptions[0], page.SelectedCompression);
        Assert.True(page.CheckPasswordBreach);
        Assert.Same(page.LanguageOptions[0], page.SelectedLanguage);
        Assert.False(page.HasUnsavedChanges);
        Assert.False(page.ShowUnsavedNote);
        Assert.False(page.ShowSavedNotice);
        Assert.False(page.ShowSaveError);
        Assert.False(page.ShowRestartNote);
    }

    [Fact]
    internal async Task ShowsTheSavedSettingsWhenThePageIsShown()
    {
        this.harness.Settings.Seed(
            new BackupCreationSettings(EncryptionAlgorithm.XChaCha20Poly1305, KeyDerivationAlgorithm.Scrypt, CompressionMode.Full, CheckPasswordBreach: false)
        );
        this.harness.Settings.Seed(new LanguageSettings("es"));
        var page = this.harness.SettingsPage();

        await page.OnNavigatedToAsync();

        Assert.Equal(EncryptionAlgorithm.XChaCha20Poly1305, page.SelectedEncryption.Id);
        Assert.Equal(KeyDerivationAlgorithm.Scrypt, page.SelectedKeyDerivation.Id);
        Assert.Equal(CompressionMode.Full, page.SelectedCompression.Id);
        Assert.False(page.CheckPasswordBreach);
        Assert.Equal("es", page.SelectedLanguage.Code);
        Assert.False(page.HasUnsavedChanges);
        Assert.False(page.ShowUnsavedNote);
        Assert.False(page.ShowRestartNote);
    }

    [Fact]
    internal async Task ShowsTheBuiltInDefaultsWhenNothingWasSaved()
    {
        var defaults = BackupCreationSettings.DefaultValue;
        var page = this.harness.SettingsPage();

        await page.OnNavigatedToAsync();

        Assert.Equal(defaults.EncryptionAlgorithm, page.SelectedEncryption.Id);
        Assert.Equal(defaults.KeyDerivationAlgorithm, page.SelectedKeyDerivation.Id);
        Assert.Equal(defaults.CompressionMode, page.SelectedCompression.Id);
        Assert.Equal(defaults.CheckPasswordBreach, page.CheckPasswordBreach);
        Assert.Null(page.SelectedLanguage.Code);
        Assert.False(page.HasUnsavedChanges);
    }

    [Theory]
    [InlineData("ES", "es")]
    [InlineData("En", "en")]
    [InlineData("fr", null)]
    [InlineData(null, null)]
    internal async Task MatchesTheSavedLanguageRegardlessOfCaseAndFallsBackToTheSystemLanguage(string? saved, string? selected)
    {
        this.harness.Settings.Seed(new LanguageSettings(saved));
        var page = this.harness.SettingsPage();

        await page.OnNavigatedToAsync();

        Assert.Equal(selected, page.SelectedLanguage.Code);
        Assert.False(page.HasUnsavedChanges);
    }

    [Fact]
    internal async Task ReplacesASavedAlgorithmThisBuildDoesNotOffer()
    {
        this.harness.Catalog = new TestAlgorithmCatalog(
            [EncryptionAlgorithm.XChaCha20Poly1305],
            [KeyDerivationAlgorithm.Argon2id],
            [CompressionMode.Automatic, CompressionMode.None]
        );
        this.harness.Settings.Seed(
            new BackupCreationSettings(EncryptionAlgorithm.Aegis256, KeyDerivationAlgorithm.Scrypt, CompressionMode.Full, CheckPasswordBreach: false)
        );
        var page = this.harness.SettingsPage();

        await page.OnNavigatedToAsync();

        Assert.Equal(EncryptionAlgorithm.XChaCha20Poly1305, page.SelectedEncryption.Id);
        Assert.Equal(KeyDerivationAlgorithm.Argon2id, page.SelectedKeyDerivation.Id);
        Assert.Equal(CompressionMode.Automatic, page.SelectedCompression.Id);
        Assert.False(page.CheckPasswordBreach);
        Assert.False(page.HasUnsavedChanges);
    }

    [Theory]
    [InlineData(nameof(SettingsViewModel.SelectedEncryption))]
    [InlineData(nameof(SettingsViewModel.SelectedKeyDerivation))]
    [InlineData(nameof(SettingsViewModel.SelectedCompression))]
    [InlineData(nameof(SettingsViewModel.CheckPasswordBreach))]
    [InlineData(nameof(SettingsViewModel.SelectedLanguage))]
    internal async Task ReportsAnEditAsUnsavedUntilItIsUndone(string setting)
    {
        this.harness.Settings.Seed(FirstOptions);
        var page = this.harness.SettingsPage();
        await page.OnNavigatedToAsync();

        Edit(page, setting, toSecondOption: true);

        Assert.True(page.HasUnsavedChanges);
        Assert.True(page.ShowUnsavedNote);

        Edit(page, setting, toSecondOption: false);

        Assert.False(page.HasUnsavedChanges);
        Assert.False(page.ShowUnsavedNote);
    }

    [Fact]
    internal async Task DiscardsUnsavedEditsWhenThePageIsShownAgain()
    {
        this.harness.Settings.Seed(FirstOptions);
        var page = this.harness.SettingsPage();
        await page.OnNavigatedToAsync();
        page.SelectedEncryption = page.EncryptionOptions[1];
        page.SelectedLanguage = page.LanguageOptions[2];

        await page.OnNavigatedToAsync();

        Assert.Equal(EncryptionAlgorithm.Aegis256, page.SelectedEncryption.Id);
        Assert.Null(page.SelectedLanguage.Code);
        Assert.False(page.HasUnsavedChanges);
        Assert.False(page.ShowUnsavedNote);
    }

    [Fact]
    internal async Task SavesTheSelectionsAsTheSettingsForNewBackups()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        this.harness.Settings.Seed(FirstOptions);
        var page = this.harness.SettingsPage();
        await page.OnNavigatedToAsync();
        page.SelectedEncryption = page.EncryptionOptions[1];
        page.SelectedKeyDerivation = page.KeyDerivationOptions[1];
        page.SelectedCompression = page.CompressionOptions[2];
        page.CheckPasswordBreach = false;
        page.SelectedLanguage = page.LanguageOptions[1];

        await page.SaveCommand.ExecuteAsync(null);

        Assert.Equal(
            new BackupCreationSettings(EncryptionAlgorithm.XChaCha20Poly1305, KeyDerivationAlgorithm.Scrypt, CompressionMode.Full, CheckPasswordBreach: false),
            await this.harness.Settings.LoadAsync<BackupCreationSettings>(cancellationToken)
        );
        Assert.Equal(new LanguageSettings("en"), await this.harness.Settings.LoadAsync<LanguageSettings>(cancellationToken));
        Assert.True(page.ShowSavedNotice);
        Assert.False(page.ShowSaveError);
        Assert.False(page.HasUnsavedChanges);
        Assert.False(page.ShowUnsavedNote);
    }

    [Fact]
    internal async Task HidesTheSavedNoticeOnceTheUserEditsAgain()
    {
        var page = this.harness.SettingsPage();
        await page.OnNavigatedToAsync();
        page.SelectedCompression = page.CompressionOptions[1];
        await page.SaveCommand.ExecuteAsync(null);

        page.CheckPasswordBreach = !page.CheckPasswordBreach;

        Assert.False(page.ShowSavedNotice);
        Assert.True(page.HasUnsavedChanges);
        Assert.True(page.ShowUnsavedNote);

        await page.OnNavigatedToAsync();

        Assert.False(page.ShowSavedNotice);
        Assert.False(page.HasUnsavedChanges);
    }

    [Theory]
    [InlineData(null, null, false)]
    [InlineData(null, "es", true)]
    [InlineData("es", "es", false)]
    [InlineData("ES", "es", false)]
    [InlineData("es", null, true)]
    [InlineData("en", "es", true)]
    internal async Task AsksForARestartOnlyWhenTheSavedLanguageDiffersFromTheOneInEffect(string? startup, string? chosen, bool restart)
    {
        this.harness.Settings.Seed(new LanguageSettings(startup));
        var page = this.harness.SettingsPage();
        await page.OnNavigatedToAsync();
        page.SelectedLanguage = page.LanguageOptions.Single(option => option.Code == chosen);

        await page.SaveCommand.ExecuteAsync(null);

        Assert.Equal(restart, page.ShowRestartNote);
    }

    [Fact]
    internal async Task ComparesWithTheLanguageInEffectAtStartupEvenAfterLaterSaves()
    {
        var page = this.harness.SettingsPage();
        await page.OnNavigatedToAsync();
        page.SelectedLanguage = page.LanguageOptions[2];
        await page.SaveCommand.ExecuteAsync(null);

        await page.OnNavigatedToAsync();
        await page.SaveCommand.ExecuteAsync(null);

        Assert.Equal("es", page.SelectedLanguage.Code);
        Assert.True(page.ShowRestartNote);

        page.SelectedLanguage = page.LanguageOptions[0];
        await page.SaveCommand.ExecuteAsync(null);

        Assert.False(page.ShowRestartNote);
    }

    [Fact]
    internal async Task ReportsASettingsFileThatCannotBeWritten()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        this.harness.Settings.Seed(FirstOptions);
        var page = this.harness.SettingsPage();
        await page.OnNavigatedToAsync();
        page.SelectedEncryption = page.EncryptionOptions[1];
        this.harness.Settings.SaveResult = Result.Failure(MessageCode.UnexpectedErrorFormat, "The disk is full.");

        await page.SaveCommand.ExecuteAsync(null);

        Assert.True(page.ShowSaveError);
        Assert.False(page.ShowSavedNotice);
        Assert.True(page.HasUnsavedChanges);
        Assert.False(page.ShowUnsavedNote);
        Assert.Equal(1, this.harness.Settings.SaveCount);
        Assert.Equal(FirstOptions, await this.harness.Settings.LoadAsync<BackupCreationSettings>(cancellationToken));

        page.SelectedCompression = page.CompressionOptions[2];

        Assert.False(page.ShowSaveError);
        Assert.True(page.ShowUnsavedNote);
    }

    [Fact]
    internal async Task KeepsOnlyTheLanguageUnsavedWhenItAloneCouldNotBeWritten()
    {
        var store = Substitute.For<ISettingsStore>();
        store.LoadAsync<BackupCreationSettings>(Arg.Any<CancellationToken>()).Returns(FirstOptions);
        store.LoadAsync<LanguageSettings>(Arg.Any<CancellationToken>()).Returns(new LanguageSettings());
        store.SaveAsync(Arg.Any<BackupCreationSettings>(), Arg.Any<CancellationToken>()).Returns(Result.Success());
        store.SaveAsync(Arg.Any<LanguageSettings>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure(MessageCode.UnexpectedErrorFormat, "The file is locked."));
        var page = new SettingsViewModel(store, TestAlgorithmCatalog.Complete);
        await page.OnNavigatedToAsync();
        page.SelectedEncryption = page.EncryptionOptions[1];
        page.SelectedLanguage = page.LanguageOptions[2];

        await page.SaveCommand.ExecuteAsync(null);

        Assert.True(page.ShowSaveError);
        Assert.False(page.ShowSavedNotice);
        Assert.False(page.ShowRestartNote);
        Assert.True(page.HasUnsavedChanges);
        Assert.False(page.ShowUnsavedNote);
        _ = await store.Received(1).SaveAsync(
            new BackupCreationSettings(EncryptionAlgorithm.XChaCha20Poly1305, KeyDerivationAlgorithm.Argon2id, CompressionMode.Automatic, CheckPasswordBreach: true),
            Arg.Any<CancellationToken>()
        );

        page.SelectedLanguage = page.LanguageOptions[0];

        Assert.False(page.HasUnsavedChanges);
        Assert.False(page.ShowSaveError);
    }

    [Fact]
    internal void RejectsAMissingStoreOrCatalog()
    {
        var storeException = Assert.Throws<ArgumentNullException>(static () => new SettingsViewModel(null!, TestAlgorithmCatalog.Complete));
        var catalogException = Assert.Throws<ArgumentNullException>(() => new SettingsViewModel(this.harness.Settings, null!));

        Assert.Equal("settingsStore", storeException.ParamName);
        Assert.Equal("algorithmCatalog", catalogException.ParamName);
    }

    private static void Edit(SettingsViewModel page, string setting, bool toSecondOption)
    {
        var index = toSecondOption ? 1 : 0;

        switch (setting)
        {
            case nameof(SettingsViewModel.SelectedEncryption):
                page.SelectedEncryption = page.EncryptionOptions[index];
                break;
            case nameof(SettingsViewModel.SelectedKeyDerivation):
                page.SelectedKeyDerivation = page.KeyDerivationOptions[index];
                break;
            case nameof(SettingsViewModel.SelectedCompression):
                page.SelectedCompression = page.CompressionOptions[index];
                break;
            case nameof(SettingsViewModel.CheckPasswordBreach):
                page.CheckPasswordBreach = !toSecondOption;
                break;
            case nameof(SettingsViewModel.SelectedLanguage):
                page.SelectedLanguage = page.LanguageOptions[index];
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(setting), setting, null);
        }
    }
}
