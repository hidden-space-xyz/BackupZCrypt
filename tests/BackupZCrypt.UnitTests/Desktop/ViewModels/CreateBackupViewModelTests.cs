using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Passwords;
using BackupZCrypt.Application.Settings;
using BackupZCrypt.Desktop.Resources;
using BackupZCrypt.Desktop.ViewModels;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.UnitTests.Desktop.Support;

using NSubstitute;

namespace BackupZCrypt.UnitTests.Desktop.ViewModels;

/// <summary>
/// Tests for <see cref="CreateBackupViewModel"/>.
/// </summary>
public sealed class CreateBackupViewModelTests
{
    private const PasswordGenerationOptions EveryCharacterClass =
        PasswordGenerationOptions.IncludeUppercase
        | PasswordGenerationOptions.IncludeLowercase
        | PasswordGenerationOptions.IncludeNumbers
        | PasswordGenerationOptions.IncludeSpecialCharacters;

    private readonly PageHarness harness = new();

    /// <summary>
    /// Gets passwords paired with the resource key of the rule hint each one shows, empty when none.
    /// </summary>
    public static TheoryData<string, string> PasswordRuleCases => new()
    {
        { string.Empty, string.Empty },
        { "1234567", nameof(Strings.PasswordHintTooShort) },
        { "12345678", string.Empty },
        { new string('x', PasswordConstants.MaxLength), string.Empty },
        { new string('x', PasswordConstants.MaxLength + 1), nameof(Strings.PasswordHintTooLong) },
        { " leading-space", nameof(Strings.PasswordHintSpaces) },
        { "trailing-space ", nameof(Strings.PasswordHintSpaces) },
        { "\ttabbed-password", nameof(Strings.PasswordHintSpaces) },
        { " short", nameof(Strings.PasswordHintSpaces) },
        { "inner spaces are fine", string.Empty },
    };

    /// <summary>
    /// Gets inputs paired with whether they let a backup start.
    /// </summary>
    public static TheoryData<string, string, string, string, bool> StartCases => new()
    {
        { PageHarness.SourceFolder, PageHarness.BackupFolder, "12345678", "12345678", true },
        { PageHarness.SourceFolder, PageHarness.BackupFolder, new string('x', PasswordConstants.MaxLength), new string('x', PasswordConstants.MaxLength), true },
        { string.Empty, PageHarness.BackupFolder, "12345678", "12345678", false },
        { "   ", PageHarness.BackupFolder, "12345678", "12345678", false },
        { PageHarness.SourceFolder, string.Empty, "12345678", "12345678", false },
        { PageHarness.SourceFolder, " ", "12345678", "12345678", false },
        { PageHarness.SourceFolder, PageHarness.BackupFolder, "1234567", "1234567", false },
        { PageHarness.SourceFolder, PageHarness.BackupFolder, new string('x', PasswordConstants.MaxLength + 1), new string('x', PasswordConstants.MaxLength + 1), false },
        { PageHarness.SourceFolder, PageHarness.BackupFolder, "password1 ", "password1 ", false },
        { PageHarness.SourceFolder, PageHarness.BackupFolder, "Password1", "password1", false },
        { PageHarness.SourceFolder, PageHarness.BackupFolder, "Password1", string.Empty, false },
    };

    [Theory]
    [MemberData(nameof(PasswordRuleCases))]
    internal void ExplainsWhichRuleThePasswordBreaks(string password, string hintKey)
    {
        var page = this.harness.CreatePage();

        page.Password = password;

        var expected = hintKey.Length is 0 ? string.Empty : Strings.GetByKey(hintKey);
        Assert.Equal(expected, page.PasswordRuleHint);
        Assert.Equal(expected.Length > 0, page.ShowPasswordRuleHint);
    }

    [Fact]
    internal void HidesTheRuleHintOnceThePasswordIsFixed()
    {
        var page = this.harness.CreatePage();
        page.Password = "short";

        page.Password = "long enough";

        Assert.Equal(string.Empty, page.PasswordRuleHint);
        Assert.False(page.ShowPasswordRuleHint);
    }

    [Theory]
    [MemberData(nameof(StartCases))]
    internal void StartsOnlyWithBothFoldersAndAValidConfirmedPassword(
        string source,
        string destination,
        string password,
        string confirmation,
        bool canStart
    )
    {
        var page = this.harness.CreatePage();

        page.SourcePath = source;
        page.DestinationPath = destination;
        page.Password = password;
        page.ConfirmPassword = confirmation;

        Assert.Equal(canStart, page.StartCommand.CanExecute(null));
    }

    [Fact]
    internal void LetsTheStartButtonReactToEveryInput()
    {
        var page = this.harness.CreatePage();
        var startChanges = new CanExecuteChangedCounter(page.StartCommand);
        List<int> counts = [];

        page.SourcePath = PageHarness.SourceFolder;
        counts.Add(startChanges.Count);
        page.DestinationPath = PageHarness.BackupFolder;
        counts.Add(startChanges.Count);
        page.Password = TestPasswords.Strong;
        counts.Add(startChanges.Count);

        Assert.False(page.StartCommand.CanExecute(null));

        page.ConfirmPassword = TestPasswords.Strong;
        counts.Add(startChanges.Count);

        Assert.True(page.StartCommand.CanExecute(null));
        Assert.Equal(counts.Order(), counts);
        Assert.Equal(4, counts.Distinct().Count());
        Assert.True(counts[0] > 0);
    }

    [Theory]
    [InlineData("Password1", "", false)]
    [InlineData("Password1", "Password", true)]
    [InlineData("Password1", "password1", true)]
    [InlineData("Password1", "Password1", false)]
    internal void FlagsAConfirmationThatDiffersFromThePassword(string password, string confirmation, bool mismatch)
    {
        var page = this.harness.CreatePage();

        page.Password = password;
        page.ConfirmPassword = confirmation;

        Assert.Equal(mismatch, page.ShowPasswordMismatch);
    }

    [Fact]
    internal void ReevaluatesTheMismatchWhenThePasswordChangesAfterTheConfirmation()
    {
        var page = this.harness.CreatePage();
        page.ConfirmPassword = TestPasswords.Strong;

        page.Password = TestPasswords.OtherStrong;

        Assert.True(page.ShowPasswordMismatch);

        page.Password = TestPasswords.Strong;

        Assert.False(page.ShowPasswordMismatch);
    }

    [Fact]
    internal void RatesEveryNonEmptyPasswordAndHidesTheMeterForAnEmptyOne()
    {
        this.harness.Passwords.AnalyzePasswordStrength(TestPasswords.Weak).Returns(PasswordStrength.Weak);
        this.harness.Passwords.AnalyzePasswordStrength(TestPasswords.Strong).Returns(PasswordStrength.Strong);
        var page = this.harness.CreatePage();

        Assert.False(page.HasStrength);

        page.Password = TestPasswords.Weak;

        Assert.True(page.HasStrength);
        Assert.Equal(PasswordStrength.Weak, page.Strength);

        page.Password = TestPasswords.Strong;

        Assert.Equal(PasswordStrength.Strong, page.Strength);

        page.Password = string.Empty;

        Assert.False(page.HasStrength);
        this.harness.Passwords.DidNotReceive().AnalyzePasswordStrength(string.Empty);
    }

    [Fact]
    internal void FillsBothFieldsWithAGeneratedPasswordAndKeepsItMasked()
    {
        const string Generated = "Gen3rated-Passw0rd-With-Every-Character-Class-#50!";
        this.harness.Passwords.GeneratePassword(50, EveryCharacterClass).Returns(Generated);
        var page = this.harness.CreatePage();
        page.SourcePath = PageHarness.SourceFolder;
        page.DestinationPath = PageHarness.BackupFolder;
        page.ConfirmPassword = "an earlier attempt";
        page.RevealPassword = true;

        page.GeneratePasswordCommand.Execute(null);

        Assert.Equal(Generated, page.Password);
        Assert.Equal(Generated, page.ConfirmPassword);
        Assert.False(page.RevealPassword);
        Assert.False(page.ShowPasswordMismatch);
        Assert.False(page.ShowPasswordRuleHint);
        Assert.True(page.StartCommand.CanExecute(null));
        this.harness.Passwords.Received(1).GeneratePassword(Arg.Any<int>(), Arg.Any<PasswordGenerationOptions>());
    }

    [Fact]
    internal async Task CopiesThePasswordAsASecretTheClipboardClearsLater()
    {
        var page = this.harness.CreatePage();
        var copyChanges = new CanExecuteChangedCounter(page.CopyPasswordCommand);

        Assert.False(page.CopyPasswordCommand.CanExecute(null));

        page.Password = TestPasswords.Strong;

        Assert.True(copyChanges.Count > 0);
        Assert.True(page.CopyPasswordCommand.CanExecute(null));

        await page.CopyPasswordCommand.ExecuteAsync(null);

        Assert.Equal([TestPasswords.Strong], this.harness.Clipboard.Writes);
    }

    [Theory]
    [InlineData(TestPasswords.Strong, "")]
    [InlineData("short", nameof(Strings.PasswordHintTooShort))]
    internal async Task SaysThatThePasswordWasNotCopiedUntilItIs(string password, string ruleHintKey)
    {
        var ruleHint = ruleHintKey.Length is 0 ? string.Empty : Strings.GetByKey(ruleHintKey);
        var page = this.harness.CreatePage();
        page.Password = password;
        this.harness.Clipboard.IsBusy = true;

        await page.CopyPasswordCommand.ExecuteAsync(null);

        Assert.Equal((Strings.CopyPasswordFailed, true), (page.PasswordRuleHint, page.ShowPasswordRuleHint));
        Assert.Empty(this.harness.Clipboard.Writes);

        this.harness.Clipboard.IsBusy = false;
        await page.CopyPasswordCommand.ExecuteAsync(null);

        Assert.Equal((ruleHint, ruleHint.Length > 0), (page.PasswordRuleHint, page.ShowPasswordRuleHint));
        Assert.Equal([password], this.harness.Clipboard.Writes);
    }

    [Fact]
    internal async Task ForgetsAFailedCopyOnceThePasswordChanges()
    {
        var page = this.harness.CreatePage();
        page.Password = TestPasswords.Strong;
        this.harness.Clipboard.IsBusy = true;
        await page.CopyPasswordCommand.ExecuteAsync(null);
        Assert.True(page.ShowPasswordRuleHint);

        page.Password = string.Empty;

        Assert.Equal((string.Empty, false), (page.PasswordRuleHint, page.ShowPasswordRuleHint));
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, KeyDerivationAlgorithm.Scrypt, CompressionMode.Full, false, "XChaCha20-Poly1305", "Scrypt", "Full")]
    [InlineData(EncryptionAlgorithm.Aegis256, KeyDerivationAlgorithm.Argon2id, CompressionMode.None, true, "AEGIS-256", "Argon2id", "None")]
    internal async Task ShowsAndUsesTheSavedSettingsForNewBackups(
        EncryptionAlgorithm encryption,
        KeyDerivationAlgorithm keyDerivation,
        CompressionMode compression,
        bool checkPasswordBreach,
        string encryptionName,
        string keyDerivationName,
        string compressionName
    )
    {
        this.harness.Settings.Seed(new BackupCreationSettings(encryption, keyDerivation, compression, checkPasswordBreach));
        this.harness.AnswerEveryOperationWith(Task.FromResult(Outcomes.Succeeded()));
        var page = this.harness.CreatePage();
        var changes = new PropertyChangedRecorder(page);

        await page.OnNavigatedToAsync();

        Assert.Equal(encryptionName, page.EncryptionName);
        Assert.Equal(keyDerivationName, page.KeyDerivationName);
        Assert.Equal(compressionName, page.CompressionName);
        Assert.Contains(nameof(CreateBackupViewModel.EncryptionName), changes.Names);
        Assert.Contains(nameof(CreateBackupViewModel.KeyDerivationName), changes.Names);
        Assert.Contains(nameof(CreateBackupViewModel.CompressionName), changes.Names);

        PageHarness.FillValidInputs(page);
        await page.StartCommand.ExecuteAsync(null);

        var expected = new CreateBackupRequest(
            PageHarness.SourceFolder,
            PageHarness.BackupFolder,
            TestPasswords.Strong,
            TestPasswords.Strong,
            encryption,
            keyDerivation,
            compression,
            ProceedOnWarnings: false,
            CheckPasswordBreach: checkPasswordBreach
        );
        Assert.Equal([expected], this.harness.RequestsOf<CreateBackupRequest>());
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
            new BackupCreationSettings(EncryptionAlgorithm.Aegis256, KeyDerivationAlgorithm.Scrypt, CompressionMode.Full)
        );
        var page = this.harness.CreatePage();

        await page.OnNavigatedToAsync();

        Assert.Equal("XChaCha20-Poly1305", page.EncryptionName);
        Assert.Equal("Argon2id", page.KeyDerivationName);
        Assert.Equal("Automatic", page.CompressionName);
    }

    [Fact]
    internal async Task KeepsTheSettingsOfARunningBackupWhenThePageIsShownAgain()
    {
        var outcome = new TaskCompletionSource<Result<BackupOutcome>>(TaskCreationOptions.RunContinuationsAsynchronously);
        this.harness.AnswerEveryOperationWith(outcome.Task);
        this.harness.Settings.Seed(
            new BackupCreationSettings(EncryptionAlgorithm.Aegis256, KeyDerivationAlgorithm.Argon2id, CompressionMode.None)
        );
        var page = this.harness.CreatePage();
        await page.OnNavigatedToAsync();
        PageHarness.FillValidInputs(page);
        var running = page.StartCommand.ExecuteAsync(null);
        this.harness.Settings.Seed(
            new BackupCreationSettings(EncryptionAlgorithm.XChaCha20Poly1305, KeyDerivationAlgorithm.Scrypt, CompressionMode.Full)
        );

        await page.OnNavigatedToAsync();

        Assert.Equal("AEGIS-256", page.EncryptionName);
        Assert.Equal("Argon2id", page.KeyDerivationName);
        Assert.Equal("None", page.CompressionName);

        outcome.SetResult(Outcomes.Succeeded());
        await running;
        await page.OnNavigatedToAsync();

        Assert.Equal("XChaCha20-Poly1305", page.EncryptionName);
        Assert.Equal("Scrypt", page.KeyDerivationName);
        Assert.Equal("Full", page.CompressionName);
    }

    [Theory]
    [InlineData("/last/source", "", "/last/source")]
    [InlineData("/last/source", "  ", "/last/source")]
    [InlineData("/last/source", "/typed", "/typed")]
    [InlineData(null, "", "")]
    internal async Task PrefillsOnlyAnEmptySourceWithTheLastBackedUpFolder(string? lastSource, string typedSource, string expectedSource)
    {
        this.harness.Settings.Seed(new RecentPathSettings(lastSource, "/last/backup"));
        var page = this.harness.CreatePage();
        page.SourcePath = typedSource;

        await page.OnNavigatedToAsync();

        Assert.Equal(expectedSource, page.SourcePath);
        Assert.Equal(string.Empty, page.DestinationPath);
    }

    [Fact]
    internal async Task ContinuesPastWarningsWithTheInputsCapturedWhenTheBackupStarted()
    {
        this.harness.AnswerEveryOperationWith(
            Task.FromResult(Outcomes.AwaitingConfirmation(new LocalizableMessage(MessageCode.WeakPasswordWarning))),
            Task.FromResult(Outcomes.Succeeded())
        );
        this.harness.Settings.Seed(
            new BackupCreationSettings(EncryptionAlgorithm.XChaCha20Poly1305, KeyDerivationAlgorithm.Scrypt, CompressionMode.Full, CheckPasswordBreach: true)
        );
        var page = this.harness.CreatePage();
        await page.OnNavigatedToAsync();
        PageHarness.FillValidInputs(page);
        await page.StartCommand.ExecuteAsync(null);
        page.SourcePath = "/changed/source";
        page.Password = TestPasswords.OtherStrong;
        page.ConfirmPassword = TestPasswords.OtherStrong;

        await page.Session.ContinueAnywayCommand.ExecuteAsync(null);

        var started = new CreateBackupRequest(
            PageHarness.SourceFolder,
            PageHarness.BackupFolder,
            TestPasswords.Strong,
            TestPasswords.Strong,
            EncryptionAlgorithm.XChaCha20Poly1305,
            KeyDerivationAlgorithm.Scrypt,
            CompressionMode.Full,
            ProceedOnWarnings: false,
            CheckPasswordBreach: true
        );
        Assert.Equal([started, started with { ProceedOnWarnings = true }], this.harness.RequestsOf<CreateBackupRequest>());
        Assert.Equal(string.Empty, page.Password);
        Assert.Equal(string.Empty, page.ConfirmPassword);
    }
}
