using System.Collections.ObjectModel;

using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.Settings;
using BackupZCrypt.Desktop.Models;
using BackupZCrypt.Desktop.Presentation;
using BackupZCrypt.Desktop.Resources;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BackupZCrypt.Desktop.ViewModels;

/// <summary>
/// ViewModel for the settings page: lets the user choose default encryption, key-derivation, and
/// compression algorithms, whether the password of a new backup is checked against known data
/// breaches, and the UI language, and persists those choices.
/// </summary>
internal sealed partial class SettingsViewModel : ViewModelBase
{
    /// <summary>
    /// The store the algorithm defaults and the language preference are loaded and saved through.
    /// </summary>
    private readonly ISettingsStore settingsStore;

    /// <summary>
    /// The catalog of algorithms the options are built from and stored choices are checked against.
    /// </summary>
    private readonly IAlgorithmCatalog algorithmCatalog;

    /// <summary>
    /// A value indicating whether the selections are being set from the stored settings, during which
    /// they are not user edits.
    /// </summary>
    private bool applyingStoredSettings;

    /// <summary>
    /// The algorithm defaults as last persisted, used to tell whether the page holds unsaved changes.
    /// </summary>
    private BackupCreationSettings savedDefaults = BackupCreationSettings.DefaultValue;

    /// <summary>
    /// The language code as last persisted, used to tell whether the page holds unsaved changes and
    /// whether the user changed the language and therefore needs to restart.
    /// </summary>
    private string? savedLanguageCode;

    /// <summary>
    /// The language code that was in effect when the application started, which a language change
    /// only replaces after a restart.
    /// </summary>
    private string? startupLanguageCode;

    /// <summary>
    /// A value indicating whether <see cref="startupLanguageCode"/> has been captured.
    /// </summary>
    private bool startupLanguageCaptured;

    /// <summary>
    /// Gets or sets the selected default encryption algorithm.
    /// </summary>
    [ObservableProperty]
    public partial EncryptionOption SelectedEncryption { get; set; }

    /// <summary>
    /// Gets or sets the selected default key-derivation algorithm.
    /// </summary>
    [ObservableProperty]
    public partial KeyDerivationOption SelectedKeyDerivation { get; set; }

    /// <summary>
    /// Gets or sets the selected default compression mode.
    /// </summary>
    [ObservableProperty]
    public partial CompressionOption SelectedCompression { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the password of a new backup is checked against known
    /// data breaches before the backup is written.
    /// </summary>
    [ObservableProperty]
    public partial bool CheckPasswordBreach { get; set; }

    /// <summary>
    /// Gets or sets the selected UI language.
    /// </summary>
    [ObservableProperty]
    public partial LanguageOption SelectedLanguage { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the "settings saved" notice is shown.
    /// </summary>
    [ObservableProperty]
    public partial bool ShowSavedNotice { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the "restart required" note is shown after a language change.
    /// </summary>
    [ObservableProperty]
    public partial bool ShowRestartNote { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the "settings could not be saved" error is shown.
    /// </summary>
    [ObservableProperty]
    public partial bool ShowSaveError { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the selections differ from the persisted settings.
    /// </summary>
    [ObservableProperty]
    public partial bool HasUnsavedChanges { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the unsaved-changes note is shown, which gives way to
    /// the save error when both apply.
    /// </summary>
    [ObservableProperty]
    public partial bool ShowUnsavedNote { get; set; }

    /// <summary>
    /// Initializes a new instance of the <see cref="SettingsViewModel"/> class, building the selectable
    /// algorithm and language option lists from the algorithm catalog.
    /// </summary>
    /// <param name="settingsStore">The store the algorithm defaults and the language preference are loaded and saved through.</param>
    /// <param name="algorithmCatalog">The catalog of algorithms a new archive can be written with.</param>
    public SettingsViewModel(ISettingsStore settingsStore, IAlgorithmCatalog algorithmCatalog)
    {
        ArgumentNullException.ThrowIfNull(settingsStore);
        ArgumentNullException.ThrowIfNull(algorithmCatalog);

        this.settingsStore = settingsStore;
        this.algorithmCatalog = algorithmCatalog;

        EncryptionOptions =
        [
            .. algorithmCatalog.EncryptionAlgorithms.Select(static id => new EncryptionOption(
                id,
                AlgorithmMetadataProvider.GetName(id),
                AlgorithmMetadataProvider.GetSummary(id)
            )),
        ];

        KeyDerivationOptions =
        [
            .. algorithmCatalog.KeyDerivationAlgorithms.Select(static id => new KeyDerivationOption(
                id,
                AlgorithmMetadataProvider.GetName(id),
                AlgorithmMetadataProvider.GetSummary(id)
            )),
        ];

        CompressionOptions =
        [
            .. algorithmCatalog.CompressionModes.Select(static id => new CompressionOption(
                id,
                AlgorithmMetadataProvider.GetName(id),
                AlgorithmMetadataProvider.GetSummary(id)
            )),
        ];

        LanguageOptions =
        [
            new LanguageOption(null, Strings.LanguageSystemDefault),
            new LanguageOption("en", "English"),
            new LanguageOption("es", "Español"),
        ];

        applyingStoredSettings = true;
        SelectedEncryption = EncryptionOptions[0];
        SelectedKeyDerivation = KeyDerivationOptions[0];
        SelectedCompression = CompressionOptions[0];
        CheckPasswordBreach = BackupCreationSettings.DefaultValue.CheckPasswordBreach;
        SelectedLanguage = LanguageOptions[0];
        applyingStoredSettings = false;

        SettingsFilePath = settingsStore.GetFilePath<BackupCreationSettings>();
    }

    /// <summary>
    /// Gets the selectable encryption algorithm options.
    /// </summary>
    public ObservableCollection<EncryptionOption> EncryptionOptions { get; }

    /// <summary>
    /// Gets the selectable key-derivation algorithm options.
    /// </summary>
    public ObservableCollection<KeyDerivationOption> KeyDerivationOptions { get; }

    /// <summary>
    /// Gets the selectable compression mode options.
    /// </summary>
    public ObservableCollection<CompressionOption> CompressionOptions { get; }

    /// <summary>
    /// Gets the selectable UI language options.
    /// </summary>
    public ObservableCollection<LanguageOption> LanguageOptions { get; }

    /// <summary>
    /// Gets the on-disk path of the settings file, shown to the user for reference.
    /// </summary>
    public string SettingsFilePath { get; }

    /// <summary>
    /// Loads the persisted defaults and language preference every time the page is shown, so the page
    /// always shows the settings new backups will actually use; selections that were never saved are
    /// discarded when the user leaves the page.
    /// </summary>
    /// <remarks>
    /// The settings store absorbs a failure to read the stored settings into the defaults, and a
    /// stored choice this build does not offer is replaced, so the page always offers a valid
    /// configuration to save.
    /// </remarks>
    /// <returns>A task that completes once the settings have been loaded.</returns>
    public override async Task OnNavigatedToAsync()
    {
        var defaults = (await settingsStore.LoadAsync<BackupCreationSettings>(CancellationToken.None))
            .RestrictedTo(algorithmCatalog);
        var language = await settingsStore.LoadAsync<LanguageSettings>(CancellationToken.None);

        if (!startupLanguageCaptured)
        {
            startupLanguageCode = language.LanguageCode;
            startupLanguageCaptured = true;
        }

        applyingStoredSettings = true;

        try
        {
            SelectedEncryption = EncryptionOptions.First(o => o.Id == defaults.EncryptionAlgorithm);
            SelectedKeyDerivation = KeyDerivationOptions.First(o => o.Id == defaults.KeyDerivationAlgorithm);
            SelectedCompression = CompressionOptions.First(o => o.Id == defaults.CompressionMode);
            CheckPasswordBreach = defaults.CheckPasswordBreach;

            SelectedLanguage =
                LanguageOptions.FirstOrDefault(o =>
                    string.Equals(o.Code, language.LanguageCode, StringComparison.OrdinalIgnoreCase)
                ) ?? LanguageOptions[0];
        }
        finally
        {
            applyingStoredSettings = false;
        }

        savedDefaults = CurrentDefaults();
        savedLanguageCode = SelectedLanguage.Code;
        ShowSavedNotice = false;
        ShowSaveError = false;
        UpdateUnsavedChanges();
    }

    /// <summary>
    /// Persists the selected algorithm defaults and language, and reports whether a restart is needed
    /// for the new language to take effect.
    /// </summary>
    /// <remarks>
    /// A failed write is reported on the page; the settings store already turns the failure itself
    /// into a result.
    /// </remarks>
    /// <returns>A task that completes once the settings have been written.</returns>
    [RelayCommand]
    private async Task SaveAsync()
    {
        ShowSavedNotice = false;
        ShowSaveError = false;

        var settings = CurrentDefaults();

        var defaultsResult = await settingsStore.SaveAsync(settings, CancellationToken.None);

        if (!defaultsResult.IsSuccess)
        {
            ShowSaveError = true;
            return;
        }

        savedDefaults = settings;

        var languageResult = await settingsStore.SaveAsync(
            new LanguageSettings(SelectedLanguage.Code),
            CancellationToken.None
        );

        if (!languageResult.IsSuccess)
        {
            ShowSaveError = true;
            UpdateUnsavedChanges();
            return;
        }

        savedLanguageCode = SelectedLanguage.Code;

        ShowRestartNote = !string.Equals(
            startupLanguageCode,
            SelectedLanguage.Code,
            StringComparison.OrdinalIgnoreCase
        );

        UpdateUnsavedChanges();
        ShowSavedNotice = true;
    }

    /// <summary>
    /// Builds the settings for new backups the current selections describe.
    /// </summary>
    /// <returns>The selected settings.</returns>
    private BackupCreationSettings CurrentDefaults()
    {
        return new BackupCreationSettings(
            SelectedEncryption.Id,
            SelectedKeyDerivation.Id,
            SelectedCompression.Id,
            CheckPasswordBreach
        );
    }

    /// <summary>
    /// Re-evaluates whether the selections differ from the persisted settings.
    /// </summary>
    private void UpdateUnsavedChanges()
    {
        HasUnsavedChanges =
            CurrentDefaults() != savedDefaults
            || !string.Equals(savedLanguageCode, SelectedLanguage.Code, StringComparison.OrdinalIgnoreCase);
        ShowUnsavedNote = HasUnsavedChanges && !ShowSaveError;
    }

    /// <summary>
    /// Hides the unsaved-changes note while the save error is shown, and shows it again afterwards.
    /// </summary>
    /// <param name="value">Whether the save error is shown.</param>
    partial void OnShowSaveErrorChanged(bool value)
    {
        ShowUnsavedNote = HasUnsavedChanges && !value;
    }

    /// <summary>
    /// Treats a selection made by the user as an edit: the saved notice no longer applies to it.
    /// </summary>
    private void OnSelectionEdited()
    {
        if (applyingStoredSettings)
        {
            return;
        }

        ShowSavedNotice = false;
        ShowSaveError = false;
        UpdateUnsavedChanges();
    }

    /// <summary>
    /// Reacts to a change of the selected encryption algorithm.
    /// </summary>
    /// <param name="value">The newly selected option.</param>
    partial void OnSelectedEncryptionChanged(EncryptionOption value)
    {
        OnSelectionEdited();
    }

    /// <summary>
    /// Reacts to a change of the selected key-derivation algorithm.
    /// </summary>
    /// <param name="value">The newly selected option.</param>
    partial void OnSelectedKeyDerivationChanged(KeyDerivationOption value)
    {
        OnSelectionEdited();
    }

    /// <summary>
    /// Reacts to a change of the selected compression mode.
    /// </summary>
    /// <param name="value">The newly selected option.</param>
    partial void OnSelectedCompressionChanged(CompressionOption value)
    {
        OnSelectionEdited();
    }

    /// <summary>
    /// Reacts to the breach check being turned on or off.
    /// </summary>
    /// <param name="value">Whether the breach check is on.</param>
    partial void OnCheckPasswordBreachChanged(bool value)
    {
        OnSelectionEdited();
    }

    /// <summary>
    /// Reacts to a change of the selected language.
    /// </summary>
    /// <param name="value">The newly selected option.</param>
    partial void OnSelectedLanguageChanged(LanguageOption value)
    {
        OnSelectionEdited();
    }
}
