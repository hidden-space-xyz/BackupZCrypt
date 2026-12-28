using System.Text;

using BackupZCrypt.Application.FileSystem;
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
    internal async Task GetFilesListsEveryFileAtEveryDepth()
    {
        using var directory = new TemporaryDirectory();
        var top = directory.WriteText("top.txt", "1");
        var nested = directory.WriteText(Path.Join("a", "b", "nested.txt"), "2");
        var log = directory.WriteText(Path.Join("a", "other.log"), "3");
        _ = directory.CreateDirectory(Path.Join("a", "empty"));

        var files = await this.service.GetFilesAsync(directory.FullPath, BackupWorkspace.Token);

        Assert.Equal([nested, log, top], files.Order(StringComparer.Ordinal));
    }

    [Fact]
    internal async Task GetFilesNeitherFollowsNorReturnsALinkedFolder()
    {
        using var directory = new TemporaryDirectory();
        var root = directory.CreateDirectory("root");
        var kept = directory.WriteText(Path.Join("root", "kept.txt"), "1");
        var outside = directory.CreateDirectory("outside");
        _ = directory.WriteText(Path.Join("outside", "secret.txt"), "2");
        FileSystemLinks.CreateDirectoryLinkOrSkip(Path.Join(root, "linked"), outside);

        var files = await this.service.GetFilesAsync(root, BackupWorkspace.Token);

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
        using var directory = new TemporaryDirectory();
        _ = directory.WriteText("file.txt", "1");
        _ = directory.WriteText(Path.Join("folder", "nested.txt"), "2");

        Assert.Equal(["file.txt", "folder"], this.service.GetDirectoryEntryNames(directory.FullPath).Order(StringComparer.Ordinal));
    }

    [Fact]
    internal void GetDirectoryEntryNamesOfAMissingFolderThrows()
    {
        using var directory = new TemporaryDirectory();

        _ = Assert.Throws<DirectoryNotFoundException>(() => this.service.GetDirectoryEntryNames(directory.Combine("missing")));
    }

    [Fact]
    internal async Task ExistenceChecksTellFilesFromFolders()
    {
        using var directory = new TemporaryDirectory();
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
    internal async Task CreatePrivateDirectoryCreatesEveryMissingFolderAndAcceptsAnExistingOne()
    {
        using var directory = new TemporaryDirectory();
        var folder = directory.Combine("a", "b", "c");

        await this.service.CreatePrivateDirectoryAsync(folder + Path.DirectorySeparatorChar, BackupWorkspace.Token);
        var file = directory.WriteText(Path.Join("a", "b", "c", "kept.txt"), "1");
        await this.service.CreatePrivateDirectoryAsync(folder, BackupWorkspace.Token);

        Assert.True(File.Exists(file));
    }

    [Fact]
    internal async Task CreatePrivateDirectoryLetsOnlyTheOwnerOpenWhatItCreatesAndLeavesTheRestAsItWasOutsideWindows()
    {
        UnixPermissions.SkipOnWindows();

        using var directory = new TemporaryDirectory();
        var existing = directory.CreateDirectory("existing");
        UnixPermissions.Set(existing, UnixPermissions.SharedFolder);

        await this.service.CreatePrivateDirectoryAsync(Path.Join(existing, "a", "b"), BackupWorkspace.Token);

        Assert.Multiple(
            () => Assert.Equal(UnixPermissions.SharedFolder, UnixPermissions.Of(existing)),
            () => Assert.Equal(UnixPermissions.OwnerOnlyFolder, UnixPermissions.Of(Path.Join(existing, "a"))),
            () => Assert.Equal(UnixPermissions.OwnerOnlyFolder, UnixPermissions.Of(Path.Join(existing, "a", "b")))
        );
    }

    [Theory]
    [InlineData(0b111_000_000, false)]
    [InlineData(0b111_101_101, true)]
    [InlineData(0b111_001_000, true)]
    [InlineData(0b111_000_001, true)]
    internal void IsOpenToOtherUsersReportsAnyGroupOrOtherPermissionOutsideWindows(int mode, bool expected)
    {
        UnixPermissions.SkipOnWindows();

        using var directory = new TemporaryDirectory();
        UnixPermissions.Set(directory.FullPath, (UnixFileMode)mode);

        Assert.Equal(expected, this.service.IsOpenToOtherUsers(directory.FullPath));
    }

    [Fact]
    internal void IsOpenToOtherUsersIsNeverReportedOnWindows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has no Unix permission bits.");

        using var directory = new TemporaryDirectory();

        Assert.False(this.service.IsOpenToOtherUsers(directory.FullPath));
    }

    [Fact]
    internal void DeleteEmptyDirectoryRefusesAFolderThatStillHoldsAFile()
    {
        using var directory = new TemporaryDirectory();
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
        using var directory = new TemporaryDirectory();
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
        using var directory = new TemporaryDirectory();
        var content = DeterministicData.RandomBytes(10_000, 160);
        var path = directory.WriteFile("shared.log", content);
        await using var writer = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);

        await using var reader = this.service.OpenReadStream(path, 4096);
        using var copy = new MemoryStream();
        await reader.CopyToAsync(copy, BackupWorkspace.Token);

        Assert.Equal(content, copy.ToArray());
    }

    [Fact]
    internal async Task WriteFileAtomicallyPublishesTheWholeFileAndLeavesNoTemporaryFile()
    {
        using var directory = new TemporaryDirectory();
        var content = DeterministicData.RandomBytes(200_000, 161);
        var path = directory.Combine("published.bin");

        await this.service.WriteFileAtomicallyAsync(
            path,
            async (stream, token) => await stream.WriteAsync(content, token),
            WriteDurability.Always,
            cancellationToken: BackupWorkspace.Token
        );

        Assert.Equal(content, await File.ReadAllBytesAsync(path, BackupWorkspace.Token));
        Assert.Equal([path], Directory.GetFiles(directory.FullPath));
    }

    [Fact]
    internal async Task WriteFileAtomicallyPublishesANewFileAndItsReplacementWhenOnlyReplacementsAreFlushed()
    {
        using var directory = new TemporaryDirectory();
        var path = directory.Combine("target.txt");

        foreach (var content in new[] { "first", "second" })
        {
            await this.service.WriteFileAtomicallyAsync(
                path,
                async (stream, token) => await stream.WriteAsync(Encoding.UTF8.GetBytes(content), token),
                WriteDurability.WhenReplacing,
                cancellationToken: BackupWorkspace.Token
            );

            Assert.Equal(content, await File.ReadAllTextAsync(path, BackupWorkspace.Token));
            Assert.Equal([path], Directory.GetFiles(directory.FullPath));
        }
    }

    [Theory]
    [InlineData(WriteDurability.Always, false, true)]
    [InlineData(WriteDurability.Always, true, true)]
    [InlineData(WriteDurability.WhenReplacing, false, false)]
    [InlineData(WriteDurability.WhenReplacing, true, true)]
    internal void OnlyAFileThatReplacesNothingMaySkipTheFlushToTheDevice(WriteDurability durability, bool exists, bool flushed)
    {
        using var directory = new TemporaryDirectory();
        var path = exists ? directory.WriteText("target.txt", "old") : directory.Combine("target.txt");

        Assert.Equal(flushed, FileOperationsService.MustReachTheDevice(path, durability));
    }

    [Fact]
    internal async Task WriteFileAtomicallyHandsEveryWriteToTheFileInsteadOfBufferingIt()
    {
        using var directory = new TemporaryDirectory();
        byte[]? onDisk = null;

        await this.service.WriteFileAtomicallyAsync(
            directory.Combine("target.txt"),
            async (stream, token) =>
            {
                await stream.WriteAsync("small"u8.ToArray(), token);
                await using var reader = File.Open(
                    Assert.Single(Directory.GetFiles(directory.FullPath)),
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite
                );
                using var copy = new MemoryStream();
                await reader.CopyToAsync(copy, token);
                onDisk = copy.ToArray();
            },
            WriteDurability.Always,
            cancellationToken: BackupWorkspace.Token
        );

        Assert.Equal("small"u8.ToArray(), onDisk);
    }

    [Fact]
    internal async Task WriteFileAtomicallyCreatesTheTemporaryFileNoMoreOpenThanTheModeItIsGivenOutsideWindows()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no Unix permission bits.");

        using var directory = new TemporaryDirectory();
        var path = directory.Combine("private.key");
        const int mode = 0b110_000_000;
        var metadata = new FileMetadataService();
        int? whileWriting = null;

        await this.service.WriteFileAtomicallyAsync(
            path,
            (_, _) =>
            {
                whileWriting = metadata.GetFileMetadata(Assert.Single(Directory.GetFiles(directory.FullPath))).UnixMode;
                return Task.CompletedTask;
            },
            WriteDurability.Always,
            mode | 0b1_000_000_000,
            BackupWorkspace.Token
        );

        Assert.Equal(mode, whileWriting);
        Assert.Equal(mode, metadata.GetFileMetadata(path).UnixMode);
    }

    [Fact]
    internal async Task WriteFileAtomicallyReplacesAReadOnlyFile()
    {
        using var directory = new TemporaryDirectory();
        var path = directory.WriteText("target.txt", "old");
        File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);

        await this.service.WriteFileAtomicallyAsync(
            path,
            async (stream, token) => await stream.WriteAsync("new"u8.ToArray(), token),
            WriteDurability.Always,
            cancellationToken: BackupWorkspace.Token
        );

        Assert.Equal("new", await File.ReadAllTextAsync(path, BackupWorkspace.Token));
    }

    [Fact]
    internal async Task WriteFileAtomicallyThatFailsKeepsThePreviousFileAndRemovesItsTemporaryFile()
    {
        using var directory = new TemporaryDirectory();
        var path = directory.WriteText("target.txt", "previous");

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(
            () => this.service.WriteFileAtomicallyAsync(
                path,
                async (stream, token) =>
                {
                    await stream.WriteAsync(DeterministicData.RandomBytes(100_000, 162), token);
                    throw new InvalidOperationException("writer failed");
                },
                WriteDurability.Always,
                cancellationToken: BackupWorkspace.Token
            )
        );

        Assert.Multiple(
            () => Assert.Equal("writer failed", thrown.Message),
            () => Assert.Equal("previous", File.ReadAllText(path)),
            () => Assert.Equal([path], Directory.GetFiles(directory.FullPath))
        );
    }

    [Fact]
    internal async Task WriteFileAtomicallyThatFailsRemovesATemporaryFileItsWriterMadeReadOnly()
    {
        using var directory = new TemporaryDirectory();
        var path = directory.Combine("target.txt");
        var metadata = new FileMetadataService();
        bool? readOnly = null;

        _ = await Assert.ThrowsAsync<InvalidOperationException>(
            () => this.service.WriteFileAtomicallyAsync(
                path,
                (stream, _) =>
                {
                    metadata.ApplyFileMetadata(stream, null, isReadOnly: true, isHidden: null, unixMode: null);
                    readOnly = metadata.GetFileMetadata(Assert.Single(Directory.GetFiles(directory.FullPath))).IsReadOnly;
                    throw new InvalidOperationException("writer failed");
                },
                WriteDurability.Always,
                cancellationToken: BackupWorkspace.Token
            )
        );

        Assert.True(readOnly);
        Assert.Empty(Directory.GetFileSystemEntries(directory.FullPath));
    }

    [Fact]
    internal async Task WriteFileAtomicallyCancelledAfterWritingNeverPublishes()
    {
        using var directory = new TemporaryDirectory();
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
                WriteDurability.Always,
                cancellationToken: cancellation.Token
            )
        );

        Assert.Equal("previous", await File.ReadAllTextAsync(path, BackupWorkspace.Token));
        Assert.Equal([path], Directory.GetFiles(directory.FullPath));
    }

    [Fact]
    internal async Task WriteFileAtomicallyWaitsForAProgramReadingTheTarget()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows refuses to rename over a file another program holds.");

        using var directory = new TemporaryDirectory();
        var path = directory.WriteText("target.txt", "old");
        using var holder = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var clock = new InstantClock(wait =>
        {
            if (wait is 2)
            {
                holder.Dispose();
            }
        });

        await new FileOperationsService(clock).WriteFileAtomicallyAsync(
            path,
            async (stream, token) => await stream.WriteAsync("new"u8.ToArray(), token),
            WriteDurability.Always,
            cancellationToken: BackupWorkspace.Token
        );

        Assert.Equal("new", await File.ReadAllTextAsync(path, BackupWorkspace.Token));
        Assert.Equal([path], Directory.GetFiles(directory.FullPath));
        Assert.Equal([100, 200], clock.Waits);
    }

    [Fact]
    internal async Task WriteFileAtomicallyWaitsForAProgramReadingTheTemporaryFile()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows refuses to rename a file another program holds.");

        using var directory = new TemporaryDirectory();
        var path = directory.Combine("target.txt");
        FileStream? holder = null;
        var clock = new InstantClock(_ => holder!.Dispose());

        await new FileOperationsService(clock).WriteFileAtomicallyAsync(
            path,
            async (stream, token) =>
            {
                await stream.WriteAsync("new"u8.ToArray(), token);
                holder = File.Open(
                    Assert.Single(Directory.GetFiles(directory.FullPath)),
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite
                );
            },
            WriteDurability.Always,
            cancellationToken: BackupWorkspace.Token
        );

        Assert.Equal("new", await File.ReadAllTextAsync(path, BackupWorkspace.Token));
        Assert.Equal([path], Directory.GetFiles(directory.FullPath));
        Assert.Equal([100], clock.Waits);
    }

    [Fact]
    internal async Task WriteFileAtomicallyGivesUpOnATargetThatStaysHeldAndKeepsIt()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows refuses to rename over a file another program holds.");

        using var directory = new TemporaryDirectory();
        var path = directory.WriteText("target.txt", "previous");
        using var holder = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var clock = new InstantClock(static _ => { });

        _ = await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => new FileOperationsService(clock).WriteFileAtomicallyAsync(
                path,
                async (stream, token) => await stream.WriteAsync("replacement"u8.ToArray(), token),
                WriteDurability.Always,
                cancellationToken: BackupWorkspace.Token
            )
        );

        Assert.Equal([100, 200, 400, 800], clock.Waits);
        Assert.Equal("previous", await File.ReadAllTextAsync(path, BackupWorkspace.Token));
        Assert.Equal([path], Directory.GetFiles(directory.FullPath));
    }

    [Fact]
    internal async Task WriteFileAtomicallyCancelledWhileItWaitsForTheTargetNeverPublishes()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows refuses to rename over a file another program holds.");

        using var directory = new TemporaryDirectory();
        var path = directory.WriteText("target.txt", "previous");
        using var holder = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(BackupWorkspace.Token);
        var clock = new InstantClock(_ =>
        {
            holder.Dispose();
            cancellation.Cancel();
        });

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new FileOperationsService(clock).WriteFileAtomicallyAsync(
                path,
                async (stream, token) => await stream.WriteAsync("replacement"u8.ToArray(), token),
                WriteDurability.Always,
                cancellationToken: cancellation.Token
            )
        );

        Assert.Equal([100], clock.Waits);
        Assert.Equal("previous", await File.ReadAllTextAsync(path, BackupWorkspace.Token));
        Assert.Equal([path], Directory.GetFiles(directory.FullPath));
    }

    [Fact]
    internal async Task WriteFileAtomicallyIntoAMissingFolderIsReportedAsSuchBeforeAnythingIsWritten()
    {
        using var directory = new TemporaryDirectory();
        var started = false;

        _ = await Assert.ThrowsAsync<DirectoryNotFoundException>(
            () => this.service.WriteFileAtomicallyAsync(
                directory.Combine("missing", "target.txt"),
                (_, _) =>
                {
                    started = true;
                    return Task.CompletedTask;
                },
                WriteDurability.WhenReplacing,
                cancellationToken: BackupWorkspace.Token
            )
        );

        Assert.False(started);
        Assert.Empty(Directory.GetFileSystemEntries(directory.FullPath));
    }

    [Fact]
    internal async Task WriteFileAtomicallyRefusesAPathWithoutAParentFolder()
    {
        var root = Path.GetPathRoot(Path.GetTempPath())!;

        _ = await Assert.ThrowsAsync<InvalidOperationException>(
            () => this.service.WriteFileAtomicallyAsync(root, static (_, _) => Task.CompletedTask, WriteDurability.Always, cancellationToken: BackupWorkspace.Token)
        );
    }

    [Fact]
    internal async Task ReadAllBytesBoundedReadsAFileExactlyAtTheLimit()
    {
        using var directory = new TemporaryDirectory();
        var content = DeterministicData.RandomBytes(4_096, 163);
        var path = directory.WriteFile("exact.bin", content);
        var empty = directory.WriteFile("empty.bin", []);

        Assert.Equal(content, await this.service.ReadAllBytesBoundedAsync(path, content.Length, BackupWorkspace.Token));
        Assert.Empty(await this.service.ReadAllBytesBoundedAsync(empty, 0, BackupWorkspace.Token));
    }

    [Fact]
    internal async Task ReadAllBytesBoundedRefusesAFileOverTheLimitOrANegativeLimit()
    {
        using var directory = new TemporaryDirectory();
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
        using var directory = new TemporaryDirectory();
        var path = directory.WriteText("locked.txt", "1");
        File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);

        FileOperationsService.ClearReadOnlyFlag(path);
        FileOperationsService.ClearReadOnlyFlag(directory.Combine("missing.txt"));

        Assert.False(File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly));
    }

    [Fact]
    internal async Task TemporaryNamesOfAtomicWritesAreRecognizedAsLeftoversOfThisProgram()
    {
        using var directory = new TemporaryDirectory();
        var path = directory.Combine("target.txt");
        string? temporary = null;

        await this.service.WriteFileAtomicallyAsync(
            path,
            (stream, _) =>
            {
                temporary = Assert.Single(Directory.GetFiles(directory.FullPath));
                return Task.CompletedTask;
            },
            WriteDurability.Always,
            cancellationToken: BackupWorkspace.Token
        );

        Assert.True(BackupLayout.IsTemporaryFileName(Path.GetFileName(temporary!)));
    }

    /// <summary>
    /// A clock whose waits end at once, which records how many milliseconds each one was asked to last.
    /// </summary>
    /// <param name="onWait">Runs when a wait starts, given how many have started so far.</param>
    private sealed class InstantClock(Action<int> onWait) : TimeProvider
    {
        private readonly List<double> waits = [];

        public IReadOnlyList<double> Waits => this.waits;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            this.waits.Add(dueTime.TotalMilliseconds);
            onWait(this.waits.Count);
            return base.CreateTimer(callback, state, TimeSpan.Zero, period);
        }
    }
}
