using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.IntegrationTests.Support;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.TestUtilities.FileSystem;

namespace BackupZCrypt.IntegrationTests.EndToEnd;

/// <summary>
/// Restores archives into folders that already hold data, into places near the backup itself, through
/// links, and from manifests crafted with the archive's own keys, checking that nothing is ever
/// written outside the chosen folder, and updates archives whose chunks folder or lock file was
/// replaced by a link, checking that nothing is written through it.
/// </summary>
public sealed class RestoreSafetyTests
{
    [Fact]
    internal async Task FilesPrivateOnlyBecauseOfTheirFolderStayPrivateInTheFoldersARestoreCreatesOutsideWindows()
    {
        UnixPermissions.SkipOnWindows();

        using var workspace = new BackupWorkspace();
        var source = workspace.WriteSource("sub/a.txt", DeterministicData.CompressibleBytes(1_000, 101));
        _ = workspace.CreateSourceDirectory("empty");
        UnixPermissions.Set(source, UnixPermissions.SharedFile);
        UnixPermissions.Set(workspace.SourcePath, UnixPermissions.OwnerOnlyFolder);
        _ = (await workspace.CreateAsync()).Completed();
        var destination = Path.Join(workspace.RestorePath, "new");

        var restored = (await workspace.RestoreAsync(workspace.RestoreRequest(destination))).Completed();

        Assert.Empty(restored.Errors);
        Assert.Multiple(
            () => Assert.Equal(UnixPermissions.OwnerOnlyFolder, UnixPermissions.Of(workspace.RestorePath)),
            () => Assert.Equal(UnixPermissions.OwnerOnlyFolder, UnixPermissions.Of(destination)),
            () => Assert.Equal(UnixPermissions.OwnerOnlyFolder, UnixPermissions.Of(Path.Join(destination, "empty"))),
            () => Assert.Equal(UnixPermissions.OwnerOnlyFolder, UnixPermissions.Of(Path.Join(destination, "sub"))),
            () => Assert.Equal(UnixPermissions.SharedFile, UnixPermissions.Of(Path.Join(destination, "sub", "a.txt")))
        );
    }

    [Fact]
    internal async Task RestoreIntoAFolderOtherUsersCanOpenWritesNothingUntilTheUserAgreesOutsideWindows()
    {
        UnixPermissions.SkipOnWindows();

        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("a.txt", DeterministicData.CompressibleBytes(1_000, 102));
        _ = workspace.WriteSource("sub/b.txt", DeterministicData.CompressibleBytes(1_000, 103));
        _ = (await workspace.CreateAsync()).Completed();
        _ = Directory.CreateDirectory(workspace.RestorePath);
        UnixPermissions.Set(workspace.RestorePath, UnixPermissions.SharedFolder);

        var pending = (await workspace.RestoreAsync()).PendingWarnings();
        var untouched = Directory.GetFileSystemEntries(workspace.RestorePath);
        var restored = (await workspace.RestoreAsync(workspace.RestoreRequest(proceed: true))).Completed();

        Assert.Multiple(
            () => Assert.Equal(["DestinationOpenToOtherUsers"], pending),
            () => Assert.Empty(untouched),
            () => Assert.Equal(2, restored.ProcessedFiles),
            () => Assert.Equal(UnixPermissions.SharedFolder, UnixPermissions.Of(workspace.RestorePath)),
            () => Assert.Equal(UnixPermissions.OwnerOnlyFolder, UnixPermissions.Of(Path.Join(workspace.RestorePath, "sub")))
        );
    }

    [Fact]
    internal async Task RestoreIntoAFolderWithFilesAsksFirstThenReplacesOnlyTheFilesItRestores()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("a.txt", DeterministicData.CompressibleBytes(2_000, 80));
        _ = workspace.WriteSource("sub/b.txt", DeterministicData.CompressibleBytes(2_000, 81));
        _ = (await workspace.CreateAsync()).Completed();
        var stale = workspace.Root.WriteFile(Path.Join("restore", "a.txt"), DeterministicData.CompressibleBytes(9_000, 82));
        File.SetAttributes(stale, File.GetAttributes(stale) | FileAttributes.ReadOnly);
        var unrelated = workspace.Root.WriteFile(Path.Join("restore", "unrelated.txt"), DeterministicData.CompressibleBytes(300, 83));
        var unrelatedNested = workspace.Root.WriteFile(Path.Join("restore", "sub", "other.txt"), DeterministicData.CompressibleBytes(300, 84));
        UnixPermissions.KeepOtherUsersOut(workspace.RestorePath);
        var before = workspace.RestoreSnapshot();

        var pending = (await workspace.RestoreAsync()).PendingWarnings();
        var untouched = workspace.RestoreSnapshot();
        var restored = (await workspace.RestoreAsync(workspace.RestoreRequest(proceed: true))).Completed();
        var after = workspace.RestoreSnapshot();
        var source = workspace.SourceSnapshot();

        DirectorySnapshot.AssertEquivalent(before, untouched);
        Assert.Multiple(
            () => Assert.Equal(["DestinationExistingFilesFormat(3)"], pending),
            () => Assert.Equal(2, restored.ProcessedFiles),
            () => Assert.Empty(restored.Errors),
            () => Assert.Equal(source.Files["a.txt"], after.Files["a.txt"]),
            () => Assert.Equal(source.Files["sub/b.txt"], after.Files["sub/b.txt"]),
            () => Assert.Equal(before.Files["unrelated.txt"], after.Files["unrelated.txt"]),
            () => Assert.Equal(before.Files["sub/other.txt"], after.Files["sub/other.txt"]),
            () => Assert.Equal(4, after.Files.Count),
            () => Assert.True(File.Exists(unrelated) && File.Exists(unrelatedNested))
        );
    }

    [Fact]
    internal async Task RestoreIntoAFolderWhoseListingFailsAsksFirstAndTouchesNothing()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("a.txt", DeterministicData.CompressibleBytes(1_000, 101));
        _ = (await workspace.CreateAsync()).Completed();
        _ = workspace.Root.WriteFile(Path.Join("restore", "a.txt"), DeterministicData.CompressibleBytes(1_000, 102));
        _ = workspace.Root.WriteFile(Path.Join("restore", "sub", "b.txt"), DeterministicData.CompressibleBytes(1_000, 103));
        UnixPermissions.KeepOtherUsersOut(workspace.RestorePath);
        var before = workspace.RestoreSnapshot();
        workspace.Files.Fail(
            call => call.Operation == nameof(IFileOperationsService.GetFilesAsync) && call.Path == workspace.RestorePath,
            static () => new PathTooLongException()
        );

        var pending = (await workspace.RestoreAsync()).PendingWarnings();

        DirectorySnapshot.AssertEquivalent(before, workspace.RestoreSnapshot());
        Assert.Equal(["DestinationExistingFilesFormat(2)", "DestinationNotFullyRead"], pending);
    }

    [Fact]
    internal async Task RestoreIntoAFolderWhosePermissionsCannotBeReadStillAsksBeforeOverwriting()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("a.txt", DeterministicData.CompressibleBytes(1_000, 106));
        _ = (await workspace.CreateAsync()).Completed();
        _ = workspace.Root.WriteFile(Path.Join("restore", "a.txt"), DeterministicData.CompressibleBytes(1_000, 107));
        var before = workspace.RestoreSnapshot();
        workspace.Files.Fail(
            static call => call.Operation == nameof(IFileOperationsService.IsOpenToOtherUsers),
            static () => new IOException("stale handle")
        );

        var pending = (await workspace.RestoreAsync()).PendingWarnings();

        DirectorySnapshot.AssertEquivalent(before, workspace.RestoreSnapshot());
        Assert.Equal(["DestinationOpenToOtherUsers", "DestinationExistingFilesFormat(1)"], pending);
    }

    [Fact]
    internal async Task RestoreIntoAFolderWithAnUnreadableSubfolderSaysItWasNotFullyRead()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("a.txt", DeterministicData.CompressibleBytes(1_000, 104));
        _ = (await workspace.CreateAsync()).Completed();
        var locked = workspace.Root.CreateDirectory(Path.Join("restore", "locked"));
        _ = workspace.Root.WriteFile(Path.Join("restore", "locked", "hidden.txt"), DeterministicData.CompressibleBytes(1_000, 105));
        UnixPermissions.KeepOtherUsersOut(workspace.RestorePath);
        using var denial = DirectoryAccess.DenyListingOrSkip(locked);

        var pending = (await workspace.RestoreAsync()).PendingWarnings();

        Assert.Multiple(
            () => Assert.Equal(["DestinationNotFullyRead"], pending),
            () => Assert.False(File.Exists(Path.Join(workspace.RestorePath, "a.txt")))
        );
    }

    [Fact]
    internal async Task RestoreIntoTheFolderHoldingTheBackupRefusesTheFilesThatWouldLandInsideIt()
    {
        using var workspace = new BackupWorkspace();
        var target = workspace.Root.CreateDirectory("target");
        var backup = Path.Join(target, "archive");
        _ = workspace.WriteSource("archive/inside.txt", DeterministicData.CompressibleBytes(1_000, 85));
        _ = workspace.CreateSourceDirectory("archive/empty-inside");
        var outside = workspace.WriteSource("outside.txt", DeterministicData.CompressibleBytes(1_000, 86));
        _ = (
            await workspace.CreateAsync(
                new CreateBackupRequest(
                    workspace.SourcePath,
                    backup,
                    BackupWorkspace.Password,
                    BackupWorkspace.Password,
                    EncryptionAlgorithm.Aegis256,
                    KeyDerivationAlgorithm.Argon2id
                )
            )
        ).Completed();
        var backupBefore = DirectorySnapshot.Capture(backup);

        var restored = (
            await workspace.RestoreAsync(new RestoreBackupRequest(backup, target, BackupWorkspace.Password, ProceedOnWarnings: true))
        ).Completed();

        DirectorySnapshot.AssertEquivalent(backupBefore, DirectorySnapshot.Capture(backup));
        Assert.Multiple(
            () => Assert.Equal(
                ["RestoreTargetInsideBackupFormat(archive/empty-inside)", "RestoreTargetInsideBackupFormat(archive/inside.txt)"],
                Messages.Describe(restored.Errors)
            ),
            () => Assert.Equal(2, restored.TotalFiles),
            () => Assert.Equal(1, restored.ProcessedFiles),
            () => Assert.Equal(File.ReadAllBytes(outside), File.ReadAllBytes(Path.Join(target, "outside.txt"))),
            () => Assert.False(File.Exists(Path.Join(backup, "inside.txt")))
        );
    }

    [Fact]
    internal async Task RestoreIntoAFolderInsideTheBackupIsRefused()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("a.txt", DeterministicData.CompressibleBytes(1_000, 87));
        _ = (await workspace.CreateAsync()).Completed();
        var before = workspace.BackupSnapshot();

        var result = await workspace.RestoreAsync(workspace.RestoreRequest(Path.Join(workspace.BackupPath, "restored")));

        Assert.Equal(["DestinationInsideSource"], result.FailureMessages());
        DirectorySnapshot.AssertEquivalent(before, workspace.BackupSnapshot());
    }

    [Theory]
    [InlineData("../escaped.txt", "Manifest entry path contains traversal segments.")]
    [InlineData("nested/../../escaped.txt", "Manifest entry path contains traversal segments.")]
    [InlineData("nested//escaped.txt", "Manifest entry path contains traversal segments.")]
    [InlineData("/escaped.txt", "Manifest entry path must be relative.")]
    [InlineData("..\\escaped.txt", "Manifest entry path is not in canonical form.")]
    [InlineData("./escaped.txt", "Manifest entry path contains current-directory segments.")]
    internal async Task ManifestEntryThatIsNotACleanRelativePathStopsEveryOperationBeforeAnythingIsWritten(
        string craftedPath,
        string reason
    )
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("a.txt", DeterministicData.CompressibleBytes(1_000, 88));
        _ = workspace.WriteSource("b.txt", DeterministicData.CompressibleBytes(1_000, 89));
        _ = (await workspace.CreateAsync()).Completed();
        await workspace.RewriteManifestAsync(manifest => manifest with
        {
            Files = [.. manifest.Files.Select(file => file.OriginalPath == "b.txt" ? file with { OriginalPath = craftedPath } : file)],
        });
        var everything = DirectorySnapshot.Capture(workspace.Root.FullPath);
        string[] expected = [Messages.Format(MessageCode.UnexpectedErrorFormat, reason)];

        var restore = await workspace.RestoreAsync();
        var verify = await workspace.VerifyAsync();
        var update = await workspace.UpdateAsync(workspace.UpdateRequest(proceed: true));

        DirectorySnapshot.AssertEquivalent(everything, DirectorySnapshot.Capture(workspace.Root.FullPath));
        Assert.Multiple(
            () => Assert.Equal(expected, restore.FailureMessages()),
            () => Assert.Equal(expected, verify.FailureMessages()),
            () => Assert.Equal(expected, update.FailureMessages()),
            () => Assert.False(Directory.Exists(workspace.RestorePath))
        );
    }

    [Fact]
    internal async Task RecordedFolderThatEscapesTheDestinationIsRefusedAndTheFilesAreRestored()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("a.txt", DeterministicData.CompressibleBytes(1_000, 90));
        _ = (await workspace.CreateAsync()).Completed();
        await workspace.RewriteManifestAsync(static manifest => manifest with { Directories = ["../escaped-folder", "kept-folder"] });

        var restored = (await workspace.RestoreAsync()).Completed();

        Assert.Multiple(
            () => Assert.Equal(
                [
                    OperatingSystem.IsWindows()
                        ? "RestoreNameNotSupportedFormat(../escaped-folder)"
                        : "DecryptionErrorFormat(../escaped-folder, ReasonDataCorrupted)",
                ],
                Messages.Describe(restored.Errors)
            ),
            () => Assert.Equal(1, restored.ProcessedFiles),
            () => Assert.Equal(["kept-folder"], workspace.RestoreSnapshot().Directories),
            () => Assert.False(Directory.Exists(workspace.Root.Combine("escaped-folder")))
        );
    }

    [Fact]
    internal async Task DriveQualifiedEntryIsRefusedOnWindowsAndNothingIsWrittenWhereItPoints()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows reads a drive letter in a recorded name as a root.");

        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("a.txt", DeterministicData.CompressibleBytes(1_000, 91));
        _ = workspace.WriteSource("b.txt", DeterministicData.CompressibleBytes(1_000, 92));
        _ = (await workspace.CreateAsync()).Completed();
        var outside = workspace.Root.CreateDirectory("outside");
        var crafted = Path.Join(outside, "escaped.txt").Replace('\\', '/');
        await workspace.RewriteManifestAsync(manifest => manifest with
        {
            Files = [.. manifest.Files.Select(file => file.OriginalPath == "b.txt" ? file with { OriginalPath = crafted } : file)],
        });

        var restored = (await workspace.RestoreAsync()).Completed();

        Assert.Multiple(
            () => Assert.Equal([Messages.Format(MessageCode.RestoreNameNotSupportedFormat, crafted)], Messages.Describe(restored.Errors)),
            () => Assert.Equal(1, restored.ProcessedFiles),
            () => Assert.Empty(Directory.GetFileSystemEntries(outside)),
            () => Assert.Equal(["a.txt"], workspace.RestoreSnapshot().Files.Keys)
        );
    }

    [Fact]
    internal async Task NamesThatDifferOnlyInLetterCaseAreNotRestoredOverEachOther()
    {
        Assert.SkipWhen(
            PathNormalizationHelper.PathComparer == StringComparison.Ordinal,
            "This file system tells names apart by letter case, so both files are restored."
        );

        using var workspace = new BackupWorkspace();
        var content = DeterministicData.CompressibleBytes(1_000, 93);
        _ = workspace.WriteSource("report.txt", content);
        _ = (await workspace.CreateAsync()).Completed();
        await workspace.RewriteManifestAsync(static manifest => manifest with
        {
            Files = [manifest.Files[0] with { OriginalPath = "Report.txt" }, manifest.Files[0]],
        });

        var restored = (await workspace.RestoreAsync()).Completed();

        Assert.Multiple(
            () => Assert.Equal(["RestoreNameConflictFormat(report.txt, Report.txt)"], Messages.Describe(restored.Errors)),
            () => Assert.Equal(2, restored.TotalFiles),
            () => Assert.Equal(1, restored.ProcessedFiles),
            () => Assert.Equal(["Report.txt"], Directory.GetFiles(workspace.RestorePath).Select(static path => Path.GetFileName(path))),
            () => Assert.Equal(content, File.ReadAllBytes(Path.Join(workspace.RestorePath, "Report.txt")))
        );
    }

    [Fact]
    internal async Task RecordedTimeTheFileSystemMayNotStoreStillRestoresTheContent()
    {
        using var workspace = new BackupWorkspace();
        var content = DeterministicData.CompressibleBytes(1_000, 100);
        _ = workspace.WriteSource("old.txt", content);
        _ = (await workspace.CreateAsync()).Completed();
        await workspace.RewriteManifestAsync(static manifest => manifest with
        {
            Files = [manifest.Files[0] with { LastWriteTimeUtc = new DateTime(1500, 1, 1, 0, 0, 0, DateTimeKind.Utc) }],
        });

        var restored = (await workspace.RestoreAsync()).Completed();

        Assert.Multiple(
            () => Assert.Empty(restored.Errors),
            () => Assert.Equal(1, restored.ProcessedFiles),
            () => Assert.Equal(content, File.ReadAllBytes(Path.Join(workspace.RestorePath, "old.txt")))
        );
    }

    [Fact]
    internal async Task LinkInsideTheDestinationIsNeverFollowed()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("docs/notes.md", DeterministicData.CompressibleBytes(1_000, 94));
        _ = workspace.WriteSource("top.txt", DeterministicData.CompressibleBytes(1_000, 95));
        _ = (await workspace.CreateAsync()).Completed();
        var outside = workspace.Root.CreateDirectory("outside");
        _ = Directory.CreateDirectory(workspace.RestorePath);
        FileSystemLinks.CreateDirectoryLinkOrSkip(Path.Join(workspace.RestorePath, "docs"), outside);

        var restored = (await workspace.RestoreAsync(workspace.RestoreRequest(proceed: true))).Completed();

        Assert.Multiple(
            () => Assert.Equal(["DecryptionErrorFormat(docs/notes.md, ReasonDataCorrupted)"], Messages.Describe(restored.Errors)),
            () => Assert.Equal(1, restored.ProcessedFiles),
            () => Assert.Empty(Directory.GetFileSystemEntries(outside)),
            () => Assert.Equal(["top.txt"], workspace.RestoreSnapshot().Files.Keys)
        );
    }

    [Fact]
    internal async Task UpdateRefusesAChunksFolderReplacedByALinkAndWritesNothingThroughIt()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("a.txt", DeterministicData.CompressibleBytes(1_000, 96));
        _ = (await workspace.CreateAsync()).Completed();
        var elsewhere = workspace.Root.Combine("elsewhere");
        Directory.Move(workspace.ChunksPath, elsewhere);
        FileSystemLinks.CreateDirectoryLinkOrSkip(workspace.ChunksPath, elsewhere);
        var elsewhereBefore = DirectorySnapshot.Capture(elsewhere);
        _ = workspace.WriteSource("b.txt", DeterministicData.CompressibleBytes(1_000, 97));

        var updated = await workspace.UpdateAsync();

        Assert.Equal(["UnexpectedErrorFormat(Path traverses a symbolic link or junction.)"], updated.FailureMessages());
        DirectorySnapshot.AssertEquivalent(elsewhereBefore, DirectorySnapshot.Capture(elsewhere));
    }

    [Fact]
    internal async Task UpdateRefusesALockFileReplacedByALink()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("a.txt", DeterministicData.CompressibleBytes(1_000, 98));
        _ = (await workspace.CreateAsync()).Completed();
        var elsewhere = workspace.Root.CreateDirectory("elsewhere");
        FileSystemLinks.CreateDirectoryLinkOrSkip(Path.Join(workspace.BackupPath, BackupConstants.LockFileName), elsewhere);
        var manifestBefore = await File.ReadAllBytesAsync(workspace.ManifestPath, BackupWorkspace.Token);
        _ = workspace.WriteSource("b.txt", DeterministicData.CompressibleBytes(1_000, 99));

        var updated = await workspace.UpdateAsync();

        Assert.Multiple(
            () => Assert.Equal(["BackupLockIsLink"], updated.FailureMessages()),
            () => Assert.Equal(manifestBefore, File.ReadAllBytes(workspace.ManifestPath)),
            () => Assert.Empty(Directory.GetFileSystemEntries(elsewhere))
        );
    }
}
