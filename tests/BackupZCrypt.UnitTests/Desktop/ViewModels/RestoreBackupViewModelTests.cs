using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Settings;
using BackupZCrypt.Desktop.ViewModels;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.UnitTests.Desktop.Support;

namespace BackupZCrypt.UnitTests.Desktop.ViewModels;

/// <summary>
/// Tests for <see cref="RestoreBackupViewModel"/>.
/// </summary>
public sealed class RestoreBackupViewModelTests
{
    private readonly PageHarness harness = new();

    [Theory]
    [InlineData("/last/backup", "", "/last/backup")]
    [InlineData("/last/backup", "/typed/backup", "/typed/backup")]
    [InlineData(null, "", "")]
    internal async Task PrefillsAnEmptyBackupFolderWithTheLastBackupLocation(string? lastBackup, string typedBackup, string expectedBackup)
    {
        this.harness.Settings.Seed(new RecentPathSettings("/last/source", lastBackup));
        var page = this.harness.RestorePage();
        page.SourcePath = typedBackup;

        await page.OnNavigatedToAsync();

        Assert.Equal(expectedBackup, page.SourcePath);
        Assert.Equal(string.Empty, page.DestinationPath);
    }

    [Fact]
    internal async Task RestoresWithTheInputsCapturedWhenStartedEvenPastWarnings()
    {
        this.harness.AnswerEveryOperationWith(
            Task.FromResult(Outcomes.AwaitingConfirmation(new LocalizableMessage(MessageCode.DestinationExistingFilesFormat, 3))),
            Task.FromResult(Outcomes.Succeeded())
        );
        var page = this.harness.RestorePage();
        PageHarness.FillValidInputs(page);
        await page.StartCommand.ExecuteAsync(null);
        page.DestinationPath = "/changed/target";

        await page.Session.ContinueAnywayCommand.ExecuteAsync(null);

        var started = new RestoreBackupRequest(PageHarness.BackupFolder, PageHarness.RestoreFolder, TestPasswords.Strong);
        Assert.Equal([started, started with { ProceedOnWarnings = true }], this.harness.RequestsOf<RestoreBackupRequest>());
        Assert.True(page.Session.ResultIsSuccess);
    }
}
