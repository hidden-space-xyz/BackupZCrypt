using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Settings;
using BackupZCrypt.Desktop.ViewModels;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.UnitTests.Desktop.Support;

namespace BackupZCrypt.UnitTests.Desktop.ViewModels;

/// <summary>
/// Tests for <see cref="UpdateBackupViewModel"/>.
/// </summary>
public sealed class UpdateBackupViewModelTests
{
    private readonly PageHarness harness = new();

    [Theory]
    [InlineData("/last/source", "/last/backup", "", "", "/last/source", "/last/backup")]
    [InlineData("/last/source", "/last/backup", "/typed/source", " ", "/typed/source", "/last/backup")]
    [InlineData("/last/source", "/last/backup", "", "/typed/backup", "/last/source", "/typed/backup")]
    [InlineData(null, null, "", "", "", "")]
    internal async Task PrefillsEmptyFoldersWithTheLastSourceAndBackup(
        string? lastSource,
        string? lastBackup,
        string typedSource,
        string typedBackup,
        string expectedSource,
        string expectedBackup
    )
    {
        this.harness.Settings.Seed(new RecentPathSettings(lastSource, lastBackup));
        var page = this.harness.UpdatePage();
        page.SourcePath = typedSource;
        page.DestinationPath = typedBackup;

        await page.OnNavigatedToAsync();

        Assert.Equal(expectedSource, page.SourcePath);
        Assert.Equal(expectedBackup, page.DestinationPath);
    }

    [Fact]
    internal async Task UpdatesTheBackupWithTheInputsCapturedWhenStartedEvenPastWarnings()
    {
        this.harness.AnswerEveryOperationWith(
            Task.FromResult(Outcomes.AwaitingConfirmation(new LocalizableMessage(MessageCode.UpdateSourceMismatchFormat, 12))),
            Task.FromResult(Outcomes.Succeeded())
        );
        var page = this.harness.UpdatePage();
        PageHarness.FillValidInputs(page);
        await page.StartCommand.ExecuteAsync(null);
        page.SourcePath = "/changed/source";
        page.Password = TestPasswords.OtherStrong;

        await page.Session.ContinueAnywayCommand.ExecuteAsync(null);

        var started = new UpdateBackupRequest(PageHarness.SourceFolder, PageHarness.BackupFolder, TestPasswords.Strong);
        Assert.Equal([started, started with { ProceedOnWarnings = true }], this.harness.RequestsOf<UpdateBackupRequest>());
        Assert.True(page.Session.ResultIsSuccess);
    }
}
