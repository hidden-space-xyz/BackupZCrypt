using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Settings;
using BackupZCrypt.Desktop.Resources;
using BackupZCrypt.Desktop.ViewModels;
using BackupZCrypt.Desktop.ViewModels.Operations;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.TestUtilities.Threading;
using BackupZCrypt.UnitTests.Desktop.Support;

using CommunityToolkit.Mvvm.Input;

namespace BackupZCrypt.UnitTests.Desktop.ViewModels;

/// <summary>
/// Tests for <see cref="OperationViewModelBase"/>, through each of the four operation pages built on it.
/// </summary>
public sealed class OperationViewModelBaseTests
{
    private readonly PageHarness harness = new();

    [Theory]
    [InlineData(PageKind.Create)]
    [InlineData(PageKind.Update)]
    [InlineData(PageKind.Restore)]
    [InlineData(PageKind.Verify)]
    internal async Task OffersStartOnlyWhileNoOperationRuns(PageKind kind)
    {
        var page = this.harness.Page(kind);
        PageHarness.FillValidInputs(page);
        var startChanges = new CanExecuteChangedCounter(page.StartCommand);
        var outcome = new TaskCompletionSource<Result<BackupOutcome>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var execution = new RecordingExecution(outcome.Task);

        Assert.True(page.StartCommand.CanExecute(null));

        var running = page.Session.RunAsync(new OperationRun(execution.Execute, "done", "partly done", "failed"));

        Assert.False(page.StartCommand.CanExecute(null));
        Assert.True(startChanges.Count > 0);

        startChanges.Reset();
        outcome.SetResult(Outcomes.Failed(new LocalizableMessage(MessageCode.InvalidPassword)));
        await running;

        Assert.True(startChanges.Count > 0);
        Assert.True(page.StartCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(PageKind.Create)]
    [InlineData(PageKind.Update)]
    [InlineData(PageKind.Restore)]
    [InlineData(PageKind.Verify)]
    internal async Task HandsTheOperationTheProgressAndCancellationOfItsSession(PageKind kind)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var context = new ManualSynchronizationContext();
        var called =
            new TaskCompletionSource<(IProgress<BackupStatus>? Progress, CancellationToken Token)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var outcome = new TaskCompletionSource<Result<BackupOutcome>>(TaskCreationOptions.RunContinuationsAsynchronously);
        this.harness.AnswerEveryOperationWith(call =>
        {
            called.SetResult((call.ArgAt<IProgress<BackupStatus>?>(1), call.ArgAt<CancellationToken>(2)));
            return outcome.Task;
        });
        var page = this.harness.Page(kind);
        PageHarness.FillValidInputs(page);
        var running = SynchronizationContexts.RunWithin(context, () => page.StartCommand.ExecuteAsync(null));
        var (progress, token) = await called.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

        Assert.NotNull(progress);
        progress.Report(new BackupStatus(1, 2, 10, 20, TimeSpan.Zero));
        _ = context.RunPending();
        page.Session.CancelOperationCommand.Execute(null);

        Assert.Equal("1 of 2 files", page.Session.ProgressText);
        Assert.True(token.IsCancellationRequested);

        outcome.SetCanceled(token);
        await context.DrainUntilCompletedAsync(running);

        Assert.Equal(Strings.ResultCancelled, page.Session.ResultTitle);
    }

    [Theory]
    [InlineData(PageKind.Create, "succeeded", nameof(Strings.ResultSuccessTitle))]
    [InlineData(PageKind.Create, "partial", nameof(Strings.ResultPartialTitle))]
    [InlineData(PageKind.Create, "failed", nameof(Strings.ResultErrorTitle))]
    [InlineData(PageKind.Update, "succeeded", nameof(Strings.ResultSuccessTitle))]
    [InlineData(PageKind.Update, "partial", nameof(Strings.ResultPartialTitle))]
    [InlineData(PageKind.Update, "failed", nameof(Strings.ResultErrorTitle))]
    [InlineData(PageKind.Restore, "succeeded", nameof(Strings.ResultSuccessTitle))]
    [InlineData(PageKind.Restore, "partial", nameof(Strings.ResultPartialTitle))]
    [InlineData(PageKind.Restore, "failed", nameof(Strings.ResultErrorTitle))]
    [InlineData(PageKind.Verify, "succeeded", nameof(Strings.VerifySuccessTitle))]
    [InlineData(PageKind.Verify, "partial", nameof(Strings.VerifyPartialTitle))]
    [InlineData(PageKind.Verify, "failed", nameof(Strings.VerifyFailureTitle))]
    internal async Task TitlesTheResultInTheTermsOfThePage(PageKind kind, string outcome, string titleKey)
    {
        this.harness.AnswerEveryOperationWith(Task.FromResult(Outcome(outcome)));
        var page = this.harness.Page(kind);
        PageHarness.FillValidInputs(page);

        await page.StartCommand.ExecuteAsync(null);

        Assert.Equal(OperationPhase.Completed, page.Session.Phase);
        Assert.Equal(Strings.GetByKey(titleKey), page.Session.ResultTitle);
    }

    [Theory]
    [InlineData(PageKind.Create, PageHarness.SourceFolder, PageHarness.BackupFolder)]
    [InlineData(PageKind.Update, PageHarness.SourceFolder, PageHarness.BackupFolder)]
    [InlineData(PageKind.Restore, "/earlier/source", PageHarness.BackupFolder)]
    [InlineData(PageKind.Verify, "/earlier/source", PageHarness.BackupFolder)]
    internal async Task RemembersWhereASuccessfulOperationRanAndForgetsItsPassword(
        PageKind kind,
        string expectedSource,
        string expectedBackup
    )
    {
        this.harness.Settings.Seed(new RecentPathSettings("/earlier/source", "/earlier/backup"));
        this.harness.AnswerEveryOperationWith(Task.FromResult(Outcomes.Succeeded()));
        var page = this.harness.Page(kind);
        PageHarness.FillValidInputs(page);

        await page.StartCommand.ExecuteAsync(null);

        Assert.Equal(
            new RecentPathSettings(expectedSource, expectedBackup),
            await this.harness.Settings.LoadAsync<RecentPathSettings>(TestContext.Current.CancellationToken)
        );
        Assert.Equal(string.Empty, page.Password);
    }

    [Theory]
    [InlineData(PageKind.Create, "failed")]
    [InlineData(PageKind.Create, "warnings")]
    [InlineData(PageKind.Update, "partial")]
    [InlineData(PageKind.Restore, "failed")]
    [InlineData(PageKind.Verify, "partial")]
    internal async Task KeepsThePasswordAndTheRememberedPathsWhenTheOperationDidNotSucceed(PageKind kind, string outcome)
    {
        this.harness.AnswerEveryOperationWith(Task.FromResult(Outcome(outcome)));
        var page = this.harness.Page(kind);
        PageHarness.FillValidInputs(page);

        await page.StartCommand.ExecuteAsync(null);

        Assert.Equal(TestPasswords.Strong, page.Password);
        Assert.Equal(0, this.harness.Settings.SaveCount);
    }

    [Theory]
    [InlineData(PageKind.Create)]
    [InlineData(PageKind.Update)]
    [InlineData(PageKind.Restore)]
    [InlineData(PageKind.Verify)]
    internal async Task FillsInTheRememberedPathsOnlyOnTheFirstVisit(PageKind kind)
    {
        this.harness.Settings.Seed(new RecentPathSettings("/last/source", "/last/backup"));
        var page = this.harness.Page(kind);
        await page.OnNavigatedToAsync();
        Assert.NotEqual(string.Empty, page.SourcePath);

        page.SourcePath = string.Empty;
        page.DestinationPath = string.Empty;
        await page.OnNavigatedToAsync();

        Assert.Equal(string.Empty, page.SourcePath);
        Assert.Equal(string.Empty, page.DestinationPath);
    }

    [Theory]
    [InlineData(PageKind.Create, "PickSourceFolder", true)]
    [InlineData(PageKind.Create, "PickDestinationFolder", false)]
    [InlineData(PageKind.Update, "PickSourceFolder", true)]
    [InlineData(PageKind.Update, "PickBackupFolder", false)]
    [InlineData(PageKind.Restore, "PickBackupFolder", true)]
    [InlineData(PageKind.Restore, "PickDestinationFolder", false)]
    [InlineData(PageKind.Verify, "PickBackupFolder", true)]
    internal async Task PutsThePickedFolderIntoItsFieldAndKeepsItWhenThePickerIsCancelled(
        PageKind kind,
        string command,
        bool fillsSource
    )
    {
        var page = this.harness.Page(kind);
        var pick = PickCommand(page, command);
        this.harness.FilePicker.Enqueue("/picked");

        await pick.ExecuteAsync(null);

        Assert.Equal("/picked", fillsSource ? page.SourcePath : page.DestinationPath);
        Assert.Equal(string.Empty, fillsSource ? page.DestinationPath : page.SourcePath);

        await pick.ExecuteAsync(null);

        Assert.Equal("/picked", fillsSource ? page.SourcePath : page.DestinationPath);
        Assert.Equal([Strings.PickFolderTitle, Strings.PickFolderTitle], this.harness.FilePicker.Titles);
    }

    private static IAsyncRelayCommand PickCommand(OperationViewModelBase page, string command)
    {
        return (page, command) switch
        {
            (CreateBackupViewModel create, "PickSourceFolder") => create.PickSourceFolderCommand,
            (CreateBackupViewModel create, "PickDestinationFolder") => create.PickDestinationFolderCommand,
            (UpdateBackupViewModel update, "PickSourceFolder") => update.PickSourceFolderCommand,
            (UpdateBackupViewModel update, "PickBackupFolder") => update.PickBackupFolderCommand,
            (RestoreBackupViewModel restore, "PickBackupFolder") => restore.PickBackupFolderCommand,
            (RestoreBackupViewModel restore, "PickDestinationFolder") => restore.PickDestinationFolderCommand,
            (VerifyBackupViewModel verify, "PickBackupFolder") => verify.PickBackupFolderCommand,
            _ => throw new ArgumentOutOfRangeException(nameof(command), command, null),
        };
    }

    private static Result<BackupOutcome> Outcome(string name)
    {
        return name switch
        {
            "succeeded" => Outcomes.Succeeded(),
            "partial" => Outcomes.Partial(),
            "failed" => Outcomes.Failed(new LocalizableMessage(MessageCode.InvalidPassword)),
            "warnings" => Outcomes.AwaitingConfirmation(new LocalizableMessage(MessageCode.WeakPasswordWarning)),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
        };
    }
}
