using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Infrastructure.FileSystem;
using BackupZCrypt.IntegrationTests.Support;
using BackupZCrypt.TestUtilities.FileSystem;

namespace BackupZCrypt.IntegrationTests.Infrastructure.FileSystem;

/// <summary>
/// Takes and probes real lock files with <see cref="FileLockService"/>.
/// </summary>
public sealed class FileLockServiceTests
{
    private readonly FileLockService service = new();

    [Fact]
    internal void LockIsSeenAsHeldWhileItIsHeldAndItsFileIsGoneOnceReleased()
    {
        using var directory = new TemporaryDirectory();
        var path = directory.Combine("backup.lock");

        bool heldWhileHeld;
        bool existedWhileHeld;
        using (this.service.AcquireExclusiveLock(path))
        {
            heldWhileHeld = this.service.IsLockHeld(path);
            existedWhileHeld = File.Exists(path);
        }

        Assert.Multiple(
            () => Assert.True(heldWhileHeld),
            () => Assert.True(existedWhileHeld),
            () => Assert.False(this.service.IsLockHeld(path)),
            () => Assert.False(File.Exists(path))
        );
    }

    [Fact]
    internal void SecondLockOnTheSameFileIsRefusedUntilTheFirstIsReleased()
    {
        using var directory = new TemporaryDirectory();
        var path = directory.Combine("backup.lock");

        using (this.service.AcquireExclusiveLock(path))
        {
            var refusal = Assert.ThrowsAny<IOException>(() => this.service.AcquireExclusiveLock(path));
            Assert.True(FileSharing.IsViolation(refusal));
        }

        using var second = this.service.AcquireExclusiveLock(path);
        Assert.True(this.service.IsLockHeld(path));
    }

    [Fact]
    internal void LockFileLeftBehindByAnEndedRunIsNotHeldAndCanBeTaken()
    {
        using var directory = new TemporaryDirectory();
        var path = directory.WriteText("backup.lock", "left behind");

        var heldBefore = this.service.IsLockHeld(path);
        using (this.service.AcquireExclusiveLock(path))
        {
            Assert.True(this.service.IsLockHeld(path));
        }

        Assert.False(heldBefore);
        Assert.False(File.Exists(path));
    }

    [Fact]
    internal void MissingLockFileOrFolderIsNotHeld()
    {
        using var directory = new TemporaryDirectory();

        Assert.False(this.service.IsLockHeld(directory.Combine("backup.lock")));
        Assert.False(this.service.IsLockHeld(directory.Combine("missing", "backup.lock")));
    }

    [Fact]
    internal void LockFileThatCannotBeCreatedIsNotReportedAsHeldByAnotherProcess()
    {
        using var directory = new TemporaryDirectory();

        var failure = Assert.ThrowsAny<IOException>(
            () => this.service.AcquireExclusiveLock(directory.Combine("missing", "backup.lock"))
        );

        Assert.False(FileSharing.IsViolation(failure));
    }

    [Fact]
    internal void LockFileThatIsAFileLinkIsRefusedAndNeverReportedAsHeld()
    {
        using var directory = new TemporaryDirectory();
        var target = directory.WriteText("target.txt", "not a lock");
        var path = directory.Combine("backup.lock");
        FileSystemLinks.CreateFileLinkOrSkip(path, target);

        _ = Assert.Throws<InvalidDataException>(() => this.service.AcquireExclusiveLock(path));
        Assert.False(this.service.IsLockHeld(path));
        Assert.Equal("not a lock", File.ReadAllText(target));
    }

    [Fact]
    internal void LockFileThatIsALinkIsRefusedAndNeverReportedAsHeld()
    {
        using var directory = new TemporaryDirectory();
        var target = directory.CreateDirectory("target");
        var path = directory.Combine("backup.lock");
        FileSystemLinks.CreateDirectoryLinkOrSkip(path, target);

        _ = Assert.Throws<InvalidDataException>(() => this.service.AcquireExclusiveLock(path));
        Assert.False(this.service.IsLockHeld(path));
        Assert.Empty(Directory.GetFileSystemEntries(target));
    }
}
