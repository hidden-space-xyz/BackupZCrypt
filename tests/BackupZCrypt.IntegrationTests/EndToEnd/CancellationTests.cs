using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Application.Passwords;
using BackupZCrypt.IntegrationTests.Support;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.TestUtilities.FileSystem;
using BackupZCrypt.TestUtilities.Hosting;

namespace BackupZCrypt.IntegrationTests.EndToEnd;

/// <summary>
/// Cancels operations at precise moments of a real run, chosen through the file service rather than
/// by timing, and checks that no partial archive, partial file, or temporary file is left behind and
/// that the source and any previous backup are untouched.
/// </summary>
public sealed class CancellationTests
{
    [Fact]
    internal async Task CreateCancelledWhileReadingTheSourceRemovesEverythingItWrote()
    {
        using var workspace = new BackupWorkspace();
        WriteFiles(workspace, 6);
        var source = workspace.SourceSnapshot();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(BackupWorkspace.Token);
        workspace.Files.When(
            call => call.Operation == nameof(IFileOperationsService.OpenReadStream)
                && InterceptingFileOperations.IsUnder(call.Path, workspace.SourcePath),
            _ => cancellation.Cancel(),
            once: true
        );

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => workspace.Operations.CreateAsync(workspace.CreateRequest(), null, cancellation.Token)
        );

        Assert.False(Directory.Exists(workspace.BackupPath));
        DirectorySnapshot.AssertEquivalent(source, workspace.SourceSnapshot());
    }

    [Fact]
    internal async Task CreateOverABackupCancelledAsItsManifestIsPublishedLeavesThePreviousBackupIntact()
    {
        using var workspace = new BackupWorkspace();
        WriteFiles(workspace, 3);
        _ = (await workspace.CreateAsync()).Completed();
        var previousSource = workspace.SourceSnapshot();
        var previousBackup = workspace.BackupSnapshot();
        WriteFiles(workspace, 5, seed: 200);
        using var cancellation = CancelWhenManifestIsWritten(workspace);

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => workspace.Operations.CreateAsync(workspace.CreateRequest(proceed: true), null, cancellation.Token)
        );
        workspace.Files.ClearRules();
        _ = (await workspace.RestoreAsync()).Completed();

        DirectorySnapshot.AssertEquivalent(previousBackup, workspace.BackupSnapshot());
        DirectorySnapshot.AssertEquivalent(previousSource, workspace.RestoreSnapshot());
    }

    [Fact]
    internal async Task CreateRunAgainAfterItsValidationWasCancelledBacksUpTheSourceAsItNowIs()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(BackupWorkspace.Token);
        using var workspace = new BackupWorkspace(services => services.UseBreachChecker(new CancellingBreachChecker(cancellation)));
        WriteFiles(workspace, 2);
        var request = workspace.CreateRequest() with { CheckPasswordBreach = true };

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => workspace.Operations.CreateAsync(request, null, cancellation.Token)
        );
        File.Delete(workspace.SourceFile("file0.txt"));
        _ = workspace.WriteSource("added.txt", DeterministicData.CompressibleBytes(1_000, 500));

        var created = (await workspace.CreateAsync(request)).Completed();
        _ = (await workspace.RestoreAsync()).Completed();

        Assert.Empty(created.Errors);
        DirectorySnapshot.AssertEquivalent(workspace.SourceSnapshot(), workspace.RestoreSnapshot());
    }

    [Fact]
    internal async Task UpdateCancelledAsItsManifestIsPublishedLeavesThePreviousBackupIntact()
    {
        using var workspace = new BackupWorkspace();
        WriteFiles(workspace, 3);
        _ = (await workspace.CreateAsync()).Completed();
        var previousSource = workspace.SourceSnapshot();
        var previousBackup = workspace.BackupSnapshot();
        WriteFiles(workspace, 5, seed: 300);
        using var cancellation = CancelWhenManifestIsWritten(workspace);

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => workspace.Operations.UpdateAsync(workspace.UpdateRequest(), null, cancellation.Token)
        );
        workspace.Files.ClearRules();
        _ = (await workspace.RestoreAsync()).Completed();

        DirectorySnapshot.AssertEquivalent(previousBackup, workspace.BackupSnapshot());
        DirectorySnapshot.AssertEquivalent(previousSource, workspace.RestoreSnapshot());
    }

    [Fact]
    internal async Task UpdateCancelledWhileItRewritesAPackLeavesThePreviousBackupIntact()
    {
        using var workspace = new BackupWorkspace();
        WriteFiles(workspace, 3);
        _ = (await workspace.CreateAsync()).Completed();
        var previousSource = workspace.SourceSnapshot();
        var previousBackup = workspace.BackupSnapshot();
        File.Delete(workspace.SourceFile("file0.txt"));
        File.Delete(workspace.SourceFile("file1.txt"));
        _ = workspace.WriteSource("new.txt", DeterministicData.CompressibleBytes(20_000, 350));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(BackupWorkspace.Token);
        var packWrites = 0;
        workspace.Files.When(
            call => call.Operation == nameof(IFileOperationsService.WriteFileAtomicallyAsync)
                && InterceptingFileOperations.IsUnder(call.Path, workspace.ChunksPath)
                && Interlocked.Increment(ref packWrites) is 2,
            _ => cancellation.Cancel()
        );

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => workspace.Operations.UpdateAsync(workspace.UpdateRequest(proceed: true), null, cancellation.Token)
        );
        workspace.Files.ClearRules();
        _ = (await workspace.RestoreAsync()).Completed();

        Assert.Equal(2, packWrites);
        DirectorySnapshot.AssertEquivalent(previousBackup, workspace.BackupSnapshot());
        DirectorySnapshot.AssertEquivalent(previousSource, workspace.RestoreSnapshot());
    }

    [Fact]
    internal async Task RestoreCancelledPartwayLeavesOnlyCompleteFilesAndNoTemporaryFile()
    {
        using var workspace = new BackupWorkspace();
        WriteFiles(workspace, 8);
        _ = (await workspace.CreateAsync()).Completed();
        var source = workspace.SourceSnapshot();
        var backup = workspace.BackupSnapshot();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(BackupWorkspace.Token);
        var writes = 0;
        string? interrupted = null;
        workspace.Files.When(
            call => call.Operation == nameof(IFileOperationsService.WriteFileAtomicallyAsync)
                && InterceptingFileOperations.IsUnder(call.Path, workspace.RestorePath)
                && Interlocked.Increment(ref writes) is 3,
            call =>
            {
                interrupted = call.Path;
                cancellation.Cancel();
            }
        );

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => workspace.Operations.RestoreAsync(workspace.RestoreRequest(), null, cancellation.Token)
        );

        var restored = workspace.RestoreSnapshot();
        DirectorySnapshot.AssertEquivalent(backup, workspace.BackupSnapshot());
        Assert.Multiple(
            () => Assert.Empty(BackupWorkspace.TemporaryFiles(workspace.RestorePath)),
            () => Assert.NotNull(interrupted),
            () => Assert.False(File.Exists(interrupted)),
            () => Assert.InRange(restored.Files.Count, 0, 7),
            () => Assert.All(restored.Files, file => Assert.Equal(source.Files[file.Key], file.Value))
        );
    }

    [Fact]
    internal async Task VerifyCancelledWhileReadingAPackChangesNothing()
    {
        using var workspace = new BackupWorkspace();
        WriteFiles(workspace, 3);
        _ = (await workspace.CreateAsync()).Completed();
        var backup = workspace.BackupSnapshot();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(BackupWorkspace.Token);
        workspace.Files.When(
            call => call.Operation == nameof(IFileOperationsService.OpenRandomAccess),
            _ => cancellation.Cancel(),
            once: true
        );

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => workspace.Operations.VerifyAsync(workspace.VerifyRequest(), null, cancellation.Token)
        );

        DirectorySnapshot.AssertEquivalent(backup, workspace.BackupSnapshot());
    }

    [Theory]
    [InlineData("create")]
    [InlineData("update")]
    [InlineData("restore")]
    [InlineData("verify")]
    internal async Task OperationGivenACancelledTokenStopsBeforeWritingAnything(string operation)
    {
        using var workspace = new BackupWorkspace();
        WriteFiles(workspace, 2);

        if (operation is not "create")
        {
            _ = (await workspace.CreateAsync()).Completed();
            WriteFiles(workspace, 3, seed: 400);
        }

        var everything = DirectorySnapshot.Capture(workspace.Root.FullPath);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(BackupWorkspace.Token);
        await cancellation.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => operation switch
            {
                "create" => workspace.Operations.CreateAsync(workspace.CreateRequest(), null, cancellation.Token),
                "update" => workspace.Operations.UpdateAsync(workspace.UpdateRequest(), null, cancellation.Token),
                "restore" => workspace.Operations.RestoreAsync(workspace.RestoreRequest(), null, cancellation.Token),
                _ => workspace.Operations.VerifyAsync(workspace.VerifyRequest(), null, cancellation.Token),
            }
        );

        DirectorySnapshot.AssertEquivalent(everything, DirectorySnapshot.Capture(workspace.Root.FullPath));
    }

    private static void WriteFiles(BackupWorkspace workspace, int count, int seed = 100)
    {
        for (var index = 0; index < count; index++)
        {
            _ = workspace.WriteSource($"file{index}.txt", DeterministicData.CompressibleBytes(20_000 + index, seed + index));
        }
    }

    private static CancellationTokenSource CancelWhenManifestIsWritten(BackupWorkspace workspace)
    {
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(BackupWorkspace.Token);
        workspace.Files.When(
            call => call.Operation == nameof(IFileOperationsService.WriteFileAtomicallyAsync) && call.Path == workspace.ManifestPath,
            _ => cancellation.Cancel(),
            once: true
        );
        return cancellation;
    }

    /// <summary>
    /// A breach checker that cancels a run while it is consulted and finds no password breached.
    /// </summary>
    /// <param name="cancellation">The source of the token of the run to cancel.</param>
    private sealed class CancellingBreachChecker(CancellationTokenSource cancellation) : IPasswordBreachChecker
    {
        public async Task<PasswordBreachStatus> CheckAsync(string password, CancellationToken cancellationToken)
        {
            await cancellation.CancelAsync();
            cancellationToken.ThrowIfCancellationRequested();
            return PasswordBreachStatus.NotBreached;
        }
    }
}
