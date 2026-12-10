using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Infrastructure.FileSystem;
using BackupZCrypt.IntegrationTests.Support;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.TestUtilities.FileSystem;

namespace BackupZCrypt.IntegrationTests.Infrastructure.FileSystem;

/// <summary>
/// Exercises <see cref="FileOperationsService"/> against the real file system: listing, link handling,
/// sharing, atomic publication, and bounded reads.
/// </summary>
public sealed class FileOperationsServiceTests
{
    private readonly FileOperationsService service = new();

    [Fact]
    internal async Task GetFilesListsMatchingFilesAtEveryDepth()
    {
        using TemporaryDirectory directory = new();
        var top = directory.WriteText("top.txt", "1");
        var nested = directory.WriteText(Path.Join("a", "b", "nested.txt"), "2");
        _ = directory.WriteText(Path.Join("a", "skipped.log"), "3");
        _ = directory.CreateDirectory(Path.Join("a", "empty"));

        var files = await this.service.GetFilesAsync(directory.FullPath, "*.txt", BackupWorkspace.Token);

        Assert.Equal([nested, top], files.Order(StringComparer.Ordinal));
    }

    [Fact]
    internal async Task GetFilesNeitherFollowsNorReturnsALinkedFolder()
    {
        using TemporaryDirectory directory = new();
        var root = directory.CreateDirectory("root");
        var kept = directory.WriteText(Path.Join("root", "kept.txt"), "1");
        var outside = directory.CreateDirectory("outside");
        _ = directory.WriteText(Path.Join("outside", "secret.txt"), "2");
        FileSystemLinks.CreateDirectoryLinkOrSkip(Path.Join(root, "linked"), outside);

        var files = await this.service.GetFilesAsync(root, cancellationToken: BackupWorkspace.Token);

        Assert.Equal([kept], files);
        Assert.Multiple(
            () => Assert.True(this.service.IsReparsePoint(Path.Join(root, "linked"))),
            () => Assert.False(this.service.IsReparsePoint(outside)),
            () => Assert.False(this.service.IsReparsePoint(kept))
        );
    }

    [Fact]
    internal void GetDirectoryEntryNamesListsTheFilesAndFoldersOfOneLevelOnly()
    {
        using TemporaryDirectory directory = new();
        _ = directory.WriteText("file.txt", "1");
        _ = directory.WriteText(Path.Join("folder", "nested.txt"), "2");

        Assert.Equal(["file.txt", "folder"], this.service.GetDirectoryEntryNames(directory.FullPath).Order(StringComparer.Ordinal));
    }

    [Fact]
    internal void GetDirectoryEntryNamesOfAMissingFolderThrows()
    {
        using TemporaryDirectory directory = new();

        _ = Assert.Throws<DirectoryNotFoundException>(() => this.service.GetDirectoryEntryNames(directory.Combine("missing")));
    }

    [Fact]
    internal async Task ExistenceChecksTellFilesFromFolders()
    {
        using TemporaryDirectory directory = new();
        var file = directory.WriteText("file.txt", "1");
        var folder = directory.Combine("a", "b");
        await this.service.CreateDirectoryAsync(folder, BackupWorkspace.Token);

        Assert.Multiple(
            () => Assert.True(this.service.FileExists(file)),
            () => Assert.False(this.service.DirectoryExists(file)),
            () => Assert.True(this.service.DirectoryExists(folder)),
            () => Assert.False(this.service.FileExists(folder)),
            () => Assert.False(this.service.FileExists(directory.Combine("missing.txt")))
        );
    }

    [Fact]
    internal void DeleteEmptyDirectoryRefusesAFolderThatStillHoldsAFile()
    {
        using TemporaryDirectory directory = new();
        var folder = directory.CreateDirectory("folder");
        var file = directory.WriteText(Path.Join("folder", "kept.txt"), "1");
        var empty = directory.CreateDirectory("empty");

        _ = Assert.Throws<IOException>(() => this.service.DeleteEmptyDirectory(folder));
        this.service.DeleteEmptyDirectory(empty);

        Assert.Multiple(
            () => Assert.True(File.Exists(file)),
            () => Assert.False(Directory.Exists(empty))
        );
    }

    [Fact]
    internal void MoveFileReplacesAnExistingTargetAndDeleteFileRemovesIt()
    {
        using TemporaryDirectory directory = new();
        var source = directory.WriteText("source.txt", "new");
        var target = directory.WriteText("target.txt", "old");

        this.service.MoveFile(source, target);
        var moved = File.ReadAllText(target);
        var size = this.service.GetFileSize(target);
        this.service.DeleteFile(target);

        Assert.Multiple(
            () => Assert.Equal("new", moved),
            () => Assert.Equal(3, size),
            () => Assert.False(File.Exists(source)),
            () => Assert.False(File.Exists(target))
        );
    }

    [Fact]
    internal async Task ReadStreamSharesTheFileWithAProgramThatKeepsItOpenForWriting()
    {
        using TemporaryDirectory directory = new();
        var content = DeterministicData.RandomBytes(10_000, 160);
        var path = directory.WriteFile("shared.log", content);
        await using FileStream writer = new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);

        await using var reader = this.service.OpenReadStream(path, 4096);
        using MemoryStream copy = new();
        await reader.CopyToAsync(copy, BackupWorkspace.Token);

        Assert.Equal(content, copy.ToArray());
    }

    [Fact]
    internal async Task WriteFileAtomicallyPublishesTheWholeFileAndLeavesNoTemporaryFile()
    {
        using TemporaryDirectory directory = new();
        var content = DeterministicData.RandomBytes(200_000, 161);
        var path = directory.Combine("published.bin");

        await this.service.WriteFileAtomicallyAsync(
            path,
            async (stream, token) => await stream.WriteAsync(content, token),
            BackupWorkspace.Token
        );

        Assert.Equal(content, await File.ReadAllBytesAsync(path, BackupWorkspace.Token));
        Assert.Equal([path], Directory.GetFiles(directory.FullPath));
    }

    [Fact]
    internal async Task WriteFileAtomicallyReplacesAReadOnlyFile()
    {
        using TemporaryDirectory directory = new();
        var path = directory.WriteText("target.txt", "old");
        File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);

        await this.service.WriteFileAtomicallyAsync(
            path,
            async (stream, token) => await stream.WriteAsync("new"u8.ToArray(), token),
            BackupWorkspace.Token
        );

        Assert.Equal("new", await File.ReadAllTextAsync(path, BackupWorkspace.Token));
    }

    [Fact]
    internal async Task WriteFileAtomicallyThatFailsKeepsThePreviousFileAndRemovesItsTemporaryFile()
    {
        using TemporaryDirectory directory = new();
        var path = directory.WriteText("target.txt", "previous");

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(
            () => this.service.WriteFileAtomicallyAsync(
                path,
                async (stream, token) =>
                {
                    await stream.WriteAsync(DeterministicData.RandomBytes(100_000, 162), token);
                    throw new InvalidOperationException("writer failed");
                },
                BackupWorkspace.Token
            )
        );

        Assert.Multiple(
            () => Assert.Equal("writer failed", thrown.Message),
            () => Assert.Equal("previous", File.ReadAllText(path)),
            () => Assert.Equal([path], Directory.GetFiles(directory.FullPath))
        );
    }

    [Fact]
    internal async Task WriteFileAtomicallyCancelledAfterWritingNeverPublishes()
    {
        using TemporaryDirectory directory = new();
        var path = directory.WriteText("target.txt", "previous");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(BackupWorkspace.Token);

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => this.service.WriteFileAtomicallyAsync(
                path,
                async (stream, _) =>
                {
                    await stream.WriteAsync("replacement"u8.ToArray(), BackupWorkspace.Token);
                    await cancellation.CancelAsync();
                },
                cancellation.Token
            )
        );

        Assert.Equal("previous", await File.ReadAllTextAsync(path, BackupWorkspace.Token));
        Assert.Equal([path], Directory.GetFiles(directory.FullPath));
    }

    [Fact]
    internal async Task WriteFileAtomicallyRefusesAPathWithoutAParentFolder()
    {
        var root = Path.GetPathRoot(Path.GetTempPath())!;

        _ = await Assert.ThrowsAsync<InvalidOperationException>(
            () => this.service.WriteFileAtomicallyAsync(root, static (_, _) => Task.CompletedTask, BackupWorkspace.Token)
        );
    }

    [Fact]
    internal async Task ReadAllBytesBoundedReadsAFileExactlyAtTheLimit()
    {
        using TemporaryDirectory directory = new();
        var content = DeterministicData.RandomBytes(4_096, 163);
        var path = directory.WriteFile("exact.bin", content);
        var empty = directory.WriteFile("empty.bin", []);

        Assert.Equal(content, await this.service.ReadAllBytesBoundedAsync(path, content.Length, BackupWorkspace.Token));
        Assert.Empty(await this.service.ReadAllBytesBoundedAsync(empty, 0, BackupWorkspace.Token));
    }

    [Fact]
    internal async Task ReadAllBytesBoundedRefusesAFileOverTheLimitOrANegativeLimit()
    {
        using TemporaryDirectory directory = new();
        var path = directory.WriteFile("large.bin", DeterministicData.RandomBytes(4_097, 164));

        _ = await Assert.ThrowsAsync<InvalidDataException>(
            () => this.service.ReadAllBytesBoundedAsync(path, 4_096, BackupWorkspace.Token)
        );
        _ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => this.service.ReadAllBytesBoundedAsync(path, -1, BackupWorkspace.Token)
        );
    }

    [Fact]
    internal void ClearReadOnlyFlagClearsOnlyTheReadOnlyFlagAndIgnoresAMissingFile()
    {
        using TemporaryDirectory directory = new();
        var path = directory.WriteText("locked.txt", "1");
        File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);

        FileOperationsService.ClearReadOnlyFlag(path);
        FileOperationsService.ClearReadOnlyFlag(directory.Combine("missing.txt"));

        Assert.False(File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly));
    }

    [Fact]
    internal async Task TemporaryNamesOfAtomicWritesAreRecognizedAsLeftoversOfThisProgram()
    {
        using TemporaryDirectory directory = new();
        var path = directory.Combine("target.txt");
        string? temporary = null;

        await this.service.WriteFileAtomicallyAsync(
            path,
            (stream, _) =>
            {
                temporary = Assert.Single(Directory.GetFiles(directory.FullPath));
                return Task.CompletedTask;
            },
            BackupWorkspace.Token
        );

        Assert.True(BackupLayout.IsTemporaryFileName(Path.GetFileName(temporary!)));
    }
}
