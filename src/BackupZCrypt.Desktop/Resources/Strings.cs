using System.Globalization;
using System.Resources;
using System.Runtime.CompilerServices;

namespace BackupZCrypt.Desktop.Resources;

/// <summary>
/// Strongly-typed accessor over <c>Strings.resx</c>/<c>Strings.es.resx</c>, consumable from XAML through
/// <c>{x:Static res:Strings.Key}</c>. Each property resolves the resource entry whose name matches the member.
/// </summary>
internal static class Strings
{
    /// <summary>
    /// The reader for the <c>Strings</c> resource set embedded in this assembly, shared by every accessor.
    /// </summary>
    private static readonly ResourceManager ResourceManager = new(
        "BackupZCrypt.Desktop.Resources.Strings",
        typeof(Strings).Assembly
    );

    /// <summary>
    /// Gets the application tagline.
    /// </summary>
    public static string AppTagline => Get();

    /// <summary>
    /// Gets the create-backup navigation label.
    /// </summary>
    public static string NavCreate => Get();

    /// <summary>
    /// Gets the update-backup navigation label.
    /// </summary>
    public static string NavUpdate => Get();

    /// <summary>
    /// Gets the restore-backup navigation label.
    /// </summary>
    public static string NavRestore => Get();

    /// <summary>
    /// Gets the settings navigation label.
    /// </summary>
    public static string NavSettings => Get();

    /// <summary>
    /// Gets the about navigation label.
    /// </summary>
    public static string NavAbout => Get();

    /// <summary>
    /// Gets the create-backup page title.
    /// </summary>
    public static string CreateTitle => Get();

    /// <summary>
    /// Gets the create-backup page subtitle.
    /// </summary>
    public static string CreateSubtitle => Get();

    /// <summary>
    /// Gets the update-backup page title.
    /// </summary>
    public static string UpdateTitle => Get();

    /// <summary>
    /// Gets the update-backup page subtitle.
    /// </summary>
    public static string UpdateSubtitle => Get();

    /// <summary>
    /// Gets the restore-backup page title.
    /// </summary>
    public static string RestoreTitle => Get();

    /// <summary>
    /// Gets the restore-backup page subtitle.
    /// </summary>
    public static string RestoreSubtitle => Get();

    /// <summary>
    /// Gets the settings page title.
    /// </summary>
    public static string SettingsTitle => Get();

    /// <summary>
    /// Gets the settings page subtitle.
    /// </summary>
    public static string SettingsSubtitle => Get();

    /// <summary>
    /// Gets the about page title.
    /// </summary>
    public static string AboutTitle => Get();

    /// <summary>
    /// Gets the about page subtitle.
    /// </summary>
    public static string AboutSubtitle => Get();

    /// <summary>
    /// Gets the user-manual section heading on the help page.
    /// </summary>
    public static string HelpGuideSection => Get();

    /// <summary>
    /// Gets the create-backup help title.
    /// </summary>
    public static string HelpCreateTitle => Get();

    /// <summary>
    /// Gets the create-backup help text.
    /// </summary>
    public static string HelpCreateText => Get();

    /// <summary>
    /// Gets the update-backup help title.
    /// </summary>
    public static string HelpUpdateTitle => Get();

    /// <summary>
    /// Gets the update-backup help text.
    /// </summary>
    public static string HelpUpdateText => Get();

    /// <summary>
    /// Gets the restore-backup help title.
    /// </summary>
    public static string HelpRestoreTitle => Get();

    /// <summary>
    /// Gets the restore-backup help text.
    /// </summary>
    public static string HelpRestoreText => Get();

    /// <summary>
    /// Gets the verify-backup help title.
    /// </summary>
    public static string HelpVerifyTitle => Get();

    /// <summary>
    /// Gets the verify-backup help text.
    /// </summary>
    public static string HelpVerifyText => Get();

    /// <summary>
    /// Gets the title of the help entry about configuring new backups.
    /// </summary>
    public static string HelpSettingsTitle => Get();

    /// <summary>
    /// Gets the text of the help entry about configuring new backups.
    /// </summary>
    public static string HelpSettingsText => Get();

    /// <summary>
    /// Gets the locations section heading.
    /// </summary>
    public static string SectionLocations => Get();

    /// <summary>
    /// Gets the security section heading.
    /// </summary>
    public static string SectionSecurity => Get();

    /// <summary>
    /// Gets the source field label.
    /// </summary>
    public static string SourceLabel => Get();

    /// <summary>
    /// Gets the source field hint.
    /// </summary>
    public static string SourceHint => Get();

    /// <summary>
    /// Gets the source field hint shown on the update page.
    /// </summary>
    public static string UpdateSourceHint => Get();

    /// <summary>
    /// Gets the destination field label.
    /// </summary>
    public static string DestinationLabel => Get();

    /// <summary>
    /// Gets the destination field hint.
    /// </summary>
    public static string DestinationHint => Get();

    /// <summary>
    /// Gets the backup field label.
    /// </summary>
    public static string BackupLabel => Get();

    /// <summary>
    /// Gets the backup field hint.
    /// </summary>
    public static string BackupHint => Get();

    /// <summary>
    /// Gets the destination field hint shown on the restore page.
    /// </summary>
    public static string RestoreDestinationHint => Get();

    /// <summary>
    /// Gets the encryption field label.
    /// </summary>
    public static string EncryptionLabel => Get();

    /// <summary>
    /// Gets the key-derivation field label.
    /// </summary>
    public static string KeyDerivationLabel => Get();

    /// <summary>
    /// Gets the compression field label.
    /// </summary>
    public static string CompressionLabel => Get();

    /// <summary>
    /// Gets the explanation of what encryption protects and what to weigh when choosing an option, shown
    /// above the encryption algorithms on the help page.
    /// </summary>
    public static string EncryptionIntro => Get();

    /// <summary>
    /// Gets the explanation of the two steps of key derivation and what to weigh when choosing the
    /// password-based function, shown above the key-derivation algorithms on the help page.
    /// </summary>
    public static string KeyDerivationIntro => Get();

    /// <summary>
    /// Gets the explanation of what compression does and what its options trade off, shown above the
    /// compression options on the help page.
    /// </summary>
    public static string CompressionIntro => Get();

    /// <summary>
    /// Gets the short summary of what encryption does, shown above the encryption options on the settings
    /// page.
    /// </summary>
    public static string EncryptionSummary => Get();

    /// <summary>
    /// Gets the short summary of what key derivation does, shown above the key-derivation options on the
    /// settings page.
    /// </summary>
    public static string KeyDerivationSummary => Get();

    /// <summary>
    /// Gets the short summary of what compression does, shown above the compression options on the
    /// settings page.
    /// </summary>
    public static string CompressionSummary => Get();

    /// <summary>
    /// Gets the display name for the "no compression" option.
    /// </summary>
    public static string NoneCompressionName => Get();

    /// <summary>
    /// Gets the short summary for the "no compression" option.
    /// </summary>
    public static string NoneCompressionSummary => Get();

    /// <summary>
    /// Gets the description for the "no compression" option.
    /// </summary>
    public static string NoneCompressionDescription => Get();

    /// <summary>
    /// Gets the password field label.
    /// </summary>
    public static string PasswordLabel => Get();

    /// <summary>
    /// Gets the password field hint shown when creating a backup (a new password).
    /// </summary>
    public static string PasswordHint => Get();

    /// <summary>
    /// Gets the password field hint shown when opening an existing backup (its current password).
    /// </summary>
    public static string BackupPasswordHint => Get();

    /// <summary>
    /// Gets the confirm-password field label.
    /// </summary>
    public static string ConfirmPasswordLabel => Get();

    /// <summary>
    /// Gets the confirm-password field hint.
    /// </summary>
    public static string ConfirmPasswordHint => Get();

    /// <summary>
    /// Gets the inline error shown when the password confirmation does not match.
    /// </summary>
    public static string PasswordMismatch => Get();

    /// <summary>
    /// Gets the reveal-password toggle tooltip.
    /// </summary>
    public static string RevealPasswordTooltip => Get();

    /// <summary>
    /// Gets the generate-password button tooltip.
    /// </summary>
    public static string GenerateButton => Get();

    /// <summary>
    /// Gets the start-backup button text.
    /// </summary>
    public static string StartBackup => Get();

    /// <summary>
    /// Gets the start-update button text.
    /// </summary>
    public static string StartUpdate => Get();

    /// <summary>
    /// Gets the start-restore button text.
    /// </summary>
    public static string StartRestore => Get();

    /// <summary>
    /// Gets the cancel button text.
    /// </summary>
    public static string CancelButton => Get();

    /// <summary>
    /// Gets the close button text.
    /// </summary>
    public static string CloseButton => Get();

    /// <summary>
    /// Gets the operation-in-progress dialog heading.
    /// </summary>
    public static string ProgressTitle => Get();

    /// <summary>
    /// Gets the format string for processed/total file progress.
    /// </summary>
    public static string ProgressFilesFormat => Get();

    /// <summary>
    /// Gets the format string for elapsed time.
    /// </summary>
    public static string ElapsedFormat => Get();

    /// <summary>
    /// Gets the message describing a missing backup.
    /// </summary>
    public static string DetectMissing => Get();

    /// <summary>
    /// Gets the message confirming that an encrypted backup was found at the selected location.
    /// </summary>
    public static string DetectFound => Get();

    /// <summary>
    /// Gets the message shown when the selected backup folder does not exist.
    /// </summary>
    public static string DetectPathNotFound => Get();

    /// <summary>
    /// Gets the message shown when a file was selected instead of the backup folder.
    /// </summary>
    public static string DetectNotADirectory => Get();

    /// <summary>
    /// Gets the message shown when the backup's manifest is damaged or incomplete.
    /// </summary>
    public static string DetectDamaged => Get();

    /// <summary>
    /// Gets the message shown when the backup uses a format or an algorithm this version does not support.
    /// </summary>
    public static string DetectUnsupported => Get();

    /// <summary>
    /// Gets the message shown when the backup's manifest exists but cannot be read, usually because another
    /// program is using it.
    /// </summary>
    public static string DetectUnreadable => Get();

    /// <summary>
    /// Gets the hint shown while the password is shorter than the minimum length.
    /// </summary>
    public static string PasswordHintTooShort => Get();

    /// <summary>
    /// Gets the hint shown while the password is longer than the maximum length.
    /// </summary>
    public static string PasswordHintTooLong => Get();

    /// <summary>
    /// Gets the hint shown while the password starts or ends with a space.
    /// </summary>
    public static string PasswordHintSpaces => Get();

    /// <summary>
    /// Gets the tooltip of the copy-password button, which says how long the clipboard keeps it.
    /// </summary>
    public static string CopyPasswordTooltip => Get();

    /// <summary>
    /// Gets the hint shown when the password could not be copied to the clipboard.
    /// </summary>
    public static string CopyPasswordFailed => Get();

    /// <summary>
    /// Gets the entry of the menu of a text box that cuts the selected text.
    /// </summary>
    public static string TextMenuCut => Get();

    /// <summary>
    /// Gets the entry of the menu of a text box that copies the selected text.
    /// </summary>
    public static string TextMenuCopy => Get();

    /// <summary>
    /// Gets the entry of the menu of a text box that pastes the text of the clipboard.
    /// </summary>
    public static string TextMenuPaste => Get();

    /// <summary>
    /// Gets the entry of the menu of a scroll bar that moves the view to where the user clicked.
    /// </summary>
    public static string ScrollMenuHere => Get();

    /// <summary>
    /// Gets the entry of the menu of a scroll bar that moves the view to the start.
    /// </summary>
    public static string ScrollMenuTop => Get();

    /// <summary>
    /// Gets the entry of the menu of a scroll bar that moves the view to the end.
    /// </summary>
    public static string ScrollMenuBottom => Get();

    /// <summary>
    /// Gets the entry of the menu of a scroll bar that moves the view up by a page.
    /// </summary>
    public static string ScrollMenuPageUp => Get();

    /// <summary>
    /// Gets the entry of the menu of a scroll bar that moves the view down by a page.
    /// </summary>
    public static string ScrollMenuPageDown => Get();

    /// <summary>
    /// Gets the entry of the menu of a scroll bar that moves the view up by a line.
    /// </summary>
    public static string ScrollMenuUp => Get();

    /// <summary>
    /// Gets the entry of the menu of a scroll bar that moves the view down by a line.
    /// </summary>
    public static string ScrollMenuDown => Get();

    /// <summary>
    /// Gets the heading of the help section about deduplication.
    /// </summary>
    public static string DeduplicationSection => Get();

    /// <summary>
    /// Gets the introduction of the help section about deduplication: what it stores once and when it applies.
    /// </summary>
    public static string DeduplicationIntro => Get();

    /// <summary>
    /// Gets the title of the help entry about how files are split into chunks.
    /// </summary>
    public static string ChunkingName => Get();

    /// <summary>
    /// Gets the text of the help entry about content-defined chunking and the chunk sizes.
    /// </summary>
    public static string ChunkingDescription => Get();

    /// <summary>
    /// Gets the title of the help entry about the hash that identifies a chunk.
    /// </summary>
    public static string ChunkHashName => Get();

    /// <summary>
    /// Gets the text of the help entry about the keyed hash that identifies a chunk.
    /// </summary>
    public static string ChunkHashDescription => Get();

    /// <summary>
    /// Gets the heading of the password breach check section on the settings page and the help page.
    /// </summary>
    public static string BreachCheckSection => Get();

    /// <summary>
    /// Gets the short summary of the password breach check shown on the settings page.
    /// </summary>
    public static string BreachCheckSummary => Get();

    /// <summary>
    /// Gets the detailed description of the password breach check shown on the help page: what is sent,
    /// what happens when the service does not respond, and when to turn the check off.
    /// </summary>
    public static string BreachCheckDescription => Get();

    /// <summary>
    /// Gets the label of the check box that turns the password breach check on or off.
    /// </summary>
    public static string BreachCheckLabel => Get();

    /// <summary>
    /// Gets the warnings panel title.
    /// </summary>
    public static string WarningsTitle => Get();

    /// <summary>
    /// Gets the "continue anyway" button text.
    /// </summary>
    public static string ContinueAnyway => Get();

    /// <summary>
    /// Gets the text of the button that closes the warnings without running the operation.
    /// </summary>
    public static string DismissButton => Get();

    /// <summary>
    /// Gets the title shown when an operation succeeds.
    /// </summary>
    public static string ResultSuccessTitle => Get();

    /// <summary>
    /// Gets the title shown when an operation completes with errors.
    /// </summary>
    public static string ResultPartialTitle => Get();

    /// <summary>
    /// Gets the title shown when an operation fails.
    /// </summary>
    public static string ResultErrorTitle => Get();

    /// <summary>
    /// Gets the title shown when an operation is cancelled.
    /// </summary>
    public static string ResultCancelled => Get();

    /// <summary>
    /// Gets the format string for the processed/total files result.
    /// </summary>
    public static string ResultFilesFormat => Get();

    /// <summary>
    /// Gets the format string for the result duration.
    /// </summary>
    public static string ResultDurationFormat => Get();

    /// <summary>
    /// Gets the format string for the result size.
    /// </summary>
    public static string ResultSizeFormat => Get();

    /// <summary>
    /// Gets the format string summarizing the files an update kept and removed.
    /// </summary>
    public static string ResultUpdateDetailsFormat => Get();

    /// <summary>
    /// Gets the result line shown when an update found nothing to change.
    /// </summary>
    public static string ResultNoChanges => Get();

    /// <summary>
    /// Gets the separator placed between the items of an inline list, such as a sample of paths.
    /// </summary>
    public static string ListSeparator => Get();

    /// <summary>
    /// Gets the entry that closes an inline list when more items were left out.
    /// </summary>
    public static string ListMore => Get();

    /// <summary>
    /// Gets the message shown when the settings could not be written.
    /// </summary>
    public static string SettingsSaveFailed => Get();

    /// <summary>
    /// Gets the note shown while the settings page holds changes that have not been saved.
    /// </summary>
    public static string SettingsUnsavedChanges => Get();

    /// <summary>
    /// Gets the language field label.
    /// </summary>
    public static string LanguageLabel => Get();

    /// <summary>
    /// Gets the display text for the system-default language option.
    /// </summary>
    public static string LanguageSystemDefault => Get();

    /// <summary>
    /// Gets the note telling the user a restart is needed to apply a language change.
    /// </summary>
    public static string LanguageRestartNote => Get();

    /// <summary>
    /// Gets the save button text.
    /// </summary>
    public static string SaveButton => Get();

    /// <summary>
    /// Gets the "settings saved" notice.
    /// </summary>
    public static string SettingsSavedNotice => Get();

    /// <summary>
    /// Gets the settings-file path label.
    /// </summary>
    public static string SettingsFileLabel => Get();

    /// <summary>
    /// Gets the format string for the application version caption.
    /// </summary>
    public static string VersionFormat => Get();

    /// <summary>
    /// Gets the folder-picker dialog title.
    /// </summary>
    public static string PickFolderTitle => Get();

    /// <summary>
    /// Gets the minimize-window tooltip.
    /// </summary>
    public static string WindowMinimize => Get();

    /// <summary>
    /// Gets the maximize-window tooltip.
    /// </summary>
    public static string WindowMaximize => Get();

    /// <summary>
    /// Gets the tooltip the maximize-window button shows while the window is maximized.
    /// </summary>
    public static string WindowRestore => Get();

    /// <summary>
    /// Gets the close-window tooltip.
    /// </summary>
    public static string WindowClose => Get();

    /// <summary>
    /// Gets the AEGIS-256 display name. Resolved by <c>AlgorithmMetadataProvider</c> from the
    /// <c>EncryptionAlgorithm</c> value.
    /// </summary>
    public static string Aegis256DisplayName => Get();

    /// <summary>
    /// Gets the AEGIS-256 description.
    /// </summary>
    public static string Aegis256Description => Get();

    /// <summary>
    /// Gets the AEGIS-256 short summary.
    /// </summary>
    public static string Aegis256Summary => Get();

    /// <summary>
    /// Gets the XChaCha20-Poly1305 display name.
    /// </summary>
    public static string XChaCha20Poly1305DisplayName => Get();

    /// <summary>
    /// Gets the XChaCha20-Poly1305 description.
    /// </summary>
    public static string XChaCha20Poly1305Description => Get();

    /// <summary>
    /// Gets the XChaCha20-Poly1305 short summary.
    /// </summary>
    public static string XChaCha20Poly1305Summary => Get();

    /// <summary>
    /// Gets the Argon2id display name.
    /// </summary>
    public static string Argon2idDisplayName => Get();

    /// <summary>
    /// Gets the Argon2id description.
    /// </summary>
    public static string Argon2idDescription => Get();

    /// <summary>
    /// Gets the Argon2id short summary.
    /// </summary>
    public static string Argon2idSummary => Get();

    /// <summary>
    /// Gets the Scrypt display name.
    /// </summary>
    public static string ScryptDisplayName => Get();

    /// <summary>
    /// Gets the Scrypt description.
    /// </summary>
    public static string ScryptDescription => Get();

    /// <summary>
    /// Gets the Scrypt short summary.
    /// </summary>
    public static string ScryptSummary => Get();

    /// <summary>
    /// Gets the HKDF-SHA256 display name.
    /// </summary>
    public static string HkdfSha256DisplayName => Get();

    /// <summary>
    /// Gets the HKDF-SHA256 short summary, shown on the help page only because it is not an option.
    /// </summary>
    public static string HkdfSha256Summary => Get();

    /// <summary>
    /// Gets the HKDF-SHA256 description, which sets it apart from the password-based functions.
    /// </summary>
    public static string HkdfSha256Description => Get();

    /// <summary>
    /// Gets the display name for the "full compression" option, which compresses every chunk.
    /// </summary>
    public static string FullCompressionName => Get();

    /// <summary>
    /// Gets the short summary for the "full compression" option.
    /// </summary>
    public static string FullCompressionSummary => Get();

    /// <summary>
    /// Gets the description for the "full compression" option.
    /// </summary>
    public static string FullCompressionDescription => Get();

    /// <summary>
    /// Gets the display name for the "automatic compression" option, which compresses every file
    /// except those whose extension names a format that is already compressed.
    /// </summary>
    public static string AutomaticCompressionName => Get();

    /// <summary>
    /// Gets the short summary for the "automatic compression" option.
    /// </summary>
    public static string AutomaticCompressionSummary => Get();

    /// <summary>
    /// Gets the description for the "automatic compression" option.
    /// </summary>
    public static string AutomaticCompressionDescription => Get();

    /// <summary>
    /// Gets the verify-backup navigation label.
    /// </summary>
    public static string NavVerify => Get();

    /// <summary>
    /// Gets the verify-backup page title.
    /// </summary>
    public static string VerifyTitle => Get();

    /// <summary>
    /// Gets the verify-backup page subtitle.
    /// </summary>
    public static string VerifySubtitle => Get();

    /// <summary>
    /// Gets the verify-backup start button text.
    /// </summary>
    public static string StartVerify => Get();

    /// <summary>
    /// Gets the result title shown when a backup passes verification intact.
    /// </summary>
    public static string VerifySuccessTitle => Get();

    /// <summary>
    /// Gets the result title shown when some files fail verification.
    /// </summary>
    public static string VerifyPartialTitle => Get();

    /// <summary>
    /// Gets the result title shown when a backup could not be verified at all.
    /// </summary>
    public static string VerifyFailureTitle => Get();

    /// <summary>
    /// Resolves the resource entry named after the calling property for the current UI culture.
    /// </summary>
    /// <param name="name">The resource key, supplied automatically from the calling member's name.</param>
    /// <returns>The localized string, or the key itself when no matching resource exists.</returns>
    private static string Get([CallerMemberName] string name = "")
    {
        return ResourceManager.GetString(name, CultureInfo.CurrentUICulture) ?? name;
    }

    /// <summary>
    /// Dynamically resolves a resource string by its key, used for <c>MessageCode</c>-keyed strings
    /// looked up by enum member name by <c>MessageLocalizer</c>.
    /// </summary>
    /// <param name="key">The resource key, typically a <c>MessageCode</c> member name.</param>
    /// <returns>The localized string, or the key itself when no matching resource exists.</returns>
    internal static string GetByKey(string key)
    {
        return ResourceManager.GetString(key, CultureInfo.CurrentUICulture) ?? key;
    }
}
