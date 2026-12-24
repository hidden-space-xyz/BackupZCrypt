using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Desktop.ViewModels.Operations;
using BackupZCrypt.TestUtilities.Threading;
using BackupZCrypt.UnitTests.Desktop.Support;

namespace BackupZCrypt.UnitTests.Desktop.ViewModels.Operations;

/// <summary>
/// Tests for <see cref="OperationSession"/>.
/// </summary>
public sealed class OperationSessionTests
{
    private const string SuccessTitle = "All files were saved";

    private const string PartialTitle = "Some files were not saved";

    private const string FailureTitle = "Nothing was saved";

    private const string WeakPasswordText =
        "The password is weak. A longer one, or one with a wider variety of characters, gives better protection.";

    [Fact]
    internal void StartsIdleWithNoPanelToShow()
    {
        var session = new OperationSession();

        Assert.Equal(OperationPhase.Idle, session.Phase);
        Assert.False(session.IsRunning);
        Assert.False(session.ShowWarnings);
        Assert.False(session.HasResult);
        Assert.False(session.ContinueAnywayCommand.CanExecute(null));
        Assert.False(session.DismissWarningsCommand.CanExecute(null));
        Assert.False(session.DismissResultCommand.CanExecute(null));
    }

    [Fact]
    internal async Task ShowsARunningOperationAsIndeterminateUntilItReportsProgress()
    {
        var outcome = new TaskCompletionSource<Result<BackupOutcome>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var execution = new RecordingExecution(outcome.Task);
        var session = new OperationSession();
        var changes = new PropertyChangedRecorder(session);

        var running = session.RunAsync(Run(execution));

        Assert.Equal(OperationPhase.Running, session.Phase);
        Assert.True(session.IsRunning);
        Assert.False(session.ShowWarnings);
        Assert.False(session.HasResult);
        Assert.True(session.IsProgressIndeterminate);
        Assert.Equal(0, session.ProgressValue);
        Assert.Equal(string.Empty, session.ProgressText);
        Assert.Equal("Elapsed time: 00:00:00", session.ElapsedText);
        Assert.False(session.ContinueAnywayCommand.CanExecute(null));
        Assert.False(session.DismissWarningsCommand.CanExecute(null));
        Assert.False(session.DismissResultCommand.CanExecute(null));
        Assert.Contains(nameof(OperationSession.Phase), changes.Names);
        Assert.Contains(nameof(OperationSession.IsRunning), changes.Names);
        Assert.Contains(nameof(OperationSession.ShowWarnings), changes.Names);
        Assert.Contains(nameof(OperationSession.HasResult), changes.Names);

        var call = await execution.CallAsync(0);

        Assert.False(call.ProceedOnWarnings);
        Assert.False(call.Token.IsCancellationRequested);

        outcome.SetResult(Outcomes.Succeeded());
        await running;
    }

    [Fact]
    internal async Task RefusesToStartASecondOperationWhileOneRuns()
    {
        var outcome = new TaskCompletionSource<Result<BackupOutcome>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new RecordingExecution(outcome.Task);
        var second = new RecordingExecution(Task.FromResult(Outcomes.Succeeded()));
        var session = new OperationSession();
        var running = session.RunAsync(Run(first));

        var exception = Assert.Throws<InvalidOperationException>(() => { _ = session.RunAsync(Run(second)); });

        Assert.Equal("An operation is already running.", exception.Message);
        Assert.Equal(OperationPhase.Running, session.Phase);

        outcome.SetResult(Outcomes.Succeeded());
        await running;

        Assert.Equal(1, first.CallCount);
        Assert.Equal(0, second.CallCount);
    }

    [Fact]
    internal void RejectsAMissingOperation()
    {
        var session = new OperationSession();

        var exception = Assert.Throws<ArgumentNullException>(() => { _ = session.RunAsync(null!); });

        Assert.Equal("run", exception.ParamName);
        Assert.Equal(OperationPhase.Idle, session.Phase);
    }

    [Fact]
    internal async Task ShowsTheSummaryOfACompletedOperationAndAnnouncesItsSuccess()
    {
        var execution = new RecordingExecution(
            Task.FromResult(Outcomes.Completed(new BackupResult(new TimeSpan(1, 2, 3), 1536, 1234, 1234)))
        );
        var session = new OperationSession();
        var dismissResultChanges = new CanExecuteChangedCounter(session.DismissResultCommand);
        List<(object? Sender, OperationPhase Phase, string Title)> announcements = [];
        session.Succeeded += (sender, _) => announcements.Add((sender, session.Phase, session.ResultTitle));

        await session.RunAsync(Run(execution));

        Assert.Equal(OperationPhase.Completed, session.Phase);
        Assert.True(session.HasResult);
        Assert.False(session.IsRunning);
        Assert.True(session.ResultIsSuccess);
        Assert.Equal(SuccessTitle, session.ResultTitle);
        Assert.True(session.HasResultDetails);
        Assert.Equal("Files processed: 1,234 of 1,234", session.ResultFiles);
        Assert.Equal("Duration: 01:02:03", session.ResultDuration);
        Assert.Equal("Data processed: 1.5 KB", session.ResultSize);
        Assert.False(session.HasResultUpdateDetails);
        Assert.Equal(string.Empty, session.ResultUpdateDetails);
        Assert.False(session.ShowErrors);
        Assert.Empty(session.Errors);
        Assert.False(session.ShowResultWarnings);
        Assert.Empty(session.ResultWarnings);
        Assert.True(session.DismissResultCommand.CanExecute(null));
        Assert.True(dismissResultChanges.Count > 0);

        var announcement = Assert.Single(announcements);
        Assert.Same(session, announcement.Sender);
        Assert.Equal(OperationPhase.Completed, announcement.Phase);
        Assert.Equal(SuccessTitle, announcement.Title);
    }

    [Theory]
    [InlineData("", "Files processed: 1,234,567 of 1,234,567", "Duration: 26:00:05", "Data processed: 1.5 GB")]
    [InlineData("es-ES", "Archivos procesados: 1.234.567 de 1.234.567", "Duración: 26:00:05", "Datos procesados: 1,5 GB")]
    internal async Task WritesTheSummaryInTheLanguageAndNumberFormatOfTheUser(
        string cultureName,
        string expectedFiles,
        string expectedDuration,
        string expectedSize
    )
    {
        using var culture = CultureScope.Use(cultureName);
        var result = new BackupResult(new TimeSpan(1, 2, 0, 5), 1_610_612_736, 1_234_567, 1_234_567);
        var execution = new RecordingExecution(Task.FromResult(Outcomes.Completed(result)));
        var session = new OperationSession();

        await session.RunAsync(Run(execution));

        Assert.Equal(expectedFiles, session.ResultFiles);
        Assert.Equal(expectedDuration, session.ResultDuration);
        Assert.Equal(expectedSize, session.ResultSize);
    }

    [Fact]
    internal async Task ListsTheWarningsOfACompletedOperationWithoutCountingItAsPartial()
    {
        var result = new BackupResult(
            TimeSpan.FromSeconds(1),
            10,
            1,
            1,
            warnings:
            [
                new LocalizableMessage(MessageCode.DamagedChunksSetAsideFormat, 2),
                new LocalizableMessage(MessageCode.WeakPasswordWarning),
            ]
        );
        var execution = new RecordingExecution(Task.FromResult(Outcomes.Completed(result)));
        var session = new OperationSession();
        var announcements = 0;
        session.Succeeded += (_, _) => announcements++;

        await session.RunAsync(Run(execution));

        Assert.True(session.ResultIsSuccess);
        Assert.Equal(SuccessTitle, session.ResultTitle);
        Assert.True(session.ShowResultWarnings);
        Assert.Equal(
            [
                "Damaged chunks set aside: 2. To repair the affected files, update the backup from the original source folder.",
                WeakPasswordText,
            ],
            session.ResultWarnings
        );
        Assert.False(session.ShowErrors);
        Assert.Equal(1, announcements);
    }

    [Theory]
    [InlineData(2, 3, false)]
    [InlineData(3, 3, true)]
    [InlineData(2, 3, true)]
    internal async Task ShowsAnOperationThatMissedFilesOrReportedErrorsAsPartial(int processed, int total, bool withError)
    {
        LocalizableMessage[] errors = withError
            ? [new(MessageCode.FileBackupErrorFormat, "c.txt", new LocalizableMessage(MessageCode.ReasonFileInUse))]
            : [];
        var execution = new RecordingExecution(
            Task.FromResult(Outcomes.Completed(new BackupResult(TimeSpan.FromSeconds(2), 300, processed, total, errors)))
        );
        var session = new OperationSession();
        var announcements = 0;
        session.Succeeded += (_, _) => announcements++;

        await session.RunAsync(Run(execution));

        string[] expectedErrors = withError ? ["Could not back up c.txt: another program is using it"] : [];
        Assert.Equal(OperationPhase.Completed, session.Phase);
        Assert.False(session.ResultIsSuccess);
        Assert.Equal(PartialTitle, session.ResultTitle);
        Assert.True(session.HasResultDetails);
        Assert.Equal($"Files processed: {processed} of {total}", session.ResultFiles);
        Assert.Equal(withError, session.ShowErrors);
        Assert.Equal(expectedErrors, session.Errors);
        Assert.Equal(0, announcements);
    }

    [Theory]
    [InlineData(5, 2, 3, "Files processed: 3 of 3", "Unchanged: 5 · Removed from the backup: 2")]
    [InlineData(7, 0, 0, "No changes: the backup was already up to date.", "Unchanged: 7 · Removed from the backup: 0")]
    [InlineData(7, 2, 0, "Files processed: 0 of 0", "Unchanged: 7 · Removed from the backup: 2")]
    [InlineData(1234, 1234, 1, "Files processed: 1 of 1", "Unchanged: 1,234 · Removed from the backup: 1,234")]
    internal async Task SummarizesWhatAnUpdateKeptAndRemoved(
        int unchanged,
        int removed,
        int changedFiles,
        string expectedFiles,
        string expectedDetails
    )
    {
        var result = new BackupResult(TimeSpan.FromSeconds(2), 300, changedFiles, changedFiles, update: new UpdateSummary(unchanged, removed));
        var execution = new RecordingExecution(Task.FromResult(Outcomes.Completed(result)));
        var session = new OperationSession();

        await session.RunAsync(Run(execution));

        Assert.Equal(expectedFiles, session.ResultFiles);
        Assert.True(session.HasResultUpdateDetails);
        Assert.Equal(expectedDetails, session.ResultUpdateDetails);
    }

    [Fact]
    internal async Task CountsAnEmptyOperationThatIsNotAnUpdateAsZeroFilesProcessed()
    {
        var execution = new RecordingExecution(Task.FromResult(Outcomes.Completed(new BackupResult(TimeSpan.Zero, 0, 0, 0))));
        var session = new OperationSession();

        await session.RunAsync(Run(execution));

        Assert.Equal("Files processed: 0 of 0", session.ResultFiles);
        Assert.Equal("Data processed: 0 B", session.ResultSize);
        Assert.False(session.HasResultUpdateDetails);
    }

    [Fact]
    internal async Task ListsTheReasonsAnOperationCouldNotBePerformed()
    {
        var execution = new RecordingExecution(
            Task.FromResult(
                Outcomes.Failed(
                    new LocalizableMessage(MessageCode.InvalidPassword),
                    new LocalizableMessage(MessageCode.SourcePathNotExistFormat, "/data")
                )
            )
        );
        var session = new OperationSession();
        var announcements = 0;
        session.Succeeded += (_, _) => announcements++;

        await session.RunAsync(Run(execution));

        Assert.Equal(OperationPhase.Completed, session.Phase);
        Assert.False(session.ResultIsSuccess);
        Assert.Equal(FailureTitle, session.ResultTitle);
        Assert.True(session.ShowErrors);
        Assert.Equal(
            ["The password is incorrect or the backup manifest is damaged.", "The source folder does not exist: /data"],
            session.Errors
        );
        Assert.False(session.HasResultDetails);
        Assert.Equal(string.Empty, session.ResultFiles);
        Assert.Equal(0, announcements);
    }

    [Fact]
    internal async Task AsksToConfirmWarningsAndRunsTheSameOperationAgainPastThem()
    {
        var execution = new RecordingExecution(
            Task.FromResult(
                Outcomes.AwaitingConfirmation(
                    new LocalizableMessage(MessageCode.WeakPasswordWarning),
                    new LocalizableMessage(MessageCode.DestinationExistingFilesFormat, 1234)
                )
            ),
            Task.FromResult(Outcomes.Succeeded())
        );
        var session = new OperationSession();
        var continueChanges = new CanExecuteChangedCounter(session.ContinueAnywayCommand);
        var dismissChanges = new CanExecuteChangedCounter(session.DismissWarningsCommand);

        await session.RunAsync(Run(execution));

        Assert.Equal(OperationPhase.AwaitingConfirmation, session.Phase);
        Assert.True(session.ShowWarnings);
        Assert.False(session.IsRunning);
        Assert.False(session.HasResult);
        Assert.Equal(
            [
                WeakPasswordText,
                "The destination folder already contains files (1,234). Those with the same name as a file in the backup will be overwritten.",
            ],
            session.Warnings
        );
        Assert.True(session.ContinueAnywayCommand.CanExecute(null));
        Assert.True(session.DismissWarningsCommand.CanExecute(null));
        Assert.True(continueChanges.Count > 0);
        Assert.True(dismissChanges.Count > 0);

        await session.ContinueAnywayCommand.ExecuteAsync(null);

        Assert.Equal([false, true], execution.Calls.Select(static call => call.ProceedOnWarnings));
        Assert.Equal(OperationPhase.Completed, session.Phase);
        Assert.True(session.ResultIsSuccess);
        Assert.False(session.ShowWarnings);
        Assert.Empty(session.Warnings);
        Assert.False(session.ContinueAnywayCommand.CanExecute(null));

        await session.ContinueAnywayCommand.ExecuteAsync(null);

        Assert.Equal(2, execution.CallCount);
        Assert.Equal(OperationPhase.Completed, session.Phase);
    }

    [Fact]
    internal async Task DropsTheOperationWhenItsWarningsAreDismissed()
    {
        var execution = new RecordingExecution(
            Task.FromResult(Outcomes.AwaitingConfirmation(new LocalizableMessage(MessageCode.WeakPasswordWarning)))
        );
        var session = new OperationSession();
        await session.RunAsync(Run(execution));

        session.DismissWarningsCommand.Execute(null);

        Assert.Equal(OperationPhase.Idle, session.Phase);
        Assert.False(session.ShowWarnings);
        Assert.Empty(session.Warnings);
        Assert.False(session.ContinueAnywayCommand.CanExecute(null));
        Assert.False(session.DismissWarningsCommand.CanExecute(null));

        await session.ContinueAnywayCommand.ExecuteAsync(null);
        session.DismissWarningsCommand.Execute(null);

        Assert.Equal(1, execution.CallCount);
        Assert.Equal(OperationPhase.Idle, session.Phase);
    }

    [Fact]
    internal async Task IgnoresPanelCommandsThatArriveWhileAnOperationRuns()
    {
        var continued = new TaskCompletionSource<Result<BackupOutcome>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var execution = new RecordingExecution(
            Task.FromResult(Outcomes.AwaitingConfirmation(new LocalizableMessage(MessageCode.WeakPasswordWarning))),
            continued.Task
        );
        var session = new OperationSession();
        await session.RunAsync(Run(execution));
        var continuing = session.ContinueAnywayCommand.ExecuteAsync(null);
        _ = await execution.CallAsync(1);

        session.DismissWarningsCommand.Execute(null);
        session.DismissResultCommand.Execute(null);
        await session.ContinueAnywayCommand.ExecuteAsync(null);

        Assert.Equal(OperationPhase.Running, session.Phase);
        Assert.Equal(2, execution.CallCount);

        continued.SetResult(Outcomes.Succeeded());
        await continuing;

        Assert.Equal(OperationPhase.Completed, session.Phase);
        Assert.True(session.ResultIsSuccess);
    }

    [Fact]
    internal async Task ClosesTheResultWhenDismissed()
    {
        var execution = new RecordingExecution(Task.FromResult(Outcomes.Succeeded()));
        var session = new OperationSession();
        await session.RunAsync(Run(execution));

        session.DismissResultCommand.Execute(null);

        Assert.Equal(OperationPhase.Idle, session.Phase);
        Assert.False(session.HasResult);
        Assert.False(session.DismissResultCommand.CanExecute(null));

        session.DismissResultCommand.Execute(null);

        Assert.Equal(OperationPhase.Idle, session.Phase);
    }

    [Fact]
    internal async Task CancelsTheRunningOperationAndSaysSo()
    {
        var neverCompleted = new TaskCompletionSource<Result<BackupOutcome>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var execution = new RecordingExecution(neverCompleted.Task);
        var session = new OperationSession();
        var announcements = 0;
        session.Succeeded += (_, _) => announcements++;
        var running = session.RunAsync(Run(execution));
        var call = await execution.CallAsync(0);

        session.CancelOperationCommand.Execute(null);
        await running;

        Assert.True(call.Token.IsCancellationRequested);
        Assert.Equal(OperationPhase.Completed, session.Phase);
        Assert.False(session.ResultIsSuccess);
        Assert.Equal("Operation canceled", session.ResultTitle);
        Assert.False(session.ShowErrors);
        Assert.Empty(session.Errors);
        Assert.False(session.HasResultDetails);
        Assert.Equal(0, announcements);

        session.CancelOperationCommand.Execute(null);

        Assert.Equal(OperationPhase.Completed, session.Phase);
        Assert.Equal("Operation canceled", session.ResultTitle);
    }

    [Theory]
    [InlineData("", "The operation could not be completed", "An unexpected error occurred: Disk exploded")]
    [InlineData("es-ES", "No se pudo completar la operación", "Se produjo un error inesperado: Disk exploded")]
    internal async Task ReportsAnExceptionThatEscapedTheOperationInTheUserLanguage(
        string cultureName,
        string expectedTitle,
        string expectedError
    )
    {
        using var culture = CultureScope.Use(cultureName);
        var execution = new RecordingExecution(
            Task.FromException<Result<BackupOutcome>>(new InvalidOperationException("Disk exploded"))
        );
        var session = new OperationSession();

        await session.RunAsync(Run(execution));

        Assert.Equal(OperationPhase.Completed, session.Phase);
        Assert.False(session.ResultIsSuccess);
        Assert.Equal(expectedTitle, session.ResultTitle);
        Assert.True(session.ShowErrors);
        Assert.Equal([expectedError], session.Errors);
    }

    [Fact]
    internal async Task LetsAnOutOfMemoryFailureEscapeAndReturnsToIdle()
    {
        var execution = new RecordingExecution(
            Task.FromException<Result<BackupOutcome>>(new InsufficientMemoryException()),
            Task.FromResult(Outcomes.Succeeded())
        );
        var session = new OperationSession();

        await Assert.ThrowsAsync<InsufficientMemoryException>(() => session.RunAsync(Run(execution)));

        Assert.Equal(OperationPhase.Idle, session.Phase);
        Assert.False(session.HasResult);

        await session.RunAsync(Run(execution));

        Assert.Equal(OperationPhase.Completed, session.Phase);
        Assert.True(session.ResultIsSuccess);
    }

    [Fact]
    internal async Task AppliesProgressOnlyOnTheContextTheOperationWasStartedFrom()
    {
        var context = new ManualSynchronizationContext();
        var outcome = new TaskCompletionSource<Result<BackupOutcome>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var execution = new RecordingExecution(outcome.Task);
        var session = new OperationSession();
        var running = SynchronizationContexts.RunWithin(context, () => session.RunAsync(Run(execution)));
        var call = await execution.CallAsync(0);

        call.Progress.Report(new BackupStatus(1, 2, 10, 20, TimeSpan.FromHours(2)));

        Assert.True(session.IsProgressIndeterminate);
        Assert.Equal(string.Empty, session.ProgressText);
        Assert.Equal("Elapsed time: 00:00:00", session.ElapsedText);

        _ = context.RunPending();

        Assert.False(session.IsProgressIndeterminate);
        Assert.Equal(50, session.ProgressValue);
        Assert.Equal("1 of 2 files", session.ProgressText);
        Assert.Equal("Elapsed time: 02:00:00", session.ElapsedText);

        outcome.SetResult(Outcomes.Succeeded());
        await context.DrainUntilCompletedAsync(running);

        Assert.Equal(OperationPhase.Completed, session.Phase);
    }

    [Theory]
    [InlineData(0, 0, 0L, 0L, true, 0d, "0 of 0 files")]
    [InlineData(0, 4, 0L, 200L, false, 0d, "0 of 4 files")]
    [InlineData(1234, 5000, 50L, 200L, false, 25d, "1,234 of 5,000 files")]
    [InlineData(4, 4, 200L, 200L, false, 100d, "4 of 4 files")]
    internal async Task ProjectsEachStatusReportOntoTheProgressBar(
        int processedFiles,
        int totalFiles,
        long processedBytes,
        long totalBytes,
        bool expectedIndeterminate,
        double expectedPercentage,
        string expectedText
    )
    {
        var context = new ManualSynchronizationContext();
        var outcome = new TaskCompletionSource<Result<BackupOutcome>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var execution = new RecordingExecution(outcome.Task);
        var session = new OperationSession();
        var running = SynchronizationContexts.RunWithin(context, () => session.RunAsync(Run(execution)));
        var call = await execution.CallAsync(0);

        call.Progress.Report(new BackupStatus(processedFiles, totalFiles, processedBytes, totalBytes, TimeSpan.Zero));
        _ = context.RunPending();

        Assert.Equal(expectedIndeterminate, session.IsProgressIndeterminate);
        Assert.Equal(expectedPercentage, session.ProgressValue);
        Assert.Equal(expectedText, session.ProgressText);

        outcome.SetResult(Outcomes.Succeeded());
        await context.DrainUntilCompletedAsync(running);
    }

    [Fact]
    internal async Task KeepsShowingTheLongestElapsedTimeTheOperationReported()
    {
        var context = new ManualSynchronizationContext();
        var outcome = new TaskCompletionSource<Result<BackupOutcome>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var execution = new RecordingExecution(outcome.Task);
        var session = new OperationSession();
        var running = SynchronizationContexts.RunWithin(context, () => session.RunAsync(Run(execution)));
        var call = await execution.CallAsync(0);
        call.Progress.Report(new BackupStatus(10, 10, 100, 100, TimeSpan.FromHours(2)));
        _ = context.RunPending();

        call.Progress.Report(new BackupStatus(0, 4, 0, 40, TimeSpan.FromMinutes(1)));
        _ = context.RunPending();

        Assert.Equal("0 of 4 files", session.ProgressText);
        Assert.Equal("Elapsed time: 02:00:00", session.ElapsedText);

        outcome.SetResult(Outcomes.Succeeded());
        await context.DrainUntilCompletedAsync(running);
    }

    [Fact]
    internal async Task StartsEveryRunFromAnEmptyPanel()
    {
        var context = new ManualSynchronizationContext();
        var secondOutcome = new TaskCompletionSource<Result<BackupOutcome>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstResult = new BackupResult(
            TimeSpan.FromHours(2),
            100,
            5,
            10,
            errors: [new LocalizableMessage(MessageCode.AllFilesFailed)],
            warnings: [new LocalizableMessage(MessageCode.WeakPasswordWarning)],
            update: new UpdateSummary(1, 2)
        );
        var firstOutcome = new TaskCompletionSource<Result<BackupOutcome>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var execution = new RecordingExecution(firstOutcome.Task, secondOutcome.Task);
        var session = new OperationSession();
        var first = SynchronizationContexts.RunWithin(context, () => session.RunAsync(Run(execution)));
        (await execution.CallAsync(0)).Progress.Report(new BackupStatus(5, 10, 50, 100, TimeSpan.FromHours(2)));
        firstOutcome.SetResult(Outcomes.Completed(firstResult));
        await context.DrainUntilCompletedAsync(first);

        Assert.True(session.ShowErrors);
        Assert.True(session.ShowResultWarnings);
        Assert.True(session.HasResultUpdateDetails);
        Assert.Equal("Elapsed time: 02:00:00", session.ElapsedText);

        var second = SynchronizationContexts.RunWithin(context, () => session.RunAsync(Run(execution)));

        Assert.Empty(session.Errors);
        Assert.Empty(session.Warnings);
        Assert.Empty(session.ResultWarnings);
        Assert.False(session.ShowErrors);
        Assert.False(session.ShowResultWarnings);
        Assert.False(session.HasResultDetails);
        Assert.False(session.HasResultUpdateDetails);
        Assert.False(session.ResultIsSuccess);
        Assert.Equal(string.Empty, session.ResultTitle);
        Assert.Equal(string.Empty, session.ResultFiles);
        Assert.Equal(string.Empty, session.ResultUpdateDetails);
        Assert.Equal(string.Empty, session.ResultDuration);
        Assert.Equal(string.Empty, session.ResultSize);
        Assert.Equal(0, session.ProgressValue);
        Assert.Equal(string.Empty, session.ProgressText);
        Assert.True(session.IsProgressIndeterminate);
        Assert.Equal("Elapsed time: 00:00:00", session.ElapsedText);

        secondOutcome.SetResult(Outcomes.Succeeded());
        await context.DrainUntilCompletedAsync(second);
    }

    [Theory]
    [InlineData(0L, "00:00:00")]
    [InlineData(59_999L, "00:00:59")]
    [InlineData(3_723_000L, "01:02:03")]
    [InlineData(86_399_000L, "23:59:59")]
    [InlineData(90_060_000L, "25:01:00")]
    [InlineData(360_000_000L, "100:00:00")]
    internal void FormatsADurationAsHoursMinutesAndSecondsWithoutWrappingDays(long milliseconds, string expected)
    {
        Assert.Equal(expected, OperationSession.FormatDuration(TimeSpan.FromMilliseconds(milliseconds)));
    }

    private static OperationRun Run(RecordingExecution execution)
    {
        return new(execution.Execute, SuccessTitle, PartialTitle, FailureTitle);
    }
}
