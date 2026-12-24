using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Manifest;
using BackupZCrypt.Application.Settings;
using BackupZCrypt.Desktop.Resources;
using BackupZCrypt.Desktop.ViewModels;
using BackupZCrypt.TestUtilities.Threading;
using BackupZCrypt.UnitTests.Desktop.Support;

using NSubstitute;

namespace BackupZCrypt.UnitTests.Desktop.ViewModels;

/// <summary>
/// Tests for <see cref="ExistingBackupViewModelBase"/>, through the update, restore and verify pages built on it.
/// </summary>
public sealed class ExistingBackupViewModelBaseTests
{
    private readonly PageHarness harness = new();

    [Theory]
    [InlineData(ManifestKind.Encrypted, true, "")]
    [InlineData(ManifestKind.Missing, false, nameof(Strings.DetectMissing))]
    [InlineData(ManifestKind.PathNotFound, false, nameof(Strings.DetectPathNotFound))]
    [InlineData(ManifestKind.NotADirectory, false, nameof(Strings.DetectNotADirectory))]
    [InlineData(ManifestKind.Damaged, false, nameof(Strings.DetectDamaged))]
    [InlineData(ManifestKind.Unsupported, false, nameof(Strings.DetectUnsupported))]
    [InlineData(ManifestKind.Unreadable, false, nameof(Strings.DetectUnreadable))]
    [InlineData((ManifestKind)42, false, nameof(Strings.DetectMissing))]
    internal void TellsWhetherTheBackupFolderHoldsAUsableBackup(ManifestKind kind, bool detected, string warningKey)
    {
        this.DetectAt(PageHarness.BackupFolder, kind);
        var page = this.harness.RestorePage();

        page.SourcePath = PageHarness.BackupFolder;

        Assert.Equal(detected, page.IsBackupDetected);
        Assert.Equal(!detected, page.HasDetection);
        Assert.Equal(warningKey.Length is 0 ? string.Empty : Strings.GetByKey(warningKey), page.DetectionMessage);
    }

    [Theory]
    [InlineData(PageKind.Update)]
    [InlineData(PageKind.Restore)]
    [InlineData(PageKind.Verify)]
    internal void InspectsOnlyTheFolderThatHoldsTheBackup(PageKind kind)
    {
        this.harness.Operations.DetectManifestKindAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(ManifestKind.Missing);
        this.DetectAt(PageHarness.BackupFolder, ManifestKind.Encrypted);
        var page = (ExistingBackupViewModelBase)this.harness.Page(kind);

        SetOtherPath(page, "/elsewhere");

        Assert.False(page.IsBackupDetected);
        Assert.False(page.HasDetection);

        SetBackupPath(page, PageHarness.BackupFolder);
        SetOtherPath(page, "/elsewhere/again");

        Assert.True(page.IsBackupDetected);
        var inspected = this.harness.Operations.ReceivedCalls()
            .Where(static call => call.GetMethodInfo().Name == nameof(IBackupOperations.DetectManifestKindAsync))
            .Select(static call => call.GetArguments()[0])
            .ToList();
        Assert.Equal([PageHarness.BackupFolder, PageHarness.BackupFolder], inspected);
    }

    [Theory]
    [InlineData(PageKind.Update)]
    [InlineData(PageKind.Restore)]
    [InlineData(PageKind.Verify)]
    internal async Task FindsABackupCreatedSinceThePageWasLastShown(PageKind kind)
    {
        this.DetectAt(PageHarness.BackupFolder, ManifestKind.Missing);
        var page = (ExistingBackupViewModelBase)this.harness.Page(kind);
        await page.OnNavigatedToAsync();
        PageHarness.FillValidInputs(page);
        Assert.False(page.StartCommand.CanExecute(null));

        this.DetectAt(PageHarness.BackupFolder, ManifestKind.Encrypted);
        await page.OnNavigatedToAsync();

        Assert.True(page.IsBackupDetected);
        Assert.False(page.HasDetection);
        Assert.True(page.StartCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(PageKind.Update)]
    [InlineData(PageKind.Restore)]
    [InlineData(PageKind.Verify)]
    internal async Task PickingTheSameBackupFolderInspectsItAgain(PageKind kind)
    {
        this.DetectAt(PageHarness.BackupFolder, ManifestKind.Missing);
        var page = (ExistingBackupViewModelBase)this.harness.Page(kind);
        SetBackupPath(page, PageHarness.BackupFolder);
        Assert.True(page.HasDetection);

        this.DetectAt(PageHarness.BackupFolder, ManifestKind.Encrypted);
        this.harness.FilePicker.Enqueue(PageHarness.BackupFolder);
        await PickBackupFolderAsync(page);

        Assert.True(page.IsBackupDetected);
        Assert.False(page.HasDetection);
        Assert.Equal(PageHarness.BackupFolder, page is UpdateBackupViewModel ? page.DestinationPath : page.SourcePath);
    }

    [Fact]
    internal async Task TheRememberedBackupFolderIsInspectedOnceWhenThePageIsFirstShown()
    {
        this.harness.Settings.Seed(new RecentPathSettings(LastDestinationPath: PageHarness.BackupFolder));
        var page = this.harness.RestorePage();

        await page.OnNavigatedToAsync();

        Assert.True(page.IsBackupDetected);
        _ = this.harness.Operations.Received(1).DetectManifestKindAsync(PageHarness.BackupFolder, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(PageKind.Restore, ManifestKind.Encrypted, "")]
    [InlineData(PageKind.Update, ManifestKind.Encrypted, "   ")]
    [InlineData(PageKind.Verify, ManifestKind.Damaged, "")]
    internal void ForgetsTheDetectionWhenTheBackupFolderIsCleared(PageKind kind, ManifestKind detected, string cleared)
    {
        this.DetectAt(PageHarness.BackupFolder, detected);
        var page = (ExistingBackupViewModelBase)this.harness.Page(kind);
        PageHarness.FillValidInputs(page);

        SetBackupPath(page, cleared);

        Assert.False(page.IsBackupDetected);
        Assert.False(page.HasDetection);
        Assert.False(page.StartCommand.CanExecute(null));
        _ = this.harness.Operations.DidNotReceive().DetectManifestKindAsync(cleared, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(PageKind.Update, ManifestKind.Encrypted, PageHarness.SourceFolder, "secret", true)]
    [InlineData(PageKind.Update, ManifestKind.Encrypted, "", "secret", false)]
    [InlineData(PageKind.Update, ManifestKind.Unsupported, PageHarness.SourceFolder, "secret", false)]
    [InlineData(PageKind.Restore, ManifestKind.Encrypted, PageHarness.RestoreFolder, "secret", true)]
    [InlineData(PageKind.Restore, ManifestKind.Encrypted, "  ", "secret", false)]
    [InlineData(PageKind.Restore, ManifestKind.NotADirectory, PageHarness.RestoreFolder, "secret", false)]
    [InlineData(PageKind.Restore, ManifestKind.Encrypted, PageHarness.RestoreFolder, "", false)]
    [InlineData(PageKind.Verify, ManifestKind.Encrypted, "", "secret", true)]
    [InlineData(PageKind.Verify, ManifestKind.PathNotFound, "", "secret", false)]
    [InlineData(PageKind.Verify, ManifestKind.Encrypted, "", "", false)]
    internal void StartsOnlyWithADetectedBackupAPasswordAndTheFoldersThePageNeeds(
        PageKind kind,
        ManifestKind detected,
        string otherPath,
        string password,
        bool canStart
    )
    {
        this.DetectAt(PageHarness.BackupFolder, detected);
        var page = (ExistingBackupViewModelBase)this.harness.Page(kind);

        SetBackupPath(page, PageHarness.BackupFolder);
        SetOtherPath(page, otherPath);
        page.Password = password;

        Assert.Equal(canStart, page.StartCommand.CanExecute(null));
    }

    [Fact]
    internal void OffersStartOnceASlowDetectionFindsTheBackup()
    {
        var context = new ManualSynchronizationContext();
        var detection = new TaskCompletionSource<ManifestKind>();
        this.harness.Operations.DetectManifestKindAsync(PageHarness.BackupFolder, Arg.Any<CancellationToken>()).Returns(detection.Task);
        var page = this.harness.RestorePage();
        SynchronizationContexts.RunWithin(context, () => PageHarness.FillValidInputs(page));
        var startChanges = new CanExecuteChangedCounter(page.StartCommand);

        Assert.False(page.StartCommand.CanExecute(null));

        detection.SetResult(ManifestKind.Encrypted);

        Assert.False(page.IsBackupDetected);

        _ = context.RunPending();

        Assert.True(page.IsBackupDetected);
        Assert.True(startChanges.Count > 0);
        Assert.True(page.StartCommand.CanExecute(null));
    }

    [Fact]
    internal void IgnoresADetectionThatFinishesAfterTheBackupFolderChanged()
    {
        var context = new ManualSynchronizationContext();
        var slow = new TaskCompletionSource<ManifestKind>();
        this.harness.Operations.DetectManifestKindAsync("/slow", Arg.Any<CancellationToken>()).Returns(slow.Task);
        var page = this.harness.RestorePage();
        SynchronizationContexts.RunWithin(context, () => page.SourcePath = "/slow");
        SynchronizationContexts.RunWithin(context, () => page.SourcePath = PageHarness.BackupFolder);

        slow.SetResult(ManifestKind.Missing);
        _ = context.RunPending();

        Assert.True(page.IsBackupDetected);
        Assert.False(page.HasDetection);
        Assert.Equal(string.Empty, page.DetectionMessage);
    }

    [Fact]
    internal void IgnoresADetectionThatFinishesAfterTheBackupFolderWasCleared()
    {
        var context = new ManualSynchronizationContext();
        var slow = new TaskCompletionSource<ManifestKind>();
        this.harness.Operations.DetectManifestKindAsync("/slow", Arg.Any<CancellationToken>()).Returns(slow.Task);
        var page = this.harness.VerifyPage();
        SynchronizationContexts.RunWithin(context, () => page.SourcePath = "/slow");
        SynchronizationContexts.RunWithin(context, () => page.SourcePath = string.Empty);

        slow.SetResult(ManifestKind.Encrypted);
        _ = context.RunPending();

        Assert.False(page.IsBackupDetected);
        Assert.False(page.HasDetection);
    }

    private static Task PickBackupFolderAsync(ExistingBackupViewModelBase page)
    {
        return page switch
        {
            UpdateBackupViewModel update => update.PickBackupFolderCommand.ExecuteAsync(null),
            RestoreBackupViewModel restore => restore.PickBackupFolderCommand.ExecuteAsync(null),
            VerifyBackupViewModel verify => verify.PickBackupFolderCommand.ExecuteAsync(null),
            _ => throw new ArgumentException($"Unknown page {page.GetType().Name}.", nameof(page)),
        };
    }

    private static void SetBackupPath(ExistingBackupViewModelBase page, string path)
    {
        if (page is UpdateBackupViewModel)
        {
            page.DestinationPath = path;
        }
        else
        {
            page.SourcePath = path;
        }
    }

    private static void SetOtherPath(ExistingBackupViewModelBase page, string path)
    {
        if (page is UpdateBackupViewModel)
        {
            page.SourcePath = path;
        }
        else
        {
            page.DestinationPath = path;
        }
    }

    private void DetectAt(string path, ManifestKind kind)
    {
        this.harness.Operations.DetectManifestKindAsync(path, Arg.Any<CancellationToken>()).Returns(kind);
    }
}
