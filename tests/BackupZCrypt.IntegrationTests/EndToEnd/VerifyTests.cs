using BackupZCrypt.Domain.Archive;
using BackupZCrypt.IntegrationTests.Support;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.TestUtilities.FileSystem;

namespace BackupZCrypt.IntegrationTests.EndToEnd;

/// <summary>
/// Verifies intact and damaged archives on the real file system and checks how a damaged archive is
/// reported, set aside, read, and repaired.
/// </summary>
public sealed class VerifyTests
{
    private static readonly string[] NonEmptyFiles = ["alpha.txt", "beta.bin", "gamma/shared-1.dat", "gamma/shared-2.dat"];

    [Fact]
    internal async Task IntactArchiveVerifiesEveryFileAndIsLeftUnchanged()
    {
        using var workspace = new BackupWorkspace();
        await CreateArchiveAsync(workspace);
        var before = workspace.BackupSnapshot();

        var verified = (await workspace.VerifyAsync()).Completed();

        DirectorySnapshot.AssertEquivalent(before, workspace.BackupSnapshot());
        Assert.Multiple(
            () => Assert.Equal(5, verified.TotalFiles),
            () => Assert.Equal(5, verified.ProcessedFiles),
            () => Assert.Equal(30_000 + 20_000 + 10_000 + 10_000, verified.TotalBytes),
            () => Assert.Empty(verified.Errors),
            () => Assert.Empty(verified.Warnings)
        );
    }

    [Fact]
    internal async Task DamagedChunkIsReportedForEveryFileSharingItAndItsPackIsSetAside()
    {
        using var workspace = new BackupWorkspace();
        await CreateArchiveAsync(workspace);
        var pack = Assert.Single(workspace.PackFiles());
        await DamageSharedChunkAsync(workspace, pack);

        var verified = (await workspace.VerifyAsync()).Completed();

        Assert.Multiple(
            () => Assert.Equal(
                [
                    "IntegrityErrorFormat(gamma/shared-1.dat, ReasonDataCorrupted)",
                    "IntegrityErrorFormat(gamma/shared-2.dat, ReasonDataCorrupted)",
                ],
                Messages.Describe(verified.Errors)
            ),
            () => Assert.Equal(["DamagedChunksSetAsideFormat(1)"], Messages.Describe(verified.Warnings)),
            () => Assert.Equal(5, verified.TotalFiles),
            () => Assert.Equal(3, verified.ProcessedFiles),
            () => Assert.Equal(30_000 + 20_000, verified.TotalBytes),
            () => Assert.Equal([Path.GetFileName(pack) + BackupConstants.QuarantineExtension], workspace.ChunksDirectoryEntries())
        );
    }

    [Fact]
    internal async Task RestoreReadsTheIntactChunksOfASetAsidePackAndReportsOnlyTheDamagedFiles()
    {
        using var workspace = new BackupWorkspace();
        await CreateArchiveAsync(workspace);
        await DamageSharedChunkAsync(workspace, Assert.Single(workspace.PackFiles()));
        _ = (await workspace.VerifyAsync()).Completed();

        var restored = (await workspace.RestoreAsync()).Completed();

        Assert.Multiple(
            () => Assert.Equal(
                [
                    "DecryptionErrorFormat(gamma/shared-1.dat, ReasonDataCorrupted)",
                    "DecryptionErrorFormat(gamma/shared-2.dat, ReasonDataCorrupted)",
                ],
                Messages.Describe(restored.Errors)
            ),
            () => Assert.Equal(3, restored.ProcessedFiles),
            () => Assert.Equal(
                ["alpha.txt", "beta.bin", "empty.txt"],
                workspace.RestoreSnapshot().Files.Keys
            ),
            () => Assert.All(
                workspace.RestoreSnapshot().Files,
                file => Assert.Equal(workspace.SourceSnapshot().Files[file.Key], file.Value)
            ),
            () => Assert.Empty(BackupWorkspace.TemporaryFiles(workspace.RestorePath))
        );
    }

    [Fact]
    internal async Task UpdateRegeneratesTheChunksOfASetAsidePackAndPrunesIt()
    {
        using var workspace = new BackupWorkspace();
        await CreateArchiveAsync(workspace);
        await DamageSharedChunkAsync(workspace, Assert.Single(workspace.PackFiles()));
        _ = (await workspace.VerifyAsync()).Completed();

        var updated = (await workspace.UpdateAsync()).Completed();
        var verified = (await workspace.VerifyAsync()).Completed();
        _ = (await workspace.RestoreAsync()).Completed();

        DirectorySnapshot.AssertEquivalent(workspace.SourceSnapshot(), workspace.RestoreSnapshot());
        Assert.Multiple(
            () => Assert.Equal(4, updated.ProcessedFiles),
            () => Assert.Empty(updated.Errors),
            () => Assert.Equal(5, verified.ProcessedFiles),
            () => Assert.Empty(verified.Errors),
            () => Assert.Empty(verified.Warnings),
            () => Assert.Equal(
                [Path.GetFileName(Assert.Single(workspace.PackFiles()))],
                workspace.ChunksDirectoryEntries()
            )
        );
    }

    [Fact]
    internal async Task ChunkCutOffByATruncatedPackIsReportedAndThePackIsSetAside()
    {
        using var workspace = new BackupWorkspace();
        await CreateArchiveAsync(workspace);
        var pack = Assert.Single(workspace.PackFiles());
        var manifest = await workspace.ReadManifestAsync();
        var last = manifest.Files.SelectMany(static file => file.Chunks).MaxBy(static chunk => chunk.Offset)!;
        var cutOff = manifest.Files
            .Where(file => file.Chunks.Contains(last))
            .Select(static file => $"IntegrityErrorFormat({file.OriginalPath}, ReasonDataCorrupted)");
        ArchiveDamage.Truncate(pack, last.Offset + (last.Length / 2));

        var verified = (await workspace.VerifyAsync()).Completed();

        Assert.Multiple(
            () => Assert.Equal(cutOff, Messages.Describe(verified.Errors)),
            () => Assert.Equal(["DamagedChunksSetAsideFormat(1)"], Messages.Describe(verified.Warnings)),
            () => Assert.Equal(5 - verified.Errors.Count, verified.ProcessedFiles),
            () => Assert.Equal([Path.GetFileName(pack) + BackupConstants.QuarantineExtension], workspace.ChunksDirectoryEntries())
        );
    }

    [Fact]
    internal async Task VerifyingAgainReportsTheSameDamageFromTheSetAsidePackWithoutSettingAnythingAsideTwice()
    {
        using var workspace = new BackupWorkspace();
        await CreateArchiveAsync(workspace);
        var pack = Assert.Single(workspace.PackFiles());
        await DamageSharedChunkAsync(workspace, pack);
        var first = (await workspace.VerifyAsync()).Completed();
        var setAside = workspace.BackupSnapshot();

        var second = (await workspace.VerifyAsync()).Completed();

        DirectorySnapshot.AssertEquivalent(setAside, workspace.BackupSnapshot());
        Assert.Multiple(
            () => Assert.Equal(Messages.Describe(first.Errors), Messages.Describe(second.Errors)),
            () => Assert.Empty(second.Warnings),
            () => Assert.Equal(3, second.ProcessedFiles)
        );
    }

    [Fact]
    internal async Task MissingPackIsReportedForEveryFileThatNeedsItAndNothingIsSetAside()
    {
        using var workspace = new BackupWorkspace();
        await CreateArchiveAsync(workspace);
        File.Delete(Assert.Single(workspace.PackFiles()));

        var verified = (await workspace.VerifyAsync()).Completed();

        Assert.Multiple(
            () => Assert.Equal(
                NonEmptyFiles.Select(static path => $"IntegrityErrorFormat({path}, ReasonChunkMissing)"),
                Messages.Describe(verified.Errors)
            ),
            () => Assert.Empty(verified.Warnings),
            () => Assert.Equal(1, verified.ProcessedFiles),
            () => Assert.Equal(0, verified.TotalBytes),
            () => Assert.Empty(workspace.ChunksDirectoryEntries())
        );
    }

    [Theory]
    [InlineData("payload-byte-flipped", "VerifyInvalidPassword", "InvalidPassword", "InvalidPassword")]
    [InlineData("signature-changed", "ManifestUnsupported", "ManifestUnsupported", "ManifestUnsupported")]
    [InlineData("truncated", "ManifestDamaged", "ManifestDamaged", "ManifestDamaged")]
    [InlineData("deleted", "ManifestRequiredForVerify", "ManifestRequiredForDecryption", "ManifestRequiredForUpdate")]
    internal async Task TamperedManifestIsRefusedByEveryOperationWithoutAnythingBeingWritten(
        string tamper,
        string verifyError,
        string restoreError,
        string updateError
    )
    {
        using var workspace = new BackupWorkspace();
        await CreateArchiveAsync(workspace);

        switch (tamper)
        {
            case "payload-byte-flipped":
                await ArchiveDamage.FlipByteAsync(workspace.ManifestPath, new FileInfo(workspace.ManifestPath).Length - 20);
                break;
            case "signature-changed":
                await ArchiveDamage.FlipByteAsync(workspace.ManifestPath, 0);
                break;
            case "truncated":
                ArchiveDamage.Truncate(workspace.ManifestPath, 10);
                break;
            default:
                File.Delete(workspace.ManifestPath);
                break;
        }

        var before = workspace.BackupSnapshot();

        var verify = await workspace.VerifyAsync();
        var restore = await workspace.RestoreAsync();
        var update = await workspace.UpdateAsync();

        DirectorySnapshot.AssertEquivalent(before, workspace.BackupSnapshot());
        Assert.Multiple(
            () => Assert.Equal([verifyError], verify.FailureMessages()),
            () => Assert.Equal([restoreError], restore.FailureMessages()),
            () => Assert.Equal([updateError], update.FailureMessages()),
            () => Assert.False(Directory.Exists(workspace.RestorePath))
        );
    }

    [Fact]
    internal async Task WrongPasswordIsRefusedByEveryOperationWithoutAnythingBeingWritten()
    {
        using var workspace = new BackupWorkspace();
        await CreateArchiveAsync(workspace);
        var before = workspace.BackupSnapshot();

        var verify = await workspace.VerifyAsync(workspace.VerifyRequest(TestPasswords.OtherStrong));
        var restore = await workspace.RestoreAsync(workspace.RestoreRequest(password: TestPasswords.OtherStrong));
        var update = await workspace.UpdateAsync(workspace.UpdateRequest(password: TestPasswords.OtherStrong));
        var confirmedUpdate = await workspace.UpdateAsync(workspace.UpdateRequest(proceed: true, password: TestPasswords.OtherStrong));

        DirectorySnapshot.AssertEquivalent(before, workspace.BackupSnapshot());
        Assert.Multiple(
            () => Assert.Equal(["VerifyInvalidPassword"], verify.FailureMessages()),
            () => Assert.Equal(["InvalidPassword"], restore.FailureMessages()),
            () => Assert.Equal(["InvalidPassword"], update.FailureMessages()),
            () => Assert.Equal(["InvalidPassword"], confirmedUpdate.FailureMessages()),
            () => Assert.False(Directory.Exists(workspace.RestorePath))
        );
    }

    [Fact]
    internal async Task ForeignFilesAreIgnoredByVerifyAndUpdatePrunesOnlyLeftoversOfThisProgram()
    {
        using var workspace = new BackupWorkspace();
        await CreateArchiveAsync(workspace);
        var userNote = Path.Join(workspace.BackupPath, "notes.txt");
        var userFileInChunks = Path.Join(workspace.ChunksPath, "readme.txt");
        var strayPack = BackupLayout.PackFilePath(workspace.ChunksPath, BackupLayout.NewPackName());
        var leftoverTemporary = Path.Join(workspace.BackupPath, BackupLayout.NewTemporaryFileName());
        await File.WriteAllTextAsync(userNote, "mine", BackupWorkspace.Token);
        await File.WriteAllTextAsync(userFileInChunks, "mine too", BackupWorkspace.Token);
        await File.WriteAllBytesAsync(strayPack, DeterministicData.RandomBytes(1_000, 70), BackupWorkspace.Token);
        await File.WriteAllBytesAsync(leftoverTemporary, DeterministicData.RandomBytes(100, 71), BackupWorkspace.Token);

        var verified = (await workspace.VerifyAsync()).Completed();
        var afterVerify = new[] { userNote, userFileInChunks, strayPack, leftoverTemporary }.Select(File.Exists).ToList();
        _ = (await workspace.UpdateAsync()).Completed();

        Assert.Multiple(
            () => Assert.Equal(5, verified.ProcessedFiles),
            () => Assert.Empty(verified.Errors),
            () => Assert.DoesNotContain(false, afterVerify),
            () => Assert.True(File.Exists(userNote)),
            () => Assert.True(File.Exists(userFileInChunks)),
            () => Assert.False(File.Exists(strayPack)),
            () => Assert.False(File.Exists(leftoverTemporary))
        );
    }

    [Theory]
    [InlineData("missing", "SourcePathNotExist")]
    [InlineData("file", "SourceMustBeDirectory")]
    [InlineData("relative", "PathMustBeAbsoluteFormat(relative/backup)")]
    [InlineData("no-password", "PasswordRequired")]
    internal async Task VerifyRefusesARequestThatCannotNameAnArchive(string problem, string expected)
    {
        using var workspace = new BackupWorkspace();
        var file = workspace.WriteSourceText("file.bzc", "not a folder");

        var request = problem switch
        {
            "missing" => workspace.VerifyRequest(),
            "file" => workspace.VerifyRequest() with { BackupPath = file },
            "relative" => workspace.VerifyRequest() with { BackupPath = "relative/backup" },
            _ => workspace.VerifyRequest(" "),
        };

        Assert.Equal([expected], (await workspace.VerifyAsync(request)).FailureMessages());
    }

    private static async Task CreateArchiveAsync(BackupWorkspace workspace)
    {
        var shared = DeterministicData.RandomBytes(10_000, 72);
        _ = workspace.WriteSource("alpha.txt", DeterministicData.CompressibleBytes(30_000, 73));
        _ = workspace.WriteSource("beta.bin", DeterministicData.RandomBytes(20_000, 74));
        _ = workspace.WriteSource("gamma/shared-1.dat", shared);
        _ = workspace.WriteSource("gamma/shared-2.dat", shared);
        _ = workspace.WriteSource("empty.txt", []);
        _ = (await workspace.CreateAsync()).Completed();
    }

    private static async Task DamageSharedChunkAsync(BackupWorkspace workspace, string pack)
    {
        var manifest = await workspace.ReadManifestAsync();
        var shared = manifest.Files.Single(static file => file.OriginalPath == "gamma/shared-1.dat").Chunks.Single();
        await ArchiveDamage.FlipByteAsync(pack, shared.Offset + (shared.Length / 2));
    }
}
