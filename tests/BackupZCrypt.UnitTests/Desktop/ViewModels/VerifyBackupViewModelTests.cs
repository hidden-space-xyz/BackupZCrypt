using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Settings;
using BackupZCrypt.Desktop.ViewModels;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.UnitTests.Desktop.Support;

namespace BackupZCrypt.UnitTests.Desktop.ViewModels;

/// <summary>
/// Tests for <see cref="VerifyBackupViewModel"/>.
/// </summary>
public sealed class VerifyBackupViewModelTests
{
    private readonly PageHarness harness = new();

    [Theory]
    [InlineData("/last/backup", "", "/last/backup")]
    [InlineData("/last/backup", "/typed/backup", "/typed/backup")]
    [InlineData(null, "", "")]
    internal async Task PrefillsAnEmptyBackupFolderWithTheLastBackupLocation(string? lastBackup, string typedBackup, string expectedBackup)
    {
        this.harness.Settings.Seed(new RecentPathSettings("/last/source", lastBackup));
        var page = this.harness.VerifyPage();
        page.SourcePath = typedBackup;

        await page.OnNavigatedToAsync();

        Assert.Equal(expectedBackup, page.SourcePath);
    }

    [Fact]
    internal async Task VerifiesTheBackupWithThePasswordCapturedWhenStarted()
    {
        var outcome = new TaskCompletionSource<Result<BackupOutcome>>(TaskCreationOptions.RunContinuationsAsynchronously);
        this.harness.AnswerEveryOperationWith(outcome.Task);
        var page = this.harness.VerifyPage();
        PageHarness.FillValidInputs(page);
        var running = page.StartCommand.ExecuteAsync(null);
        page.Password = TestPasswords.OtherStrong;

        outcome.SetResult(Outcomes.Succeeded());
        await running;

        Assert.Equal([new VerifyBackupRequest(PageHarness.BackupFolder, TestPasswords.Strong)], this.harness.RequestsOf<VerifyBackupRequest>());
    }

    [Fact]
    internal async Task RepeatsTheSameVerificationWhenContinuedPastWarnings()
    {
        this.harness.AnswerEveryOperationWith(
            Task.FromResult(Outcomes.AwaitingConfirmation(new LocalizableMessage(MessageCode.FatFileSystemWarning))),
            Task.FromResult(Outcomes.Succeeded())
        );
        var page = this.harness.VerifyPage();
        PageHarness.FillValidInputs(page);
        await page.StartCommand.ExecuteAsync(null);

        await page.Session.ContinueAnywayCommand.ExecuteAsync(null);

        var request = new VerifyBackupRequest(PageHarness.BackupFolder, TestPasswords.Strong);
        Assert.Equal([request, request], this.harness.RequestsOf<VerifyBackupRequest>());
    }
}
