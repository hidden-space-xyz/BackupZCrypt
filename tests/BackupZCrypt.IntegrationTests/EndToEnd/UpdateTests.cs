using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.IntegrationTests.Support;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.TestUtilities.FileSystem;

namespace BackupZCrypt.IntegrationTests.EndToEnd;

/// <summary>
/// Updates archives through the real service graph on the real file system, checking what an update
/// rewrites, keeps, removes, and asks about first.
/// </summary>
public sealed class UpdateTests
{
    [Fact]
    internal async Task UpdateRereadsOnlyNewAndChangedFilesAndKeepsTheExistingPackUntouched()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("keep.bin", DeterministicData.RandomBytes(400_000, 31));
        _ = workspace.WriteSource("folder/keep-too.txt", DeterministicData.CompressibleBytes(3_000, 32));
        _ = workspace.WriteSource("change.txt", DeterministicData.CompressibleBytes(10_000, 33));
        _ = (await workspace.CreateAsync()).Completed();
        var originalPack = Assert.Single(workspace.PackFiles());
        var originalPackBytes = await File.ReadAllBytesAsync(originalPack, BackupWorkspace.Token);

        _ = workspace.WriteSource("change.txt", DeterministicData.CompressibleBytes(12_000, 34));
        _ = workspace.WriteSource("added.txt", DeterministicData.CompressibleBytes(7_000, 35));
        workspace.Files.ClearCalls();

        var updated = (await workspace.UpdateAsync()).Completed();
        var sourceReads = workspace.Files.PathsOf(nameof(IFileOperationsService.OpenReadStream), workspace.SourcePath);
        _ = (await workspace.RestoreAsync()).Completed();

        DirectorySnapshot.AssertEquivalent(workspace.SourceSnapshot(), workspace.RestoreSnapshot());
        Assert.Multiple(
            () => Assert.Equal(2, updated.TotalFiles),
            () => Assert.Equal(2, updated.ProcessedFiles),
            () => Assert.Equal(12_000 + 7_000, updated.TotalBytes),
            () => Assert.Equal(new UpdateSummary(2, 0), updated.Update),
            () => Assert.Empty(updated.Errors),
            () => Assert.Equal([workspace.SourceFile("added.txt"), workspace.SourceFile("change.txt")], sourceReads),
            () => Assert.Equal(originalPackBytes, File.ReadAllBytes(originalPack)),
            () => Assert.Equal(2, workspace.PackFiles().Length)
        );
    }

    [Fact]
    internal async Task UpdateThatRemovesFilesAsksFirstAndChangesNothingUntilConfirmed()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("a.txt", DeterministicData.CompressibleBytes(2_000, 41));
        _ = workspace.WriteSource("b/c.txt", DeterministicData.CompressibleBytes(2_000, 42));
        _ = workspace.WriteSource("keep.txt", DeterministicData.CompressibleBytes(2_000, 43));
        _ = (await workspace.CreateAsync()).Completed();
        File.Delete(workspace.SourceFile("a.txt"));
        File.Delete(workspace.SourceFile(Path.Join("b", "c.txt")));
        var before = workspace.BackupSnapshot();

        var pending = (await workspace.UpdateAsync()).PendingWarnings();
        var unchanged = workspace.BackupSnapshot();
        var updated = (await workspace.UpdateAsync(workspace.UpdateRequest(proceed: true))).Completed();
        var manifest = await workspace.ReadManifestAsync();
        _ = (await workspace.RestoreAsync()).Completed();

        DirectorySnapshot.AssertEquivalent(before, unchanged);
        DirectorySnapshot.AssertEquivalent(workspace.SourceSnapshot(), workspace.RestoreSnapshot());
        Assert.Multiple(
            () => Assert.Equal(["UpdateRemovesFilesFormat(2, [a.txt|b/c.txt])"], pending),
            () => Assert.Equal(0, updated.TotalFiles),
            () => Assert.Equal(new UpdateSummary(1, 2), updated.Update),
            () => Assert.Empty(updated.Errors),
            () => Assert.Equal(["keep.txt"], manifest.Files.Select(static file => file.OriginalPath)),
            () => Assert.Equal(["b"], manifest.Directories)
        );
    }

    [Fact]
    internal async Task UpdateFromAFolderSharingNoFileWithTheBackupAsksFirst()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("x.txt", DeterministicData.CompressibleBytes(1_000, 44));
        _ = workspace.WriteSource("y.txt", DeterministicData.CompressibleBytes(1_000, 45));
        _ = (await workspace.CreateAsync()).Completed();
        File.Delete(workspace.SourceFile("x.txt"));
        File.Delete(workspace.SourceFile("y.txt"));
        _ = workspace.WriteSource("unrelated.txt", DeterministicData.CompressibleBytes(1_000, 46));
        var before = workspace.BackupSnapshot();

        var pending = (await workspace.UpdateAsync()).PendingWarnings();

        Assert.Equal(["UpdateSourceMismatchFormat(2)"], pending);
        DirectorySnapshot.AssertEquivalent(before, workspace.BackupSnapshot());
    }

    [Fact]
    internal async Task UpdateWithNothingChangedReadsNoFileAndKeepsEveryPack()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("a.txt", DeterministicData.CompressibleBytes(3_000, 47));
        _ = workspace.WriteSource("nested/b.bin", DeterministicData.RandomBytes(3_000, 48));
        _ = workspace.WriteSource("empty.txt", []);
        _ = (await workspace.CreateAsync()).Completed();
        var packs = DirectorySnapshot.Capture(workspace.ChunksPath);
        workspace.Files.ClearCalls();

        var updated = (await workspace.UpdateAsync()).Completed();
        _ = (await workspace.RestoreAsync()).Completed();

        DirectorySnapshot.AssertEquivalent(packs, DirectorySnapshot.Capture(workspace.ChunksPath));
        DirectorySnapshot.AssertEquivalent(workspace.SourceSnapshot(), workspace.RestoreSnapshot());
        Assert.Multiple(
            () => Assert.Equal(0, updated.TotalFiles),
            () => Assert.Equal(0, updated.ProcessedFiles),
            () => Assert.Equal(0, updated.TotalBytes),
            () => Assert.Equal(new UpdateSummary(3, 0), updated.Update),
            () => Assert.Empty(workspace.Files.PathsOf(nameof(IFileOperationsService.OpenReadStream), workspace.SourcePath))
        );
    }

    [Fact]
    internal async Task ReadOnlyFlagSetOnAnUnchangedFileIsRecordedWithoutReadingTheFile()
    {
        using var workspace = new BackupWorkspace();
        var path = workspace.WriteSource("a.txt", DeterministicData.CompressibleBytes(2_000, 74));
        _ = (await workspace.CreateAsync()).Completed();
        var modified = File.GetLastWriteTimeUtc(path);
        File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
        File.SetLastWriteTimeUtc(path, modified);
        workspace.Files.ClearCalls();

        var updated = (await workspace.UpdateAsync()).Completed();
        var sourceReads = workspace.Files.PathsOf(nameof(IFileOperationsService.OpenReadStream), workspace.SourcePath);
        _ = (await workspace.RestoreAsync()).Completed();

        Assert.Multiple(
            () => Assert.Equal(new UpdateSummary(1, 0), updated.Update),
            () => Assert.Empty(sourceReads),
            () => Assert.True(File.GetAttributes(Path.Join(workspace.RestorePath, "a.txt")).HasFlag(FileAttributes.ReadOnly))
        );
    }

    [Fact]
    internal async Task FileWhoseModificationTimeAloneChangedIsReadAgainButStoresNothingNew()
    {
        using var workspace = new BackupWorkspace();
        var touched = workspace.WriteSource("touched.txt", DeterministicData.CompressibleBytes(8_000, 49));
        _ = workspace.WriteSource("other.txt", DeterministicData.CompressibleBytes(8_000, 50));
        _ = (await workspace.CreateAsync()).Completed();
        var packs = DirectorySnapshot.Capture(workspace.ChunksPath);
        var newTime = new DateTime(2020, 6, 7, 8, 9, 10, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(touched, newTime);

        var updated = (await workspace.UpdateAsync()).Completed();
        _ = (await workspace.RestoreAsync()).Completed();

        DirectorySnapshot.AssertEquivalent(packs, DirectorySnapshot.Capture(workspace.ChunksPath));
        Assert.Multiple(
            () => Assert.Equal(1, updated.ProcessedFiles),
            () => Assert.Equal(new UpdateSummary(1, 0), updated.Update),
            () => Assert.Equal(newTime, File.GetLastWriteTimeUtc(Path.Join(workspace.RestorePath, "touched.txt")))
        );
    }

    [Fact]
    internal async Task UpdateRewritesAPackMostlyHeldByRemovedFilesAndDeletesTheOldOne()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("removed.bin", DeterministicData.RandomBytes(64_000, 51));
        _ = workspace.WriteSource("kept.bin", DeterministicData.RandomBytes(64_000, 52));
        _ = (await workspace.CreateAsync()).Completed();
        var oldPack = Assert.Single(workspace.PackFiles());
        var oldPackLength = new FileInfo(oldPack).Length;
        File.Delete(workspace.SourceFile("removed.bin"));

        var updated = (await workspace.UpdateAsync(workspace.UpdateRequest(proceed: true))).Completed();
        var newPack = Assert.Single(workspace.PackFiles());
        var verified = (await workspace.VerifyAsync()).Completed();
        _ = (await workspace.RestoreAsync()).Completed();

        DirectorySnapshot.AssertEquivalent(workspace.SourceSnapshot(), workspace.RestoreSnapshot());
        Assert.Multiple(
            () => Assert.Equal(new UpdateSummary(1, 1), updated.Update),
            () => Assert.NotEqual(oldPack, newPack),
            () => Assert.InRange(new FileInfo(newPack).Length, 64_000, oldPackLength - 32_000),
            () => Assert.Equal(1, verified.ProcessedFiles),
            () => Assert.Empty(verified.Errors)
        );
    }

    [Fact]
    internal async Task UpdateLeavesAPackWhoseLiveChunkIsDamagedInPlaceForVerificationToReport()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("removed.bin", DeterministicData.RandomBytes(64_000, 53));
        _ = workspace.WriteSource("kept.bin", DeterministicData.RandomBytes(64_000, 54));
        _ = (await workspace.CreateAsync()).Completed();
        var pack = Assert.Single(workspace.PackFiles());
        var kept = (await workspace.ReadManifestAsync()).Files.Single(static file => file.OriginalPath == "kept.bin").Chunks[0];
        await ArchiveDamage.FlipByteAsync(pack, kept.Offset + (kept.Length / 2));
        File.Delete(workspace.SourceFile("removed.bin"));

        var updated = (await workspace.UpdateAsync(workspace.UpdateRequest(proceed: true))).Completed();
        var packsAfterUpdate = workspace.PackFiles();
        var verified = (await workspace.VerifyAsync()).Completed();

        Assert.Multiple(
            () => Assert.Equal(new UpdateSummary(1, 1), updated.Update),
            () => Assert.Empty(updated.Errors),
            () => Assert.Equal([pack], packsAfterUpdate),
            () => Assert.Equal(["IntegrityErrorFormat(kept.bin, ReasonDataCorrupted)"], Messages.Describe(verified.Errors))
        );
    }

    [Fact]
    internal async Task FileThatCannotBeReadKeepsItsPreviousVersionInTheBackup()
    {
        using var workspace = new BackupWorkspace();
        var previous = DeterministicData.CompressibleBytes(4_000, 55);
        _ = workspace.WriteSource("locked.txt", previous);
        _ = workspace.WriteSource("free.txt", DeterministicData.CompressibleBytes(4_000, 56));
        _ = (await workspace.CreateAsync()).Completed();
        _ = workspace.WriteSource("locked.txt", DeterministicData.CompressibleBytes(5_000, 57));
        var current = workspace.WriteSource("free.txt", DeterministicData.CompressibleBytes(5_000, 58));
        workspace.Files.Fail(
            call => call.Operation == nameof(IFileOperationsService.OpenReadStream) && call.Path == workspace.SourceFile("locked.txt"),
            Faults.SharingViolation
        );

        var updated = (await workspace.UpdateAsync()).Completed();
        _ = (await workspace.RestoreAsync()).Completed();

        Assert.Multiple(
            () => Assert.Equal(["FileBackupErrorFormat(locked.txt, ReasonFileInUse)"], Messages.Describe(updated.Errors)),
            () => Assert.Equal(2, updated.TotalFiles),
            () => Assert.Equal(1, updated.ProcessedFiles),
            () => Assert.Equal(new UpdateSummary(0, 0), updated.Update),
            () => Assert.Equal(previous, File.ReadAllBytes(Path.Join(workspace.RestorePath, "locked.txt"))),
            () => Assert.Equal(File.ReadAllBytes(current), File.ReadAllBytes(Path.Join(workspace.RestorePath, "free.txt")))
        );
    }

    [Fact]
    internal async Task FilesInAFolderThatBecameUnreadableAreKeptRatherThanRemoved()
    {
        using var workspace = new BackupWorkspace();
        var inner = DeterministicData.CompressibleBytes(3_000, 59);
        _ = workspace.WriteSource("locked/inner.txt", inner);
        _ = workspace.CreateSourceDirectory("locked/empty-inner");
        _ = workspace.WriteSource("open.txt", DeterministicData.CompressibleBytes(3_000, 60));
        _ = (await workspace.CreateAsync()).Completed();
        var current = DeterministicData.CompressibleBytes(3_500, 61);
        _ = workspace.WriteSource("open.txt", current);
        using var denial = DirectoryAccess.DenyListingOrSkip(workspace.SourceFile("locked"));

        var pending = (await workspace.UpdateAsync()).PendingWarnings();
        var updated = (await workspace.UpdateAsync(workspace.UpdateRequest(proceed: true))).Completed();
        var manifest = await workspace.ReadManifestAsync();
        _ = (await workspace.RestoreAsync()).Completed();

        Assert.Multiple(
            () => Assert.Equal(["SourceInaccessibleFoldersFormat(1, [locked])"], pending),
            () => Assert.Equal(["InaccessibleFolderFormat(locked, ReasonAccessDenied)"], Messages.Describe(updated.Errors)),
            () => Assert.Equal(1, updated.ProcessedFiles),
            () => Assert.Equal(new UpdateSummary(1, 0), updated.Update),
            () => Assert.Equal(["locked/empty-inner"], manifest.Directories),
            () => Assert.Equal(inner, File.ReadAllBytes(Path.Join(workspace.RestorePath, "locked", "inner.txt"))),
            () => Assert.True(Directory.Exists(Path.Join(workspace.RestorePath, "locked", "empty-inner"))),
            () => Assert.Equal(current, File.ReadAllBytes(Path.Join(workspace.RestorePath, "open.txt")))
        );
    }

    [Fact]
    internal async Task FileThatVanishesAfterTheSourceWasScannedKeepsItsPreviousVersion()
    {
        using var workspace = new BackupWorkspace();
        var previous = DeterministicData.CompressibleBytes(2_000, 66);
        _ = workspace.WriteSource("stays.txt", DeterministicData.CompressibleBytes(2_000, 67));
        _ = workspace.WriteSource("vanishes.txt", previous);
        _ = (await workspace.CreateAsync()).Completed();
        _ = workspace.WriteSource("vanishes.txt", DeterministicData.CompressibleBytes(2_500, 68));
        workspace.Files.When(
            call => call.Operation == nameof(IFileOperationsService.ReadAllBytesBoundedAsync) && call.Path == workspace.ManifestPath,
            _ => File.Delete(workspace.SourceFile("vanishes.txt")),
            once: true
        );

        var updated = (await workspace.UpdateAsync(workspace.UpdateRequest(proceed: true))).Completed();
        _ = (await workspace.RestoreAsync()).Completed();

        Assert.Multiple(
            () => Assert.Equal(["FileBackupErrorFormat(vanishes.txt, ReasonFileNotFound)"], Messages.Describe(updated.Errors)),
            () => Assert.Equal(1, updated.TotalFiles),
            () => Assert.Equal(0, updated.ProcessedFiles),
            () => Assert.Equal(new UpdateSummary(1, 0), updated.Update),
            () => Assert.Equal(previous, File.ReadAllBytes(Path.Join(workspace.RestorePath, "vanishes.txt")))
        );
    }

    [Fact]
    internal async Task UpdateRecordsTheFoldersThatAreEmptyNowAndForgetsTheOnesThatGainedAFile()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("docs/a.txt", DeterministicData.CompressibleBytes(1_000, 69));
        _ = workspace.WriteSource("docs/b.txt", DeterministicData.CompressibleBytes(1_000, 70));
        _ = workspace.CreateSourceDirectory("photos");
        _ = workspace.CreateSourceDirectory("docs/drafts");
        _ = (await workspace.CreateAsync()).Completed();
        var before = (await workspace.ReadManifestAsync()).Directories;
        _ = workspace.WriteSource("photos/new.txt", DeterministicData.CompressibleBytes(1_000, 71));
        _ = workspace.CreateSourceDirectory("archive/2020");

        _ = (await workspace.UpdateAsync()).Completed();
        var after = (await workspace.ReadManifestAsync()).Directories;
        _ = (await workspace.RestoreAsync()).Completed();

        DirectorySnapshot.AssertEquivalent(workspace.SourceSnapshot(), workspace.RestoreSnapshot());
        Assert.Multiple(
            () => Assert.Equal(["docs/drafts", "photos"], before),
            () => Assert.Equal(["archive/2020", "docs/drafts"], after)
        );
    }

    [Fact]
    internal async Task PackWhoseSizeCannotBeReadIsNotTrustedAndItsChunksAreStoredAgain()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("a.txt", DeterministicData.CompressibleBytes(3_000, 72));
        _ = workspace.WriteSource("b.txt", DeterministicData.CompressibleBytes(3_000, 73));
        _ = (await workspace.CreateAsync()).Completed();
        var oldPack = Assert.Single(workspace.PackFiles());
        workspace.Files.Fail(
            call => call.Operation == nameof(IFileOperationsService.GetFileSize) && call.Path == oldPack,
            Faults.AccessDenied
        );

        var updated = (await workspace.UpdateAsync()).Completed();
        workspace.Files.ClearRules();
        var newPack = Assert.Single(workspace.PackFiles());
        var verified = (await workspace.VerifyAsync()).Completed();

        Assert.Multiple(
            () => Assert.Equal(2, updated.ProcessedFiles),
            () => Assert.Equal(new UpdateSummary(0, 0), updated.Update),
            () => Assert.NotEqual(oldPack, newPack),
            () => Assert.Equal(2, verified.ProcessedFiles),
            () => Assert.Empty(verified.Errors)
        );
    }

    [Fact]
    internal async Task UpdateRebuildsChunksWhosePackWentMissingFromTheSource()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("a.txt", DeterministicData.CompressibleBytes(5_000, 62));
        _ = workspace.WriteSource("b.bin", DeterministicData.RandomBytes(5_000, 63));
        _ = workspace.WriteSource("empty.txt", []);
        _ = (await workspace.CreateAsync()).Completed();
        File.Delete(Assert.Single(workspace.PackFiles()));

        var updated = (await workspace.UpdateAsync()).Completed();
        var verified = (await workspace.VerifyAsync()).Completed();
        _ = (await workspace.RestoreAsync()).Completed();

        DirectorySnapshot.AssertEquivalent(workspace.SourceSnapshot(), workspace.RestoreSnapshot());
        Assert.Multiple(
            () => Assert.Equal(2, updated.ProcessedFiles),
            () => Assert.Equal(new UpdateSummary(1, 0), updated.Update),
            () => Assert.Empty(updated.Errors),
            () => Assert.Equal(3, verified.ProcessedFiles),
            () => Assert.Empty(verified.Errors),
            () => Assert.Single(workspace.PackFiles())
        );
    }

    [Fact]
    internal async Task EntryKeptForAnUnreadableFileFollowsItsChunkWhenAnotherFileStoresItAgain()
    {
        using var workspace = new BackupWorkspace();
        var content = DeterministicData.CompressibleBytes(6_000, 64);
        _ = workspace.WriteSource("a.txt", content);
        _ = workspace.WriteSource("b.txt", content);
        _ = (await workspace.CreateAsync()).Completed();
        File.Delete(Assert.Single(workspace.PackFiles()));
        workspace.Files.Fail(
            call => call.Operation == nameof(IFileOperationsService.OpenReadStream) && call.Path == workspace.SourceFile("a.txt"),
            Faults.SharingViolation
        );

        var updated = (await workspace.UpdateAsync()).Completed();
        workspace.Files.ClearRules();
        var verified = (await workspace.VerifyAsync()).Completed();
        _ = (await workspace.RestoreAsync()).Completed();
        var manifest = await workspace.ReadManifestAsync();

        DirectorySnapshot.AssertEquivalent(workspace.SourceSnapshot(), workspace.RestoreSnapshot());
        Assert.Multiple(
            () => Assert.Equal(["FileBackupErrorFormat(a.txt, ReasonFileInUse)"], Messages.Describe(updated.Errors)),
            () => Assert.Equal(1, updated.ProcessedFiles),
            () => Assert.Equal(2, verified.ProcessedFiles),
            () => Assert.Empty(verified.Errors),
            () => Assert.Equal(manifest.Files[0].Chunks, manifest.Files[1].Chunks)
        );
    }

    [Fact]
    internal async Task UpdateOfAFolderWithoutABackupIsRefusedAndCreatesNothing()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("a.txt", DeterministicData.CompressibleBytes(1_000, 65));

        var previewed = await workspace.UpdateAsync();
        var confirmed = await workspace.UpdateAsync(workspace.UpdateRequest(proceed: true));

        Assert.Multiple(
            () => Assert.Equal(["ManifestRequiredForUpdate"], previewed.FailureMessages()),
            () => Assert.Equal(["BackupDestinationMustExist"], confirmed.FailureMessages()),
            () => Assert.False(Directory.Exists(workspace.BackupPath))
        );
    }
}
