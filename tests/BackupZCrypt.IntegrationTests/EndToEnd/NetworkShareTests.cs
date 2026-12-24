using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Common;
using BackupZCrypt.IntegrationTests.Support;
using BackupZCrypt.TestUtilities.FileSystem;

namespace BackupZCrypt.IntegrationTests.EndToEnd;

/// <summary>
/// Runs every operation on folders reached by the path of a network share, which has no drive letter.
/// </summary>
public sealed class NetworkShareTests
{
    [Fact]
    internal async Task ABackupOnANetworkShareIsCreatedUpdatedVerifiedAndRestored()
    {
        using BackupWorkspace workspace = new();
        string backup = Path.Join(NetworkShare.OfOrSkip(workspace.Root.FullPath), "backup");
        string restored = Path.Join(NetworkShare.OfOrSkip(workspace.Root.FullPath), "restore");
        _ = workspace.WriteSourceText("a.txt", "first");

        BackupResult created = (await workspace.CreateAsync(workspace.CreateRequest() with { DestinationPath = backup })).Completed();
        _ = workspace.WriteSourceText("b.txt", "second");
        BackupResult updated = (
            await workspace.UpdateAsync(new UpdateBackupRequest(workspace.SourcePath, backup, BackupWorkspace.Password))
        ).Completed();
        BackupResult verified = (await workspace.VerifyAsync(new VerifyBackupRequest(backup, BackupWorkspace.Password))).Completed();
        BackupResult recovered = (
            await workspace.RestoreAsync(new RestoreBackupRequest(backup, restored, BackupWorkspace.Password))
        ).Completed();

        DirectorySnapshot.AssertEquivalent(workspace.SourceSnapshot(), workspace.RestoreSnapshot());
        Assert.Multiple(
            () => Assert.True(created.IsSuccess),
            () => Assert.True(updated.IsSuccess),
            () => Assert.True(verified.IsSuccess),
            () => Assert.True(recovered.IsSuccess)
        );
    }
}
