using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.UnitTests.Application.Support;

namespace BackupZCrypt.UnitTests.Application.FileSystem;

/// <summary>
/// Tests for <see cref="FileOperationsServiceExtensions"/>.
/// </summary>
public sealed class FileOperationsServiceExtensionsTests
{
    private static readonly string Folder = TestPaths.Combine("folder");

    [Fact]
    internal async Task BytesAreWrittenAtomicallyToTheFinalPath()
    {
        var fileSystem = new InMemoryFileSystem();
        _ = fileSystem.AddDirectory(Folder);
        var path = Path.Join(Folder, "data.bin");

        await fileSystem.WriteAllBytesAtomicallyAsync(path, new byte[] { 1, 2, 3 }, TestContext.Current.CancellationToken);

        Assert.Equal([1, 2, 3], fileSystem.ReadFile(path));
    }

    [Fact]
    internal void DeletingReportsWhetherTheFileWasDeleted()
    {
        var fileSystem = new InMemoryFileSystem();
        var deletable = fileSystem.AddFile(Path.Join(Folder, "a.tmp"), [1]);
        var locked = fileSystem.AddFile(Path.Join(Folder, "b.tmp"), [1]);
        fileSystem.Fault = (operation, path) => operation is FileOperation.DeleteFile && path == locked ? new IOException("in use") : null;

        Assert.True(fileSystem.TryDeleteFile(deletable));
        Assert.False(fileSystem.TryDeleteFile(locked));
        Assert.Equal(["b.tmp"], fileSystem.FileNamesIn(Folder));
    }

    [Fact]
    internal void MeasuringReportsTheSizeOrZeroWhenItCannotBeRead()
    {
        var fileSystem = new InMemoryFileSystem();
        var file = fileSystem.AddFile(Path.Join(Folder, "a.bin"), new byte[42]);

        Assert.True(fileSystem.TryGetFileSize(file, out var size));
        Assert.Equal(42, size);
        Assert.False(fileSystem.TryGetFileSize(Path.Join(Folder, "missing.bin"), out var missing));
        Assert.Equal(0, missing);
    }

    [Fact]
    internal async Task AMissingServiceIsRejected()
    {
        IFileOperationsService service = null!;

        _ = Assert.Throws<ArgumentNullException>(() => service.TryDeleteFile(Folder));
        _ = Assert.Throws<ArgumentNullException>(() => service.TryGetFileSize(Folder, out _));
        _ = await Assert.ThrowsAsync<ArgumentNullException>(
            () => service.WriteAllBytesAtomicallyAsync(Folder, Array.Empty<byte>(), TestContext.Current.CancellationToken)
        );
    }
}
