using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Settings;
using BackupZCrypt.Desktop.ViewModels;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Test.Common;

using Microsoft.Extensions.DependencyInjection;

using NSubstitute;

namespace BackupZCrypt.Test.Unit.Desktop.ViewModels;

/// <summary>
/// Unit tests for the settings page: the option lists it builds from the algorithm catalog, the
/// reload of the stored defaults and breach check setting each time the page is shown, persistence and
/// the language restart note.
/// </summary>
public sealed class SettingsViewModelTests
{
    /// <summary>
    /// The substituted store the page loads and persists its algorithm defaults and language
    /// preference through, and resolves the settings file path shown for reference from.
    /// </summary>
    private readonly ISettingsStore settingsStore = Substitute.For<ISettingsStore>();

    [Fact]
    internal void Constructor_ListsTheOptionsInTheOrderTheCatalogGivesThem()
    {
        var catalog = AlgorithmCatalogs.Offering(
            [EncryptionAlgorithm.XChaCha20Poly1305, EncryptionAlgorithm.Aegis256],
            [KeyDerivationAlgorithm.Argon2id],
            [CompressionMode.Automatic, CompressionMode.None]
        );

        SettingsViewModel sut = new(this.settingsStore, catalog);

        Assert.Multiple(
            () => Assert.Equal(catalog.EncryptionAlgorithms, sut.EncryptionOptions.Select(static option => option.Id)),
            () => Assert.Equal(catalog.KeyDerivationAlgorithms, sut.KeyDerivationOptions.Select(static option => option.Id)),
            () => Assert.Equal(catalog.CompressionModes, sut.CompressionOptions.Select(static option => option.Id))
        );
    }

    [Fact]
    internal async Task OnNavigatedToAsync_StoredAlgorithmsThisBuildDoesNotOffer_SelectTheDefaults()
    {
        StubStoredSettings(
            new BackupCreationSettings(EncryptionAlgorithm.XChaCha20Poly1305, (KeyDerivationAlgorithm)77, CompressionMode.Full),
            LanguageSettings.DefaultValue
        );
        _ = this.settingsStore.GetFilePath<BackupCreationSettings>().Returns("settings-path.json");
        SettingsViewModel sut = new(
            this.settingsStore,
            AlgorithmCatalogs.Offering(
                [EncryptionAlgorithm.Aegis256],
                [KeyDerivationAlgorithm.Argon2id],
                [CompressionMode.None, CompressionMode.Automatic]
            )
        );

        await sut.OnNavigatedToAsync();

        Assert.Multiple(
            () => Assert.Equal(EncryptionAlgorithm.Aegis256, sut.SelectedEncryption.Id),
            () => Assert.Equal(KeyDerivationAlgorithm.Argon2id, sut.SelectedKeyDerivation.Id),
            () => Assert.Equal(CompressionMode.Automatic, sut.SelectedCompression.Id)
        );
    }

    [Fact]
    internal void Constructor_WithTheRegisteredCatalog_GivesEveryOptionDistinctDisplayText()
    {
        using var provider = TestHost.CreateProvider();
        var catalog = provider.GetRequiredService<IAlgorithmCatalog>();

        SettingsViewModel sut = new(this.settingsStore, catalog);

        List<string> names =
        [
            .. sut.EncryptionOptions.Select(static option => option.Name),
            .. sut.KeyDerivationOptions.Select(static option => option.Name),
            .. sut.CompressionOptions.Select(static option => option.Name),
        ];

        List<string> descriptions =
        [
            .. sut.EncryptionOptions.Select(static option => option.Description),
            .. sut.KeyDerivationOptions.Select(static option => option.Description),
            .. sut.CompressionOptions.Select(static option => option.Description),
        ];

        var encryptionIds = sut.EncryptionOptions.Select(static option => option.Id).ToList();

        Assert.Multiple(
            () => Assert.Equal(catalog.EncryptionAlgorithms.Count, sut.EncryptionOptions.Count),
            () => Assert.Equal(catalog.KeyDerivationAlgorithms.Count, sut.KeyDerivationOptions.Count),
            () => Assert.Equal(catalog.CompressionModes.Count, sut.CompressionOptions.Count),
            () =>
                Assert.Equal(
                    [CompressionMode.Automatic, CompressionMode.None, CompressionMode.Full],
                    sut.CompressionOptions.Select(static option => option.Id)
                ),
            () => Assert.DoesNotContain(names, string.IsNullOrWhiteSpace),
            () => Assert.DoesNotContain(descriptions, string.IsNullOrWhiteSpace),
            () => Assert.Distinct(names),
            () => Assert.Equal(encryptionIds.Order().ToList(), encryptionIds),
            () =>
                Assert.Equal<string?>(
                    [null, "en", "es"],
                    sut.LanguageOptions.Select(static option => option.Code)
                )
        );
    }

    [Fact]
    internal void Constructor_PublishesTheSettingsFilePathTheStoreResolves()
    {
        var sut = CreateSut();

        Assert.Equal("settings-path.json", sut.SettingsFilePath);
    }

    [Fact]
    internal async Task OnNavigatedToAsync_CalledAgain_DiscardsTheUnsavedEditAndShowsTheStoredSettings()
    {
        var sut = CreateSut();
        StubStoredSettings(
            new BackupCreationSettings(
                EncryptionAlgorithm.XChaCha20Poly1305,
                KeyDerivationAlgorithm.Argon2id,
                CompressionMode.Full
            ),
            new LanguageSettings("es")
        );

        await sut.OnNavigatedToAsync();

        var (loadedEncryption, loadedKeyDerivation, loadedLanguage) = (
            sut.SelectedEncryption.Id,
            sut.SelectedKeyDerivation.Id,
            sut.SelectedLanguage.Code
        );

        sut.SelectedCompression = sut.CompressionOptions.First(static option =>
            option.Id is CompressionMode.None
        );
        var unsavedWhileEdited = sut.HasUnsavedChanges;

        await sut.OnNavigatedToAsync();

        Assert.Multiple(
            () => Assert.Equal(EncryptionAlgorithm.XChaCha20Poly1305, loadedEncryption),
            () => Assert.Equal(KeyDerivationAlgorithm.Argon2id, loadedKeyDerivation),
            () => Assert.Equal("es", loadedLanguage),
            () => Assert.True(unsavedWhileEdited),
            () => Assert.Equal(CompressionMode.Full, sut.SelectedCompression.Id),
            () => Assert.False(sut.HasUnsavedChanges)
        );
    }

    [Fact]
    internal async Task SelectionEdit_AfterASave_HidesTheSavedNoticeAndFlagsUnsavedChanges()
    {
        var sut = CreateSut();
        _ = this
            .settingsStore.SaveAsync(
                Arg.Any<BackupCreationSettings>(),
                Arg.Any<CancellationToken>()
            )
            .Returns(Result.Success());
        _ = this
            .settingsStore.SaveAsync(
                Arg.Any<LanguageSettings>(),
                Arg.Any<CancellationToken>()
            )
            .Returns(Result.Success());

        await sut.OnNavigatedToAsync();
        await sut.SaveCommand.ExecuteAsync(null);
        var savedNoticeAfterSave = sut.ShowSavedNotice;

        sut.SelectedEncryption = sut.EncryptionOptions.First(static option =>
            option.Id is EncryptionAlgorithm.XChaCha20Poly1305
        );

        Assert.Multiple(
            () => Assert.True(savedNoticeAfterSave),
            () => Assert.False(sut.ShowSavedNotice),
            () => Assert.True(sut.HasUnsavedChanges),
            () => Assert.True(sut.ShowUnsavedNote)
        );
    }

    [Theory]
    [InlineData("en", false)]
    [InlineData("es", true)]
    internal async Task SaveCommand_PersistsTheSelectionsAndFlagsARestartOnlyOnALanguageChange(
        string languageCode,
        bool expectRestartNote
    )
    {
        var sut = CreateSut();
        BackupCreationSettings stored = new(
            EncryptionAlgorithm.XChaCha20Poly1305,
            KeyDerivationAlgorithm.Argon2id,
            CompressionMode.Full
        );
        StubStoredSettings(stored, new LanguageSettings("en"));

        List<BackupCreationSettings> savedDefaults = [];
        List<LanguageSettings> savedLanguages = [];
        _ = this
            .settingsStore.SaveAsync(
                Arg.Do<BackupCreationSettings>(savedDefaults.Add),
                Arg.Any<CancellationToken>()
            )
            .Returns(Result.Success());
        _ = this
            .settingsStore.SaveAsync(
                Arg.Do<LanguageSettings>(savedLanguages.Add),
                Arg.Any<CancellationToken>()
            )
            .Returns(Result.Success());

        await sut.OnNavigatedToAsync();
        sut.SelectedLanguage = sut.LanguageOptions.First(option => option.Code == languageCode);

        await sut.SaveCommand.ExecuteAsync(null);

        Assert.Multiple(
            () => Assert.Equal<BackupCreationSettings>([stored], savedDefaults),
            () => Assert.Equal<LanguageSettings>([new LanguageSettings(languageCode)], savedLanguages),
            () => Assert.True(sut.ShowSavedNotice),
            () => Assert.Equal(expectRestartNote, sut.ShowRestartNote)
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    internal async Task OnNavigatedToAsync_ShowsTheStoredBreachCheckSettingAsUnedited(bool checkPasswordBreach)
    {
        var sut = CreateSut();
        StubStoredSettings(
            BackupCreationSettings.DefaultValue with { CheckPasswordBreach = checkPasswordBreach },
            LanguageSettings.DefaultValue
        );

        await sut.OnNavigatedToAsync();

        Assert.Multiple(
            () => Assert.Equal(checkPasswordBreach, sut.CheckPasswordBreach),
            () => Assert.False(sut.HasUnsavedChanges)
        );
    }

    [Fact]
    internal async Task CheckPasswordBreach_TurnedOffAndSaved_PersistsItWithTheAlgorithms()
    {
        var sut = CreateSut();
        StubStoredSettings(BackupCreationSettings.DefaultValue, LanguageSettings.DefaultValue);
        List<BackupCreationSettings> saved = [];
        _ = this
            .settingsStore.SaveAsync(Arg.Do<BackupCreationSettings>(saved.Add), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        _ = this
            .settingsStore.SaveAsync(Arg.Any<LanguageSettings>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        await sut.OnNavigatedToAsync();
        var checkedWhenShown = sut.CheckPasswordBreach;
        sut.CheckPasswordBreach = false;
        var unsavedWhileEdited = sut.HasUnsavedChanges;
        await sut.SaveCommand.ExecuteAsync(null);

        Assert.Multiple(
            () => Assert.True(checkedWhenShown),
            () => Assert.True(unsavedWhileEdited),
            () => Assert.Equal<BackupCreationSettings>(
                [BackupCreationSettings.DefaultValue with { CheckPasswordBreach = false }],
                saved
            ),
            () => Assert.False(sut.HasUnsavedChanges),
            () => Assert.True(sut.ShowSavedNotice)
        );
    }

    [Fact]
    internal void Constructor_TurnsTheBreachCheckOnBeforeAnySettingsAreLoaded()
    {
        Assert.True(CreateSut().CheckPasswordBreach);
    }

    [Fact]
    internal async Task SaveCommand_WhenTheWriteFails_ShowsTheErrorAndSkipsTheLanguage()
    {
        var sut = CreateSut();
        _ = this
            .settingsStore.SaveAsync(
                Arg.Any<BackupCreationSettings>(),
                Arg.Any<CancellationToken>()
            )
            .Returns(
                Result.Failure(MessageCode.UnexpectedErrorFormat, "settings volume is read-only")
            );

        await sut.OnNavigatedToAsync();
        await sut.SaveCommand.ExecuteAsync(null);

        Assert.Multiple(
            () => Assert.False(sut.ShowSavedNotice),
            () => Assert.False(sut.ShowRestartNote),
            () => Assert.True(sut.ShowSaveError)
        );

        _ = await this.settingsStore.DidNotReceive()
            .SaveAsync(Arg.Any<LanguageSettings>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    internal async Task SaveCommand_WhenTheLanguageWriteFails_ShowsTheError()
    {
        var sut = CreateSut();
        _ = this
            .settingsStore.SaveAsync(Arg.Any<BackupCreationSettings>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        _ = this
            .settingsStore.SaveAsync(Arg.Any<LanguageSettings>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure(MessageCode.UnexpectedErrorFormat, "language file is locked"));

        await sut.OnNavigatedToAsync();
        await sut.SaveCommand.ExecuteAsync(null);

        Assert.Multiple(
            () => Assert.False(sut.ShowSavedNotice),
            () => Assert.True(sut.ShowSaveError)
        );
    }

    [Fact]
    internal async Task OnNavigatedToAsync_StoredLanguageNotOffered_SelectsTheFirstLanguage()
    {
        var sut = CreateSut();
        StubStoredSettings(BackupCreationSettings.DefaultValue, new LanguageSettings("xx"));

        await sut.OnNavigatedToAsync();

        Assert.Same(sut.LanguageOptions[0], sut.SelectedLanguage);
    }

    /// <summary>
    /// Builds the page over a substituted catalog covering every algorithm, with the stored settings
    /// stubbed to the built-in defaults and the settings path resolved to a known value.
    /// </summary>
    /// <returns>The system under test.</returns>
    private SettingsViewModel CreateSut()
    {
        StubStoredSettings(BackupCreationSettings.DefaultValue, LanguageSettings.DefaultValue);
        _ = this
            .settingsStore.GetFilePath<BackupCreationSettings>()
            .Returns("settings-path.json");

        return new SettingsViewModel(this.settingsStore, AlgorithmCatalogs.Every());
    }

    /// <summary>
    /// Stubs the persisted settings the page loads on navigation.
    /// </summary>
    /// <param name="defaults">The stored algorithm defaults.</param>
    /// <param name="language">The stored language preference.</param>
    private void StubStoredSettings(BackupCreationSettings defaults, LanguageSettings language)
    {
        _ = this
            .settingsStore.LoadAsync<BackupCreationSettings>(Arg.Any<CancellationToken>())
            .Returns(defaults);
        _ = this
            .settingsStore.LoadAsync<LanguageSettings>(Arg.Any<CancellationToken>())
            .Returns(language);
    }
}
