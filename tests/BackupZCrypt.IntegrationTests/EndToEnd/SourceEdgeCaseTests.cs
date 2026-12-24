using BackupZCrypt.Application.Common;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.IntegrationTests.Support;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.TestUtilities.FileSystem;

namespace BackupZCrypt.IntegrationTests.EndToEnd;

/// <summary>
/// Backs up sources the real file system makes awkward: links, folders the user cannot read, names
/// that are not valid Unicode, that differ only in their Unicode normalization, or that the system
/// alters when it opens them, and modification times that are no date.
/// </summary>
public sealed class SourceEdgeCaseTests
{
    [Fact]
    internal async Task LinkedFolderIsSkippedWithAWarningAndItsTargetIsNotBackedUp()
    {
        using BackupWorkspace workspace = new();
        _ = workspace.WriteSource("a.txt", DeterministicData.CompressibleBytes(1_000, 150));
        var outside = workspace.Root.CreateDirectory("outside");
        _ = workspace.Root.WriteText(Path.Join("outside", "secret.txt"), "must not be backed up");
        FileSystemLinks.CreateDirectoryLinkOrSkip(workspace.SourceFile("linked"), outside);

        var pending = (await workspace.CreateAsync()).PendingWarnings();
        var created = (await workspace.CreateAsync(workspace.CreateRequest(proceed: true))).Completed();
        var manifest = await workspace.ReadManifestAsync();
        _ = (await workspace.RestoreAsync()).Completed();

        Assert.Multiple(
            () => Assert.Equal(["SourceLinksSkippedFormat(1, [linked])"], pending),
            () => Assert.Equal(["SourceLinksSkippedFormat(1, [linked])"], Messages.Describe(created.Warnings)),
            () => Assert.Empty(created.Errors),
            () => Assert.Equal(1, created.ProcessedFiles),
            () => Assert.Equal(["a.txt"], manifest.Files.Select(static file => file.OriginalPath)),
            () => Assert.Empty(manifest.Directories ?? []),
            () => Assert.Equal(["a.txt"], Directory.GetFileSystemEntries(workspace.RestorePath).Select(static path => Path.GetFileName(path)))
        );
    }

    [Fact]
    internal async Task SourceHoldingOnlyALinkIsRefused()
    {
        using BackupWorkspace workspace = new();
        var outside = workspace.Root.CreateDirectory("outside");
        _ = workspace.Root.WriteText(Path.Join("outside", "secret.txt"), "must not be backed up");
        FileSystemLinks.CreateDirectoryLinkOrSkip(workspace.SourceFile("linked"), outside);

        var result = await workspace.CreateAsync(workspace.CreateRequest(proceed: true));

        Assert.Equal(["SourceOnlyLinks"], result.FailureMessages());
        Assert.False(Directory.Exists(workspace.BackupPath));
    }

    [Fact]
    internal async Task UnreadableFolderIsReportedAndEverythingElseIsBackedUp()
    {
        using BackupWorkspace workspace = new();
        _ = workspace.WriteSource("a.txt", DeterministicData.CompressibleBytes(1_000, 151));
        _ = workspace.WriteSource("locked/b.txt", DeterministicData.CompressibleBytes(1_000, 152));
        using var denial = DirectoryAccess.DenyListingOrSkip(workspace.SourceFile("locked"));

        var pending = (await workspace.CreateAsync()).PendingWarnings();
        var created = (await workspace.CreateAsync(workspace.CreateRequest(proceed: true))).Completed();
        var manifest = await workspace.ReadManifestAsync();

        Assert.Multiple(
            () => Assert.Equal(["SourceInaccessibleFoldersFormat(1, [locked])"], pending),
            () => Assert.Equal(["InaccessibleFolderFormat(locked, ReasonAccessDenied)"], Messages.Describe(created.Errors)),
            () => Assert.Equal(1, created.TotalFiles),
            () => Assert.Equal(1, created.ProcessedFiles),
            () => Assert.Equal(["a.txt"], manifest.Files.Select(static file => file.OriginalPath)),
            () => Assert.Empty(manifest.Directories ?? [])
        );
    }

    [Fact]
    internal async Task FolderHoldingOnlyAnUnreadableFolderIsStillRestored()
    {
        using BackupWorkspace workspace = new();
        _ = workspace.WriteSource("a.txt", DeterministicData.CompressibleBytes(1_000, 157));
        _ = workspace.CreateSourceDirectory(Path.Join("holder", "locked"));
        using var denial = DirectoryAccess.DenyListingOrSkip(workspace.SourceFile(Path.Join("holder", "locked")));

        var created = (await workspace.CreateAsync(workspace.CreateRequest(proceed: true))).Completed();
        _ = (await workspace.RestoreAsync()).Completed();

        Assert.Multiple(
            () => Assert.Equal(
                [$"InaccessibleFolderFormat({Path.Join("holder", "locked")}, ReasonAccessDenied)"],
                Messages.Describe(created.Errors)
            ),
            () => Assert.True(Directory.Exists(Path.Join(workspace.RestorePath, "holder"))),
            () => Assert.Empty(Directory.GetFileSystemEntries(Path.Join(workspace.RestorePath, "holder")))
        );
    }

    [Fact]
    internal async Task EmptyFolderWhoseNameIsNotValidUnicodeIsReportedAndTheFolderAboveItIsRestored()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows file systems keep a name that is not valid Unicode.");

        using BackupWorkspace workspace = new();
        var invalidName = Path.Join("holder", "bad\uD800name");
        _ = workspace.WriteSource("good.txt", DeterministicData.CompressibleBytes(1_000, 158));
        var invalidFolder = workspace.CreateSourceDirectory(invalidName);
        Assert.SkipUnless(
            Directory.GetDirectories(workspace.SourceFile("holder")).Contains(invalidFolder, StringComparer.Ordinal),
            "This file system did not keep the name as written."
        );

        var pending = (await workspace.CreateAsync()).PendingWarnings();
        var created = (await workspace.CreateAsync(workspace.CreateRequest(proceed: true))).Completed();
        _ = (await workspace.RestoreAsync()).Completed();

        Assert.Multiple(
            () => Assert.Equal([$"SourceUnsupportedNamesFormat(1, [{invalidName}])"], pending),
            () => Assert.Equal([$"FileBackupErrorFormat({invalidName}, ReasonNameNotSupported)"], Messages.Describe(created.Errors)),
            () => Assert.Equal(1, created.TotalFiles),
            () => Assert.Equal(1, created.ProcessedFiles),
            () => Assert.Empty(Directory.GetFileSystemEntries(Path.Join(workspace.RestorePath, "holder")))
        );
    }

    [Fact]
    internal async Task NameThatIsNotValidUnicodeIsSkippedAndReportedWhileTheRestIsBackedUp()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows file systems keep a name that is not valid Unicode.");

        using BackupWorkspace workspace = new();
        var invalidName = "bad\uD800name.txt";
        _ = workspace.WriteSource("good.txt", DeterministicData.CompressibleBytes(1_000, 155));
        _ = workspace.WriteSource(invalidName, DeterministicData.CompressibleBytes(1_000, 156));
        Assert.SkipUnless(
            Directory.GetFiles(workspace.SourcePath).Any(path => Path.GetFileName(path) == invalidName),
            "This file system did not keep the name as written."
        );

        var pending = (await workspace.CreateAsync()).PendingWarnings();
        var created = (await workspace.CreateAsync(workspace.CreateRequest(proceed: true))).Completed();
        var manifest = await workspace.ReadManifestAsync();

        Assert.Multiple(
            () => Assert.Equal([$"SourceUnsupportedNamesFormat(1, [{invalidName}])"], pending),
            () => Assert.Equal([$"FileBackupErrorFormat({invalidName}, ReasonNameNotSupported)"], Messages.Describe(created.Errors)),
            () => Assert.Equal(2, created.TotalFiles),
            () => Assert.Equal(1, created.ProcessedFiles),
            () => Assert.Equal(["good.txt"], manifest.Files.Select(static file => file.OriginalPath))
        );
    }

    [Fact]
    internal async Task NamesWindowsAltersAreReportedOneByOneAndNeverBackedUpWithTheContentOfAnother()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows drops the spaces and dots a path ends with.");

        using BackupWorkspace workspace = new();
        _ = workspace.WriteSourceText("dot", "the file without the dot");
        _ = workspace.WriteSourceText(Path.Join("folder", "kept.txt"), "the folder without the space");
        RawFiles.Write(workspace.SourceFile("dot."), "the file with the dot");
        RawFiles.Write(workspace.SourceFile("only."), "a file no other name resembles");
        RawFiles.Write(workspace.SourceFile(Path.Join("folder ", "inside.txt")), "the folder with the space");

        try
        {
            string[] pending = (await workspace.CreateAsync()).PendingWarnings();
            BackupResult created = (await workspace.CreateAsync(workspace.CreateRequest(proceed: true))).Completed();
            ChunkManifestData manifest = await workspace.ReadManifestAsync();

            Assert.Multiple(
                () => Assert.Equal(
                    ["SourceInaccessibleFoldersFormat(1, [folder ])", "SourceUnsupportedNamesFormat(2, [dot.|only.])"],
                    pending
                ),
                () => Assert.Equal(
                    [
                        "InaccessibleFolderFormat(folder , ReasonNameNotSupported)",
                        "FileBackupErrorFormat(dot., ReasonNameNotSupported)",
                        "FileBackupErrorFormat(only., ReasonNameNotSupported)",
                    ],
                    Messages.Describe(created.Errors)
                ),
                () => Assert.Equal(2, created.ProcessedFiles),
                () => Assert.Equal(["dot", "folder/kept.txt"], manifest.Files.Select(static file => file.OriginalPath))
            );
        }
        finally
        {
            RawFiles.DeleteTree(workspace.SourcePath);
        }
    }

    [Fact]
    internal async Task NamesEndingInASpaceOrADotAreBackedUpAndRestoredWhereTheSystemKeepsThem()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows drops the spaces and dots a path ends with.");

        using BackupWorkspace workspace = new();
        _ = workspace.WriteSourceText("dot", "the file without the dot");
        _ = workspace.WriteSourceText("dot.", "the file with the dot");
        _ = workspace.WriteSourceText(Path.Join("folder ", "inside.txt "), "the folder with the space");

        BackupResult created = (await workspace.CreateAsync()).Completed();
        _ = (await workspace.RestoreAsync()).Completed();

        Assert.True(created.IsSuccess);
        DirectorySnapshot.AssertEquivalent(workspace.SourceSnapshot(), workspace.RestoreSnapshot());
    }

    [Fact]
    internal async Task FileWithACorruptModificationTimeIsBackedUpAndLaterCarriedOverLikeAnyOther()
    {
        using BackupWorkspace workspace = new();
        _ = workspace.WriteSourceText("good.txt", "good");
        RawFiles.CorruptModificationTimeOrSkip(workspace.WriteSourceText("corrupt.txt", "corrupt date"));

        BackupResult created = (await workspace.CreateAsync()).Completed();
        BackupResult updated = (await workspace.UpdateAsync()).Completed();
        _ = (await workspace.RestoreAsync()).Completed();

        string restored = Path.Join(workspace.RestorePath, "corrupt.txt");
        Assert.Multiple(
            () => Assert.True(created.IsSuccess),
            () => Assert.Equal(2, created.ProcessedFiles),
            () => Assert.Equal(new UpdateSummary(2, 0), updated.Update),
            () => Assert.Equal("corrupt date", File.ReadAllText(restored)),
            () => Assert.Equal(DateTime.UnixEpoch, File.GetLastWriteTimeUtc(restored))
        );
    }

    [Fact]
    internal async Task NamesThatDifferOnlyInUnicodeNormalizationAreBackedUpOnceAndTheOtherIsReported()
    {
        using BackupWorkspace workspace = new();
        var decomposed = "cafe\u0301.txt";
        var composed = "café.txt";
        var decomposedContent = DeterministicData.CompressibleBytes(1_000, 153);
        _ = workspace.WriteSource(decomposed, decomposedContent);
        _ = workspace.WriteSource(composed, DeterministicData.CompressibleBytes(1_200, 154));
        Assert.SkipWhen(
            Directory.GetFiles(workspace.SourcePath).Length is not 2,
            "This file system treats names that differ only in their normalization as one name."
        );

        var pending = (await workspace.CreateAsync()).PendingWarnings();
        var created = (await workspace.CreateAsync(workspace.CreateRequest(proceed: true))).Completed();
        _ = (await workspace.RestoreAsync()).Completed();

        Assert.Multiple(
            () => Assert.Equal([$"SourceNameCollisionsFormat(1, [{composed}])"], pending),
            () => Assert.Equal([$"NameCollisionFormat({composed}, {decomposed})"], Messages.Describe(created.Errors)),
            () => Assert.Equal(2, created.TotalFiles),
            () => Assert.Equal(1, created.ProcessedFiles),
            () => Assert.Equal([composed], Directory.GetFiles(workspace.RestorePath).Select(static path => Path.GetFileName(path))),
            () => Assert.Equal(decomposedContent, File.ReadAllBytes(Path.Join(workspace.RestorePath, composed)))
        );
    }
}
