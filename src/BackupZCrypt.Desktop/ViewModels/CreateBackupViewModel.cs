using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Passwords;
using BackupZCrypt.Application.Settings;
using BackupZCrypt.Desktop.Presentation;
using BackupZCrypt.Desktop.Resources;
using BackupZCrypt.Desktop.ViewModels.Operations;
using BackupZCrypt.Domain.Algorithms;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BackupZCrypt.Desktop.ViewModels;

/// <summary>
/// ViewModel for the create-backup page: collects the source and destination, manages the password
/// (entry, reveal, generation, copy, and strength feedback), and reflects the settings new backups are
/// created with, including whether the password is checked against known data breaches when the
/// backup starts.
/// </summary>
/// <param name="operations">The backup operations the page runs.</param>
/// <param name="settingsStore">The store that loads and saves the recently used paths and the settings for new backups.</param>
/// <param name="filePicker">The folder picker service.</param>
/// <param name="clipboardService">The clipboard service used to copy the password.</param>
/// <param name="passwordService">The service that generates passwords and analyzes their strength.</param>
/// <param name="algorithmCatalog">The catalog of algorithms a new archive can be written with.</param>
internal sealed partial class CreateBackupViewModel(
    IBackupOperations operations,
    ISettingsStore settingsStore,
    IFilePickerService filePicker,
    IClipboardService clipboardService,
    IPasswordService passwordService,
    IAlgorithmCatalog algorithmCatalog
) : OperationViewModelBase(settingsStore, filePicker)
{
    /// <summary>
    /// The character count of a generated password, set far above the guessable range because a
    /// brute-forced password exposes every chunk of the backup.
    /// </summary>
    private const int GeneratedPasswordLength = 50;

    /// <summary>
    /// The encryption algorithm applied to the new backup, taken from the saved defaults.
    /// </summary>
    private EncryptionAlgorithm encryptionAlgorithm = BackupCreationSettings.DefaultValue.EncryptionAlgorithm;

    /// <summary>
    /// The key-derivation algorithm used to turn the password into the master key, taken from the saved defaults.
    /// </summary>
    private KeyDerivationAlgorithm keyDerivationAlgorithm = BackupCreationSettings.DefaultValue.KeyDerivationAlgorithm;

    /// <summary>
    /// The compression applied to chunks before they are encrypted, taken from the saved defaults.
    /// </summary>
    private CompressionMode compressionMode = BackupCreationSettings.DefaultValue.CompressionMode;

    /// <summary>
    /// A value indicating whether the password is checked against known data breaches when the backup
    /// starts, taken from the saved settings.
    /// </summary>
    private bool checkPasswordBreach = BackupCreationSettings.DefaultValue.CheckPasswordBreach;

    /// <summary>
    /// Gets or sets the repeated password used to confirm the entry matches.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    public partial string ConfirmPassword { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether the password is shown in clear text.
    /// </summary>
    [ObservableProperty]
    public partial bool RevealPassword { get; set; }

    /// <summary>
    /// Gets or sets the assessed strength of the current password.
    /// </summary>
    /// <remarks>
    /// The View turns this into a colour through a style class. The ViewModel deliberately does not
    /// resolve a brush itself: that would make it reach into Avalonia's theme resources.
    /// </remarks>
    [ObservableProperty]
    public partial PasswordStrength Strength { get; set; } = PasswordStrength.VeryWeak;

    /// <summary>
    /// Gets or sets a value indicating whether password-strength feedback is currently shown.
    /// </summary>
    [ObservableProperty]
    public partial bool HasStrength { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the confirmation entry does not match the password,
    /// which is the most common reason the start button is disabled.
    /// </summary>
    [ObservableProperty]
    public partial bool ShowPasswordMismatch { get; set; }

    /// <summary>
    /// Gets or sets the rule the entered password currently breaks — too short, too long, or padded
    /// with spaces — so the user can see why the start button is disabled, or that the password could not
    /// be copied.
    /// </summary>
    [ObservableProperty]
    public partial string PasswordRuleHint { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether <see cref="PasswordRuleHint"/> is shown.
    /// </summary>
    [ObservableProperty]
    public partial bool ShowPasswordRuleHint { get; set; }

    /// <summary>
    /// Gets the display name of the encryption algorithm the next backup will use.
    /// </summary>
    /// <remarks>
    /// The algorithms come from the saved defaults and cannot be changed on this page, so the page shows them
    /// rather than letting a backup be created with choices the user never sees.
    /// </remarks>
    public string EncryptionName => AlgorithmMetadataProvider.GetName(encryptionAlgorithm);

    /// <summary>
    /// Gets the display name of the key-derivation algorithm the next backup will use.
    /// </summary>
    public string KeyDerivationName => AlgorithmMetadataProvider.GetName(keyDerivationAlgorithm);

    /// <summary>
    /// Gets the display name of the compression the next backup will apply to its chunks.
    /// </summary>
    public string CompressionName => AlgorithmMetadataProvider.GetName(compressionMode);

    /// <summary>
    /// Refreshes the algorithms and the breach check setting from the latest saved settings, unless an
    /// operation is currently in flight.
    /// </summary>
    /// <remarks>
    /// The settings store absorbs a failure to read the stored settings into the built-in defaults,
    /// and a stored choice this build does not offer is replaced, so the page always offers a usable
    /// configuration.
    /// </remarks>
    /// <returns>A task that completes once the settings have been refreshed.</returns>
    public override async Task OnNavigatedToAsync()
    {
        await base.OnNavigatedToAsync();

        if (Session.IsRunning)
        {
            return;
        }

        var defaults = (await SettingsStore.LoadAsync<BackupCreationSettings>(CancellationToken.None))
            .RestrictedTo(algorithmCatalog);

        encryptionAlgorithm = defaults.EncryptionAlgorithm;
        keyDerivationAlgorithm = defaults.KeyDerivationAlgorithm;
        compressionMode = defaults.CompressionMode;
        checkPasswordBreach = defaults.CheckPasswordBreach;

        OnPropertyChanged(nameof(EncryptionName));
        OnPropertyChanged(nameof(KeyDerivationName));
        OnPropertyChanged(nameof(CompressionName));
    }

    /// <summary>
    /// Seeds the source path from the most recently used source when it is still empty.
    /// </summary>
    /// <param name="recent">The recently used paths.</param>
    protected override void ApplyRecentPaths(RecentPathSettings recent)
    {
        if (string.IsNullOrWhiteSpace(SourcePath) && recent.LastSourcePath is not null)
        {
            SourcePath = recent.LastSourcePath;
        }
    }

    /// <summary>
    /// Captures the request from the current inputs and returns the operation that runs it.
    /// </summary>
    /// <returns>The execution of the operation with the captured request.</returns>
    protected override OperationExecution CaptureExecution()
    {
        var request = new CreateBackupRequest(
            SourcePath,
            DestinationPath,
            Password,
            ConfirmPassword,
            encryptionAlgorithm,
            keyDerivationAlgorithm,
            compressionMode,
            CheckPasswordBreach: checkPasswordBreach
        );

        return (proceedOnWarnings, progress, cancellationToken) =>
            operations.CreateAsync(
                request with { ProceedOnWarnings = proceedOnWarnings },
                progress,
                cancellationToken
            );
    }

    /// <summary>
    /// Determines whether the backup can start, additionally requiring a valid, confirmed password so
    /// the user cannot start a backup that would immediately fail password validation.
    /// </summary>
    /// <returns><see langword="true"/> if the backup may begin; otherwise <see langword="false"/>.</returns>
    protected override bool CanStart()
    {
        return base.CanStart() && IsPasswordValid();
    }

    /// <summary>
    /// Determines whether the entered password satisfies the same rules the request validator applies:
    /// within the length bounds, free of leading or trailing whitespace, and matching the confirmation.
    /// </summary>
    /// <returns><see langword="true"/> if the password would pass validation; otherwise <see langword="false"/>.</returns>
    private bool IsPasswordValid()
    {
        return Password.Length >= PasswordConstants.MinLength
            && Password.Length <= PasswordConstants.MaxLength
            && string.Equals(Password.Trim(), Password, StringComparison.Ordinal)
            && string.Equals(Password, ConfirmPassword, StringComparison.Ordinal);
    }

    /// <summary>
    /// Lets the user browse for the folder to back up.
    /// </summary>
    /// <returns>A task that completes once the folder picker has been dismissed.</returns>
    [RelayCommand]
    private Task PickSourceFolderAsync()
    {
        return PickFolderIntoAsync(path => SourcePath = path);
    }

    /// <summary>
    /// Lets the user browse for the folder that will hold the encrypted backup.
    /// </summary>
    /// <returns>A task that completes once the folder picker has been dismissed.</returns>
    [RelayCommand]
    private Task PickDestinationFolderAsync()
    {
        return PickFolderIntoAsync(path => DestinationPath = path);
    }

    /// <summary>
    /// Fills both password fields with a freshly generated password that mixes upper- and lower-case
    /// letters, digits, and symbols, and keeps it masked so it is not left exposed on screen.
    /// </summary>
    [RelayCommand]
    private void GeneratePassword()
    {
        const PasswordGenerationOptions Options =
            PasswordGenerationOptions.IncludeUppercase
            | PasswordGenerationOptions.IncludeLowercase
            | PasswordGenerationOptions.IncludeNumbers
            | PasswordGenerationOptions.IncludeSpecialCharacters;

        var generated = passwordService.GeneratePassword(GeneratedPasswordLength, Options);

        Password = generated;
        ConfirmPassword = generated;
        RevealPassword = false;
    }

    /// <summary>
    /// Gets a value indicating whether there is a password to place on the clipboard.
    /// </summary>
    private bool CanCopyPassword => Password.Length > 0;

    /// <summary>
    /// Copies the current password to the clipboard so the user can store it before starting, since a
    /// lost password makes the backup unrecoverable, and says so under the password when it was not copied.
    /// </summary>
    /// <returns>A task that completes once the clipboard has been written or the failure is shown.</returns>
    [RelayCommand(CanExecute = nameof(CanCopyPassword))]
    private async Task CopyPasswordAsync()
    {
        if (await clipboardService.SetSensitiveTextAsync(Password))
        {
            UpdatePasswordRuleHint(Password);
        }
        else
        {
            PasswordRuleHint = Strings.CopyPasswordFailed;
            ShowPasswordRuleHint = true;
        }
    }

    /// <summary>
    /// Also drops the confirmation entry, which holds a second copy of the same secret.
    /// </summary>
    protected override void ClearPassword()
    {
        base.ClearPassword();
        ConfirmPassword = string.Empty;
    }

    /// <summary>
    /// Re-evaluates the copy command, the confirmation match, and the broken-rule hint, and refreshes the
    /// strength meter for the new password.
    /// </summary>
    /// <param name="value">The new password.</param>
    protected override void OnPasswordUpdated(string value)
    {
        CopyPasswordCommand.NotifyCanExecuteChanged();
        UpdatePasswordMismatch();
        UpdatePasswordRuleHint(value);

        HasStrength = !string.IsNullOrEmpty(value);

        if (HasStrength)
        {
            Strength = passwordService.AnalyzePasswordStrength(value);
        }
    }

    /// <summary>
    /// Re-evaluates whether the confirmation entry still matches the password.
    /// </summary>
    /// <param name="value">The new confirmation entry.</param>
    partial void OnConfirmPasswordChanged(string value)
    {
        UpdatePasswordMismatch();
    }

    /// <summary>
    /// Shows which length or spacing rule the typed password breaks, mirroring the checks of
    /// <see cref="IsPasswordValid"/>, and hides the hint once the password satisfies them.
    /// </summary>
    /// <param name="value">The new password.</param>
    private void UpdatePasswordRuleHint(string value)
    {
        PasswordRuleHint = value switch
        {
            { Length: 0 } => string.Empty,
            _ when !string.Equals(value.Trim(), value, StringComparison.Ordinal) =>
                Strings.PasswordHintSpaces,
            { Length: < PasswordConstants.MinLength } => Strings.PasswordHintTooShort,
            { Length: > PasswordConstants.MaxLength } => Strings.PasswordHintTooLong,
            _ => string.Empty,
        };

        ShowPasswordRuleHint = PasswordRuleHint.Length > 0;
    }

    /// <summary>
    /// Shows the mismatch hint once the user has typed a confirmation that differs from the password.
    /// </summary>
    private void UpdatePasswordMismatch()
    {
        ShowPasswordMismatch =
            ConfirmPassword.Length > 0
            && !string.Equals(Password, ConfirmPassword, StringComparison.Ordinal);
    }
}
