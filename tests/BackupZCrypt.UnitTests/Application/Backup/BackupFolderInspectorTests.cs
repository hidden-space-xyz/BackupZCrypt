using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.UnitTests.Application.Support;

namespace BackupZCrypt.UnitTests.Application.Backup;

/// <summary>
/// Tests for <see cref="BackupFolderInspector"/>.
/// </summary>
public sealed class BackupFolderInspectorTests
{
    private const string Pack = "0123456789abcdef0123456789abcdef.bzc";

    private const string Temporary = ".0123456789abcdef01234567.tmp";

    private static readonly string Folder = TestPaths.Combine("backup");

    [Fact]
    internal void AnEmptyFolderHoldsNothingButABackupAndNoManifest()
    {
        var fileSystem = new InMemoryFileSystem();
        _ = fileSystem.AddDirectory(Folder);

        Assert.True(fileSystem.ContainsOnlyBackupFiles(Folder, out var containsBackup));
        Assert.False(containsBackup);
    }

    [Fact]
    internal void AFolderWithEverythingABackupWritesIsRecognizedWithItsManifest()
    {
        var fileSystem = new InMemoryFileSystem();
        _ = fileSystem.AddFile(Path.Join(Folder, BackupConstants.ManifestFileName), [1]);
        _ = fileSystem.AddFile(Path.Join(Folder, BackupConstants.LockFileName), []);
        _ = fileSystem.AddFile(Path.Join(Folder, Temporary), []);
        _ = fileSystem.AddFile(Path.Join(Folder, "chunks", Pack), [1]);
        _ = fileSystem.AddFile(Path.Join(Folder, "chunks", Pack + BackupConstants.QuarantineExtension), [1]);
        _ = fileSystem.AddFile(Path.Join(Folder, "chunks", Temporary), [1]);

        Assert.True(fileSystem.ContainsOnlyBackupFiles(Folder, out var containsBackup));
        Assert.True(containsBackup);
    }

    [Fact]
    internal void NamesAreRecognizedWhateverTheirCase()
    {
        var fileSystem = new InMemoryFileSystem();
        _ = fileSystem.AddFile(Path.Join(Folder, "MANIFEST.BZC"), [1]);
        _ = fileSystem.AddFile(Path.Join(Folder, "Backup.Lock"), []);
        _ = fileSystem.AddFile(Path.Join(Folder, "CHUNKS", "0123456789ABCDEF0123456789ABCDEF.BZC"), [1]);

        Assert.True(fileSystem.ContainsOnlyBackupFiles(Folder, out var containsBackup));
        Assert.True(containsBackup);
    }

    [Theory]
    [InlineData(BackupConstants.ManifestFileName)]
    [InlineData("chunks/" + Pack)]
    [InlineData("chunks/" + Pack + BackupConstants.QuarantineExtension)]
    internal void AManifestOrAPackOnItsOwnIsABackup(string relativePath)
    {
        var fileSystem = new InMemoryFileSystem();
        _ = fileSystem.AddFile(Path.Join(Folder, ManifestPathPolicy.ToPlatformPath(relativePath)), [1]);

        Assert.True(fileSystem.ContainsOnlyBackupFiles(Folder, out var containsBackup));
        Assert.True(containsBackup);
    }

    [Fact]
    internal void AFolderHoldingOnlyItsLockAndTemporaryFilesContainsNoBackup()
    {
        var fileSystem = new InMemoryFileSystem();
        _ = fileSystem.AddFile(Path.Join(Folder, BackupConstants.LockFileName), []);
        _ = fileSystem.AddFile(Path.Join(Folder, Temporary), [1]);
        _ = fileSystem.AddFile(Path.Join(Folder, "chunks", Temporary), [1]);

        Assert.True(fileSystem.ContainsOnlyBackupFiles(Folder, out var containsBackup));
        Assert.False(containsBackup);
    }

    [Theory]
    [InlineData("notes.txt")]
    [InlineData("chunks/notes.txt")]
    [InlineData("chunks/sub/" + Pack)]
    [InlineData("manifest.bzc/inner.txt")]
    [InlineData("backup.lock/inner.txt")]
    [InlineData(Temporary + "/inner.txt")]
    [InlineData("other/" + Pack)]
    internal void AnyOtherEntryMeansTheFolderHoldsUserData(string relativePath)
    {
        var fileSystem = new InMemoryFileSystem();
        _ = fileSystem.AddFile(Path.Join(Folder, ManifestPathPolicy.ToPlatformPath(relativePath)), [1]);

        Assert.False(fileSystem.ContainsOnlyBackupFiles(Folder, out _));
    }

    [Fact]
    internal void AChunksFileThatIsNotADirectoryIsUserData()
    {
        var fileSystem = new InMemoryFileSystem();
        _ = fileSystem.AddFile(Path.Join(Folder, "chunks"), [1]);

        Assert.False(fileSystem.ContainsOnlyBackupFiles(Folder, out _));
    }

    [Theory]
    [InlineData("chunks")]
    [InlineData(BackupConstants.LockFileName)]
    [InlineData(Temporary)]
    internal void ALinkWithABackupNameIsNeverTakenForPartOfTheBackup(string name)
    {
        var fileSystem = new InMemoryFileSystem();
        var path = Path.Join(Folder, name);

        if (name is "chunks")
        {
            _ = fileSystem.AddDirectory(path);
        }
        else
        {
            _ = fileSystem.AddFile(path, []);
        }

        fileSystem.MarkReparsePoint(path);

        Assert.False(fileSystem.ContainsOnlyBackupFiles(Folder, out _));
    }

    [Fact]
    internal void AFolderThatCannotBeListedPropagatesTheFailure()
    {
        var fileSystem = new InMemoryFileSystem();
        _ = fileSystem.AddDirectory(Folder);
        fileSystem.MarkInaccessible(Folder);

        _ = Assert.Throws<UnauthorizedAccessException>(() => fileSystem.ContainsOnlyBackupFiles(Folder, out _));
    }

    [Fact]
    internal void AMissingServiceIsRejected()
    {
        _ = Assert.Throws<ArgumentNullException>(
            () => ((IFileOperationsService)null!).ContainsOnlyBackupFiles(Folder, out _)
        );
    }
}
