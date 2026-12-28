using BackupZCrypt.IntegrationTests.Support;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.TestUtilities.FileSystem;

namespace BackupZCrypt.IntegrationTests.EndToEnd;

/// <summary>
/// Checks the space each operation says it needs before it runs, worked out from the real source
/// and the real archive, against a drive that reports too little free space.
/// </summary>
public sealed class PreviewWarningTests
{
    private const long FreeSpace = 100;

    [Fact]
    internal async Task CreateAsksFirstWhenTheDriveCannotHoldTheSourceWithRoomToSpare()
    {
        using var workspace = new BackupWorkspace(StubSystemStorage.WithFreeSpace(FreeSpace));
        _ = workspace.WriteSource("a.txt", DeterministicData.CompressibleBytes(6_000, 180));
        _ = workspace.WriteSource("b/c.txt", DeterministicData.CompressibleBytes(4_000, 181));

        var pending = (await workspace.CreateAsync()).PendingWarnings();

        Assert.Equal(["LowDiskSpaceFormat(100, 12000)"], pending);
        Assert.False(Directory.Exists(workspace.BackupPath));
    }

    [Fact]
    internal async Task UpdateAsksFirstWhenTheDriveCannotHoldTheFilesItRewrites()
    {
        using var workspace = new BackupWorkspace(StubSystemStorage.WithFreeSpace(FreeSpace));
        _ = workspace.WriteSource("same.txt", DeterministicData.CompressibleBytes(50_000, 182));
        _ = workspace.WriteSource("changed.txt", DeterministicData.CompressibleBytes(10_000, 183));
        _ = (await workspace.CreateAsync(workspace.CreateRequest(proceed: true))).Completed();
        _ = workspace.WriteSource("changed.txt", DeterministicData.CompressibleBytes(20_000, 184));
        _ = workspace.WriteSource("added.txt", DeterministicData.CompressibleBytes(5_000, 185));
        var before = workspace.BackupSnapshot();

        var pending = (await workspace.UpdateAsync()).PendingWarnings();

        Assert.Equal(["LowDiskSpaceFormat(100, 30000)"], pending);
        DirectorySnapshot.AssertEquivalent(before, workspace.BackupSnapshot());
    }

    [Fact]
    internal async Task RestoreAsksFirstWhenTheDriveCannotHoldEveryRestoredFile()
    {
        using var workspace = new BackupWorkspace(StubSystemStorage.WithFreeSpace(FreeSpace));
        _ = workspace.WriteSource("a.txt", DeterministicData.CompressibleBytes(7_000, 186));
        _ = workspace.WriteSource("b.txt", DeterministicData.CompressibleBytes(7_000, 186));
        _ = (await workspace.CreateAsync(workspace.CreateRequest(proceed: true))).Completed();

        var pending = (await workspace.RestoreAsync()).PendingWarnings();

        Assert.Equal(["LowDiskSpaceFormat(100, 14000)"], pending);
        Assert.False(Directory.Exists(workspace.RestorePath));
    }

    [Fact]
    internal async Task RestoreAsksFirstWithItsSizeWhenTheFreeSpaceCannotBeRead()
    {
        using var workspace = new BackupWorkspace(StubSystemStorage.WithFreeSpace(-1));
        _ = workspace.WriteSource("a.txt", DeterministicData.CompressibleBytes(7_000, 187));
        _ = workspace.WriteSource("b.txt", DeterministicData.CompressibleBytes(7_000, 187));
        _ = (await workspace.CreateAsync()).Completed();

        var pending = (await workspace.RestoreAsync()).PendingWarnings();

        Assert.Equal(["UnknownDiskSpaceFormat(14000)"], pending);
        Assert.False(Directory.Exists(workspace.RestorePath));
        _ = (await workspace.RestoreAsync(workspace.RestoreRequest(proceed: true))).Completed();
        DirectorySnapshot.AssertEquivalent(workspace.SourceSnapshot(), workspace.RestoreSnapshot());
    }
}
