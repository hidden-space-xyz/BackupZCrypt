using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.IntegrationTests.Support;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.TestUtilities.FileSystem;

using Microsoft.Extensions.DependencyInjection;

namespace BackupZCrypt.IntegrationTests.EndToEnd;

/// <summary>
/// Checks what guards an archive across operations on the real file system: the lock a running create
/// or update holds, the refusal to write into a folder holding other data, to back up a folder without
/// files, or to restore one without a backup, and the single key derivation each operation pays for.
/// </summary>
public sealed class OperationGuardTests
{
    [Theory]
    [InlineData("create")]
    [InlineData("update")]
    [InlineData("restore")]
    [InlineData("verify")]
    internal async Task OperationOnABackupAnotherRunIsWritingIsRefusedAndChangesNothing(string operation)
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("a.txt", DeterministicData.CompressibleBytes(2_000, 140));
        _ = (await workspace.CreateAsync()).Completed();
        _ = workspace.WriteSource("b.txt", DeterministicData.CompressibleBytes(2_000, 141));
        var before = workspace.BackupSnapshot();
        var lockService = workspace.Services.GetRequiredService<IFileLockService>();

        string[] messages;
        using (lockService.AcquireExclusiveLock(Path.Join(workspace.BackupPath, BackupConstants.LockFileName)))
        {
            var result = operation switch
            {
                "create" => await workspace.CreateAsync(workspace.CreateRequest(proceed: true)),
                "update" => await workspace.UpdateAsync(),
                "restore" => await workspace.RestoreAsync(),
                _ => await workspace.VerifyAsync(),
            };
            messages = result.FailureMessages();
        }

        Assert.Equal(["BackupInUse"], messages);
        DirectorySnapshot.AssertEquivalent(before, workspace.BackupSnapshot());
        Assert.False(Directory.Exists(workspace.RestorePath));
    }

    [Fact]
    internal async Task CreateIntoAFolderHoldingOtherFilesIsRefusedAndTheFolderIsLeftAlone()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("a.txt", DeterministicData.CompressibleBytes(2_000, 142));
        _ = workspace.Root.WriteText(Path.Join("backup", "notes.txt"), "the user's own file");
        var before = workspace.BackupSnapshot();

        var result = await workspace.CreateAsync(workspace.CreateRequest(proceed: true));

        Assert.Equal(["DestinationNotEmpty"], result.FailureMessages());
        DirectorySnapshot.AssertEquivalent(before, workspace.BackupSnapshot());
    }

    [Fact]
    internal async Task CreateFromAFolderWithoutFilesIsRefusedAndCreatesNothing()
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.CreateSourceDirectory("only/empty/folders");

        var result = await workspace.CreateAsync();

        Assert.Equal(["SourceDirectoryEmpty"], result.FailureMessages());
        Assert.False(Directory.Exists(workspace.BackupPath));
    }

    [Fact]
    internal async Task RestoreOfAFolderWithoutABackupIsRefusedAndCreatesNothing()
    {
        using var workspace = new BackupWorkspace();
        _ = Directory.CreateDirectory(workspace.BackupPath);

        var result = await workspace.RestoreAsync();

        Assert.Equal(["ManifestRequiredForDecryption"], result.FailureMessages());
        Assert.False(Directory.Exists(workspace.RestorePath));
    }

    [Theory]
    [InlineData(KeyDerivationAlgorithm.Argon2id, KeyDerivationAlgorithm.Scrypt)]
    [InlineData(KeyDerivationAlgorithm.Scrypt, KeyDerivationAlgorithm.Argon2id)]
    internal async Task EveryOperationDerivesTheArchiveKeyExactlyOnceWithTheArchivesFunction(
        KeyDerivationAlgorithm chosen,
        KeyDerivationAlgorithm other
    )
    {
        using var workspace = new BackupWorkspace();
        _ = workspace.WriteSource("a.txt", DeterministicData.CompressibleBytes(2_000, 143));
        _ = workspace.WriteSource("b.txt", DeterministicData.CompressibleBytes(2_000, 144));
        List<int> derivations = [];

        _ = (await workspace.CreateAsync(workspace.CreateRequest(keyDerivation: chosen))).Completed();
        derivations.Add(workspace.DerivationCount(chosen));
        _ = workspace.WriteSource("a.txt", DeterministicData.CompressibleBytes(2_500, 145));
        _ = (await workspace.UpdateAsync()).Completed();
        derivations.Add(workspace.DerivationCount(chosen));
        _ = (await workspace.RestoreAsync()).Completed();
        derivations.Add(workspace.DerivationCount(chosen));
        _ = (await workspace.VerifyAsync()).Completed();
        derivations.Add(workspace.DerivationCount(chosen));
        File.Delete(workspace.SourceFile("b.txt"));
        _ = (await workspace.UpdateAsync()).PendingWarnings();
        derivations.Add(workspace.DerivationCount(chosen));
        _ = (await workspace.UpdateAsync(workspace.UpdateRequest(proceed: true))).Completed();
        derivations.Add(workspace.DerivationCount(chosen));

        Assert.Equal([1, 2, 3, 4, 5, 6], derivations);
        Assert.Equal(0, workspace.DerivationCount(other));
    }
}
