using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.IntegrationTests.Support;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.TestUtilities.FileSystem;

namespace BackupZCrypt.IntegrationTests.EndToEnd;

/// <summary>
/// Makes one file operation of a real run fail as a full disk, a denied access, a file held by another
/// program, or a failing device would, and checks the result each operation reports and the state it
/// leaves on disk.
/// </summary>
public sealed class FaultInjectionTests
{
    private static readonly string[] AllFiles = ["a.txt", "b.txt", "c.txt"];

    [Fact]
    internal async Task PackThatCannotBeWrittenFailsTheCreateAndLeavesNoFolderBehind()
    {
        using var workspace = new BackupWorkspace();
        WriteFiles(workspace);
        FailPackWrites(workspace, Faults.DiskFull);

        var result = await workspace.CreateAsync();

        Assert.Equal([$"UnexpectedErrorFormat({Faults.DiskFullMessage})"], result.FailureMessages());
        Assert.False(Directory.Exists(workspace.BackupPath));
    }

    [Fact]
    internal async Task PackThatCannotBeWrittenFailsTheUpdateAndLeavesThePreviousBackupIntact()
    {
        using var workspace = new BackupWorkspace();
        WriteFiles(workspace);
        _ = (await workspace.CreateAsync()).Completed();
        var previousSource = workspace.SourceSnapshot();
        var previousBackup = workspace.BackupSnapshot();
        WriteFiles(workspace, seed: 20);
        FailPackWrites(workspace, Faults.DiskFull);

        var result = await workspace.UpdateAsync();
        workspace.Files.ClearRules();
        _ = (await workspace.RestoreAsync()).Completed();

        Assert.Equal([$"UnexpectedErrorFormat({Faults.DiskFullMessage})"], result.FailureMessages());
        DirectorySnapshot.AssertEquivalent(previousBackup, workspace.BackupSnapshot());
        DirectorySnapshot.AssertEquivalent(previousSource, workspace.RestoreSnapshot());
    }

    [Fact]
    internal async Task ManifestThatCannotBeWrittenFailsTheCreateAndDeletesThePacksItWrote()
    {
        using var workspace = new BackupWorkspace();
        WriteFiles(workspace);
        workspace.Files.Fail(call => IsWrite(call) && call.Path == workspace.ManifestPath, Faults.AccessDenied);

        var result = await workspace.CreateAsync();

        Assert.Multiple(
            () => Assert.Equal([$"ManifestWriteFailedFormat({Faults.AccessDeniedMessage})"], result.FailureMessages()),
            () => Assert.Single(workspace.Files.PathsOf(nameof(IFileOperationsService.WriteFileAtomicallyAsync), workspace.ChunksPath)),
            () => Assert.False(Directory.Exists(workspace.BackupPath))
        );
    }

    [Fact]
    internal async Task ManifestThatCannotBeWrittenFailsTheUpdateAndLeavesThePreviousBackupIntact()
    {
        using var workspace = new BackupWorkspace();
        WriteFiles(workspace);
        _ = (await workspace.CreateAsync()).Completed();
        var previousSource = workspace.SourceSnapshot();
        var previousBackup = workspace.BackupSnapshot();
        WriteFiles(workspace, seed: 30);
        workspace.Files.Fail(call => IsWrite(call) && call.Path == workspace.ManifestPath, Faults.DiskFull);

        var result = await workspace.UpdateAsync();
        workspace.Files.ClearRules();
        _ = (await workspace.RestoreAsync()).Completed();

        Assert.Equal([$"ManifestWriteFailedFormat({Faults.DiskFullMessage})"], result.FailureMessages());
        DirectorySnapshot.AssertEquivalent(previousBackup, workspace.BackupSnapshot());
        DirectorySnapshot.AssertEquivalent(previousSource, workspace.RestoreSnapshot());
        Assert.Empty(BackupWorkspace.TemporaryFiles(workspace.BackupPath));
    }

    [Fact]
    internal async Task UpdateThatOnlyRemovesFilesSucceedsAndFreesDeadPacksWhenTheDiskIsTooFullToRewriteOne()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("removed-alone.bin", DeterministicData.RandomBytes(64_000, 120));
        _ = (await workspace.CreateAsync()).Completed();
        var deadPack = Assert.Single(workspace.PackFiles());
        _ = workspace.WriteSource("removed.bin", DeterministicData.RandomBytes(64_000, 121));
        _ = workspace.WriteSource("kept.bin", DeterministicData.RandomBytes(64_000, 122));
        _ = (await workspace.UpdateAsync()).Completed();
        var halfDeadPack = Assert.Single(workspace.PackFiles(), pack => pack != deadPack);
        File.Delete(workspace.SourceFile("removed-alone.bin"));
        File.Delete(workspace.SourceFile("removed.bin"));
        workspace.Files.ClearCalls();
        FailPackWrites(workspace, Faults.DiskFull);

        var updated = (await workspace.UpdateAsync(workspace.UpdateRequest(proceed: true))).Completed();
        var attemptedPacks = workspace.Files.PathsOf(nameof(IFileOperationsService.WriteFileAtomicallyAsync), workspace.ChunksPath);
        workspace.Files.ClearRules();
        _ = (await workspace.RestoreAsync()).Completed();

        DirectorySnapshot.AssertEquivalent(workspace.SourceSnapshot(), workspace.RestoreSnapshot());
        Assert.Multiple(
            () => Assert.Equal(new UpdateSummary(1, 2), updated.Update),
            () => Assert.Empty(updated.Errors),
            () => Assert.Single(attemptedPacks),
            () => Assert.Equal([halfDeadPack], workspace.PackFiles())
        );
    }

    [Fact]
    internal async Task ManifestThatCannotBeWrittenAfterAPackWasRewrittenLeavesThePreviousBackupIntact()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("removed.bin", DeterministicData.RandomBytes(64_000, 123));
        _ = workspace.WriteSource("kept.bin", DeterministicData.RandomBytes(64_000, 124));
        _ = (await workspace.CreateAsync()).Completed();
        var previousSource = workspace.SourceSnapshot();
        var previousBackup = workspace.BackupSnapshot();
        File.Delete(workspace.SourceFile("removed.bin"));
        workspace.Files.ClearCalls();
        workspace.Files.Fail(call => IsWrite(call) && call.Path == workspace.ManifestPath, Faults.DiskFull);

        var result = await workspace.UpdateAsync(workspace.UpdateRequest(proceed: true));
        var rewrittenPacks = workspace.Files.PathsOf(nameof(IFileOperationsService.WriteFileAtomicallyAsync), workspace.ChunksPath);
        workspace.Files.ClearRules();
        _ = (await workspace.RestoreAsync()).Completed();

        Assert.Equal([$"ManifestWriteFailedFormat({Faults.DiskFullMessage})"], result.FailureMessages());
        Assert.Single(rewrittenPacks);
        DirectorySnapshot.AssertEquivalent(previousBackup, workspace.BackupSnapshot());
        DirectorySnapshot.AssertEquivalent(previousSource, workspace.RestoreSnapshot());
    }

    [Fact]
    internal async Task FileHeldByAnotherProgramIsReportedAndEveryOtherFileIsBackedUp()
    {
        using var workspace = new BackupWorkspace();
        WriteFiles(workspace);
        workspace.Files.Fail(call => IsSourceRead(workspace, call, "b.txt"), Faults.SharingViolation);

        var created = (await workspace.CreateAsync()).Completed();
        _ = (await workspace.RestoreAsync()).Completed();

        Assert.Multiple(
            () => Assert.Equal(["FileBackupErrorFormat(b.txt, ReasonFileInUse)"], Messages.Describe(created.Errors)),
            () => Assert.Equal(3, created.TotalFiles),
            () => Assert.Equal(2, created.ProcessedFiles),
            () => Assert.Equal(["a.txt", "c.txt"], workspace.RestoreSnapshot().Files.Keys),
            () => Assert.All(workspace.RestoreSnapshot().Files, file => Assert.Equal(workspace.SourceSnapshot().Files[file.Key], file.Value))
        );
    }

    [Fact]
    internal async Task FileDeletedAfterTheSourceWasScannedIsReportedAndTheOthersAreBackedUp()
    {
        using var workspace = new BackupWorkspace();
        WriteFiles(workspace);
        workspace.Files.When(
            call => call.Operation == nameof(IFileOperationsService.CreateDirectoryAsync) && call.Path == workspace.ChunksPath,
            _ => File.Delete(workspace.SourceFile("b.txt")),
            once: true
        );

        var created = (await workspace.CreateAsync()).Completed();
        var manifest = await workspace.ReadManifestAsync();

        Assert.Multiple(
            () => Assert.Equal(["FileBackupErrorFormat(b.txt, ReasonFileNotFound)"], Messages.Describe(created.Errors)),
            () => Assert.Equal(3, created.TotalFiles),
            () => Assert.Equal(2, created.ProcessedFiles),
            () => Assert.Equal(["a.txt", "c.txt"], manifest.Files.Select(static file => file.OriginalPath))
        );
    }

    [Fact]
    internal async Task CreateOverABackupWhoseSourceDisappearsWhileItIsReadLeavesThePreviousBackupIntact()
    {
        using var workspace = new BackupWorkspace();
        WriteFiles(workspace);
        _ = (await workspace.CreateAsync()).Completed();
        var previousSource = workspace.SourceSnapshot();
        var previousBackup = workspace.BackupSnapshot();
        WriteFiles(workspace, seed: 50);
        var disconnected = false;
        workspace.Files.When(
            call => IsSourceRead(workspace, call, "c.txt"),
            _ =>
            {
                Volatile.Write(ref disconnected, true);
                throw Faults.DeviceError();
            }
        );
        workspace.Files.Fail(
            call => Volatile.Read(ref disconnected)
                && call.Operation == nameof(IFileOperationsService.GetDirectoryEntryNames)
                && call.Path == workspace.SourcePath,
            Faults.DeviceError
        );

        var result = await workspace.CreateAsync(workspace.CreateRequest(proceed: true));
        workspace.Files.ClearRules();
        _ = (await workspace.RestoreAsync()).Completed();

        Assert.Equal(["SourcePathNotExist"], result.FailureMessages());
        DirectorySnapshot.AssertEquivalent(previousBackup, workspace.BackupSnapshot());
        DirectorySnapshot.AssertEquivalent(previousSource, workspace.RestoreSnapshot());
    }

    [Fact]
    internal async Task CreateOverABackupWithAnUnreadableFileReplacesItAndReportsTheFile()
    {
        using var workspace = new BackupWorkspace();
        WriteFiles(workspace);
        _ = (await workspace.CreateAsync()).Completed();
        var previousPack = Assert.Single(workspace.PackFiles());
        WriteFiles(workspace, seed: 60);
        workspace.Files.Fail(call => IsSourceRead(workspace, call, "c.txt"), Faults.DeviceError);

        var replaced = (await workspace.CreateAsync(workspace.CreateRequest(proceed: true))).Completed();
        _ = (await workspace.RestoreAsync()).Completed();

        Assert.Multiple(
            () => Assert.Equal(
                [$"FileBackupErrorFormat(c.txt, ReasonIoErrorFormat({Faults.DeviceErrorMessage}))"],
                Messages.Describe(replaced.Errors)
            ),
            () => Assert.Equal(3, replaced.TotalFiles),
            () => Assert.Equal(2, replaced.ProcessedFiles),
            () => Assert.NotEqual(previousPack, Assert.Single(workspace.PackFiles())),
            () => Assert.Equal(["a.txt", "b.txt"], workspace.RestoreSnapshot().Files.Keys),
            () => Assert.All(workspace.RestoreSnapshot().Files, file => Assert.Equal(workspace.SourceSnapshot().Files[file.Key], file.Value))
        );
    }

    [Fact]
    internal async Task CreateThatCannotReadAnyFileFailsAndLeavesNoFolderBehind()
    {
        using var workspace = new BackupWorkspace();
        WriteFiles(workspace);
        workspace.Files.Fail(call => IsSourceRead(workspace, call), Faults.AccessDenied);

        var result = await workspace.CreateAsync();

        Assert.Equal(
            [
                "AllFilesFailed",
                "FileBackupErrorFormat(a.txt, ReasonAccessDenied)",
                "FileBackupErrorFormat(b.txt, ReasonAccessDenied)",
                "FileBackupErrorFormat(c.txt, ReasonAccessDenied)",
            ],
            result.FailureMessages()
        );
        Assert.False(Directory.Exists(workspace.BackupPath));
    }

    [Fact]
    internal async Task FailedCreateIntoANewNestedFolderRemovesEveryFolderItCreated()
    {
        using var workspace = new BackupWorkspace();
        WriteFiles(workspace);
        workspace.Files.Fail(call => IsSourceRead(workspace, call), Faults.AccessDenied);
        var destination = workspace.Root.Combine("new", "nested", "archive");

        var result = await workspace.CreateAsync(workspace.CreateRequest() with { DestinationPath = destination });

        Assert.Equal("AllFilesFailed", result.FailureMessages()[0]);
        Assert.False(Directory.Exists(workspace.Root.Combine("new")));
    }

    [Fact]
    internal async Task DeviceErrorPartwayThroughALargeFileRecordsNoEntryForIt()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("large.bin", DeterministicData.RandomBytes(BackupConstants.MaximumChunkSize + (512 * 1024), 110));
        _ = workspace.WriteSource("small.txt", DeterministicData.CompressibleBytes(2_000, 111));
        workspace.Files.ReadStreamWrapper = (path, stream) =>
            path == workspace.SourceFile("large.bin")
                ? new FailingReadStream(stream, BackupConstants.MaximumChunkSize + 1, Faults.DeviceError)
                : stream;

        var created = (await workspace.CreateAsync()).Completed();
        var manifest = await workspace.ReadManifestAsync();
        var verified = (await workspace.VerifyAsync()).Completed();
        _ = (await workspace.RestoreAsync()).Completed();

        Assert.Multiple(
            () => Assert.Equal(
                [$"FileBackupErrorFormat(large.bin, ReasonIoErrorFormat({Faults.DeviceErrorMessage}))"],
                Messages.Describe(created.Errors)
            ),
            () => Assert.Equal(1, created.ProcessedFiles),
            () => Assert.Equal(["small.txt"], manifest.Files.Select(static file => file.OriginalPath)),
            () => Assert.Equal(1, verified.ProcessedFiles),
            () => Assert.Empty(verified.Errors),
            () => Assert.Equal(["small.txt"], workspace.RestoreSnapshot().Files.Keys)
        );
    }

    [Fact]
    internal async Task RestoredFileThatCannotBeWrittenIsReportedAndTheOthersAreRestored()
    {
        using var workspace = new BackupWorkspace();
        WriteFiles(workspace);
        _ = (await workspace.CreateAsync()).Completed();
        workspace.Files.Fail(call => IsWrite(call) && call.Path == Path.Join(workspace.RestorePath, "b.txt"), Faults.AccessDenied);

        var restored = (await workspace.RestoreAsync()).Completed();

        Assert.Multiple(
            () => Assert.Equal(["DecryptionErrorFormat(b.txt, ReasonAccessDenied)"], Messages.Describe(restored.Errors)),
            () => Assert.Equal(3, restored.TotalFiles),
            () => Assert.Equal(2, restored.ProcessedFiles),
            () => Assert.Equal(["a.txt", "c.txt"], workspace.RestoreSnapshot().Files.Keys),
            () => Assert.All(workspace.RestoreSnapshot().Files, file => Assert.Equal(workspace.SourceSnapshot().Files[file.Key], file.Value)),
            () => Assert.Empty(BackupWorkspace.TemporaryFiles(workspace.RestorePath))
        );
    }

    [Fact]
    internal async Task RestoreThatCannotWriteAnyFileFails()
    {
        using var workspace = new BackupWorkspace();
        WriteFiles(workspace);
        _ = (await workspace.CreateAsync()).Completed();
        workspace.Files.Fail(call => IsWrite(call) && InterceptingFileOperations.IsUnder(call.Path, workspace.RestorePath), Faults.DiskFull);

        var result = await workspace.RestoreAsync();

        Assert.Equal(
            [
                "AllFilesFailed",
                "DecryptionErrorFormat(a.txt, ReasonDiskFull)",
                "DecryptionErrorFormat(b.txt, ReasonDiskFull)",
                "DecryptionErrorFormat(c.txt, ReasonDiskFull)",
            ],
            result.FailureMessages()
        );
        Assert.Empty(Directory.GetFileSystemEntries(workspace.RestorePath));
    }

    [Fact]
    internal async Task PackThatCannotBeOpenedDuringVerifyIsReportedButNotSetAsideAsDamaged()
    {
        using var workspace = new BackupWorkspace();
        WriteFiles(workspace);
        _ = workspace.WriteSource("empty.txt", []);
        _ = (await workspace.CreateAsync()).Completed();
        var backup = workspace.BackupSnapshot();
        workspace.Files.Fail(static call => call.Operation == nameof(IFileOperationsService.OpenRandomAccess), Faults.DeviceError);

        var verified = (await workspace.VerifyAsync()).Completed();

        DirectorySnapshot.AssertEquivalent(backup, workspace.BackupSnapshot());
        Assert.Multiple(
            () => Assert.Equal(
                AllFiles.Select(static path => $"IntegrityErrorFormat({path}, ReasonIoErrorFormat({Faults.DeviceErrorMessage}))"),
                Messages.Describe(verified.Errors)
            ),
            () => Assert.Empty(verified.Warnings),
            () => Assert.Equal(1, verified.ProcessedFiles)
        );
    }

    [Fact]
    internal async Task PackThatCannotBeDeletedAfterAReplacingCreateIsPrunedByTheNextRun()
    {
        using var workspace = new BackupWorkspace();
        WriteFiles(workspace);
        _ = (await workspace.CreateAsync()).Completed();
        var oldPack = Assert.Single(workspace.PackFiles());
        WriteFiles(workspace, seed: 40);
        workspace.Files.Fail(
            call => call.Operation == nameof(IFileOperationsService.DeleteFile) && call.Path == oldPack,
            Faults.SharingViolation
        );

        var replaced = (await workspace.CreateAsync(workspace.CreateRequest(proceed: true))).Completed();
        var packsAfterReplace = workspace.PackFiles();
        workspace.Files.ClearRules();
        _ = (await workspace.UpdateAsync()).Completed();
        _ = (await workspace.RestoreAsync()).Completed();

        DirectorySnapshot.AssertEquivalent(workspace.SourceSnapshot(), workspace.RestoreSnapshot());
        Assert.Multiple(
            () => Assert.Empty(replaced.Errors),
            () => Assert.Equal(2, packsAfterReplace.Length),
            () => Assert.Contains(oldPack, packsAfterReplace),
            () => Assert.DoesNotContain(oldPack, workspace.PackFiles()),
            () => Assert.Single(workspace.PackFiles())
        );
    }

    private static void WriteFiles(BackupWorkspace workspace, int seed = 10)
    {
        _ = workspace.WriteSource("a.txt", DeterministicData.CompressibleBytes(9_000 + seed, seed));
        _ = workspace.WriteSource("b.txt", DeterministicData.CompressibleBytes(8_000 + seed, seed + 1));
        _ = workspace.WriteSource("c.txt", DeterministicData.CompressibleBytes(7_000 + seed, seed + 2));
    }

    private static void FailPackWrites(BackupWorkspace workspace, Func<Exception> fault)
    {
        workspace.Files.Fail(call => IsWrite(call) && InterceptingFileOperations.IsUnder(call.Path, workspace.ChunksPath), fault);
    }

    private static bool IsWrite(FileCall call)
    {
        return call.Operation == nameof(IFileOperationsService.WriteFileAtomicallyAsync);
    }

    private static bool IsSourceRead(BackupWorkspace workspace, FileCall call, string? relativePath = null)
    {
        return call.Operation == nameof(IFileOperationsService.OpenReadStream)
            && (relativePath is null
                ? InterceptingFileOperations.IsUnder(call.Path, workspace.SourcePath)
                : call.Path == workspace.SourceFile(relativePath));
    }
}
