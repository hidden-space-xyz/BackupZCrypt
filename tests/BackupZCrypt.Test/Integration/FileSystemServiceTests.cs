using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Infrastructure.FileSystem;
using BackupZCrypt.Test.Common;

namespace BackupZCrypt.Test.Integration;

/// <summary>
/// Integration tests exercising the file operations, directory scan, file lock, file metadata, and
/// system storage services against a real temporary directory and the drive that hosts it.
/// </summary>
public sealed class FileSystemServiceTests
{
    [Fact]
    internal async Task GetFilesAsync_ReturnsEveryFileIncludingNested()
    {
        using var dir = new TempDir();
        var service = new FileOperationsService();

        var root = dir.WriteText("root.txt", "1");
        var child = dir.WriteText(Path.Join("nested", "child.txt"), "2");
        var grandchild = dir.WriteText(Path.Join("nested", "deep", "grandchild.txt"), "3");

        var files = await service.GetFilesAsync(
            dir.Path,
            cancellationToken: TestContext.Current.CancellationToken
        );

        string[] expected = [root, child, grandchild];
        Assert.Equivalent(expected, files, strict: true);
    }

    [Fact]
    internal async Task GetFilesAsync_WithSearchPattern_ReturnsOnlyMatchingFiles()
    {
        using var dir = new TempDir();
        var service = new FileOperationsService();

        var rootText = dir.WriteText("a.txt", "1");
        var nestedText = dir.WriteText(Path.Join("sub", "c.txt"), "3");
        _ = dir.WriteText("b.log", "2");
        _ = dir.WriteText(Path.Join("sub", "d.log"), "4");

        var files = await service.GetFilesAsync(
            dir.Path,
            "*.txt",
            TestContext.Current.CancellationToken
        );

        string[] expected = [rootText, nestedText];
        Assert.Equivalent(expected, files, strict: true);
    }

    [Fact]
    internal async Task GetFilesAsync_DirectorySymbolicLink_IsNotTraversed()
    {
        using var dir = new TempDir();
        var service = new FileOperationsService();

        var source = dir.Combine("source");
        _ = Directory.CreateDirectory(source);
        var included = dir.WriteText(Path.Join("source", "root.txt"), "1");
        _ = dir.WriteText(Path.Join("outside", "secret.txt"), "2");

        try
        {
            _ = Directory.CreateSymbolicLink(Path.Join(source, "link"), dir.Combine("outside"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("This platform refuses directory symbolic links: " + ex.Message);
        }

        var files = await service.GetFilesAsync(
            source,
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.Multiple(
            () => Assert.Contains(included, files),
            () =>
                Assert.DoesNotContain(
                    files,
                    path => path.EndsWith("secret.txt", StringComparison.Ordinal)
                )
        );
    }

    [Fact]
    internal async Task GetFilesAsync_FileSymbolicLink_IsExcluded()
    {
        using var dir = new TempDir();
        var service = new FileOperationsService();

        var source = dir.Combine("source");
        _ = Directory.CreateDirectory(source);
        var included = dir.WriteText(Path.Join("source", "root.txt"), "1");
        var outside = dir.WriteText(Path.Join("outside", "secret.txt"), "2");
        var link = Path.Join(source, "linked-secret.txt");

        try
        {
            _ = File.CreateSymbolicLink(link, outside);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("This platform refuses file symbolic links: " + ex.Message);
        }

        var files = await service.GetFilesAsync(
            source,
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.Multiple(
            () => Assert.Contains(included, files),
            () => Assert.DoesNotContain(link, files)
        );
    }

    [Fact]
    internal async Task WriteFileAtomicallyAsync_WritesThroughASiblingTheBackupLayoutRecognizes()
    {
        using var dir = new TempDir();
        var service = new FileOperationsService();
        var target = Path.Join(dir.Path, "manifest.bzc");
        string[] namesWhileWriting = [];

        await service.WriteFileAtomicallyAsync(
            target,
            async (stream, token) =>
            {
                namesWhileWriting = [.. Directory.EnumerateFileSystemEntries(dir.Path).Select(Path.GetFileName).OfType<string>()];
                await stream.WriteAsync("content"u8.ToArray(), token);
            },
            TestContext.Current.CancellationToken
        );

        Assert.Multiple(
            () => Assert.True(BackupLayout.IsTemporaryFileName(Assert.Single(namesWhileWriting))),
            () => Assert.Equal(["manifest.bzc"], Directory.EnumerateFileSystemEntries(dir.Path).Select(Path.GetFileName)),
            () => Assert.Equal("content", File.ReadAllText(target))
        );
    }

    [Fact]
    internal async Task WriteFileAtomicallyAsync_WriterFails_PreservesTargetAndDeletesTemporaryFile()
    {
        using var dir = new TempDir();
        var service = new FileOperationsService();
        var target = dir.WriteText("settings.json", "known-good");

        var exception = await Assert.ThrowsAsync<IOException>(
            () =>
                service.WriteFileAtomicallyAsync(
                    target,
                    async (stream, token) =>
                    {
                        await stream.WriteAsync("partial"u8.ToArray(), token);
                        throw new IOException("injected writer failure");
                    },
                    TestContext.Current.CancellationToken
                )
        );

        Assert.Multiple(
            () => Assert.Equal("injected writer failure", exception.Message),
            () => Assert.Equal("known-good", File.ReadAllText(target)),
            () =>
                Assert.Empty(
                    Directory.GetFiles(dir.Path, "*.tmp", SearchOption.TopDirectoryOnly)
                )
        );
    }

    [Fact]
    internal async Task WriteFileAtomicallyAsync_PathWithoutAFolder_IsRefusedBeforeAnythingIsWritten()
    {
        var service = new FileOperationsService();
        var writerCalled = false;

        _ = await Assert.ThrowsAsync<InvalidOperationException>(
            () =>
                service.WriteFileAtomicallyAsync(
                    "no-folder.bin",
                    (_, _) =>
                    {
                        writerCalled = true;
                        return Task.CompletedTask;
                    },
                    TestContext.Current.CancellationToken
                )
        );

        Assert.False(writerCalled, "The writer ran for a path the temporary file has no folder to sit beside.");
    }

    [Fact]
    internal async Task ScanDirectoryAsync_File_ReportsTheSizeAndModificationTimeTheListingGives()
    {
        using var dir = new TempDir();
        var file = dir.WriteText("sized.txt", "twelve bytes");
        var written = new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, written);

        var scan = await new DirectoryScanService().ScanDirectoryAsync(dir.Path, TestContext.Current.CancellationToken);

        var listed = Assert.Single(scan.Files);
        Assert.Multiple(
            () => Assert.Equal(file, listed.FullPath),
            () => Assert.Equal(12, listed.Length),
            () => Assert.Equal(written, listed.LastWriteTimeUtc),
            () => Assert.Equal(DateTimeKind.Utc, listed.LastWriteTimeUtc.Kind)
        );
    }

    [Fact]
    internal async Task OpenRandomAccess_ReadsAtAnyOffsetAndLetsTheFileBeDeletedWhileOpen()
    {
        using var dir = new TempDir();
        var path = dir.WriteFile("pack.bzc", [10, 11, 12, 13, 14, 15, 16, 17]);
        var service = new FileOperationsService();
        var buffer = new byte[3];

        using (var file = service.OpenRandomAccess(path))
        {
            var read = await file.ReadAsync(4, buffer, TestContext.Current.CancellationToken);
            var pastTheEnd = await file.ReadAsync(8, buffer, TestContext.Current.CancellationToken);
            File.Delete(path);

            Assert.Multiple(
                () => Assert.Equal(8, file.Length),
                () => Assert.Equal(3, read),
                () => Assert.Equal([14, 15, 16], buffer),
                () => Assert.Equal(0, pastTheEnd)
            );
        }

        Assert.False(File.Exists(path));
    }

    [Fact]
    internal void OpenRandomAccess_MissingFile_Throws()
    {
        using var dir = new TempDir();

        _ = Assert.Throws<FileNotFoundException>(() => new FileOperationsService().OpenRandomAccess(dir.Combine("missing.bzc")));
    }

    [Fact]
    internal async Task ScanDirectoryAsync_Tree_ReportsFilesAndOnlyTheEmptyLeafFolders()
    {
        using var dir = new TempDir();
        var service = new DirectoryScanService();

        var top = dir.WriteText("top.txt", "x");
        var inner = dir.WriteText(Path.Join("sub", "inner.txt"), "y");
        var empty = dir.Combine("sub", "empty");
        _ = Directory.CreateDirectory(Path.Join(empty, "deeper"));

        var scan = await service.ScanDirectoryAsync(dir.Path, TestContext.Current.CancellationToken);

        Assert.Multiple(
            () => Assert.Equal([inner, top], scan.Files.Select(static file => file.FullPath).Order(StringComparer.Ordinal)),
            () => Assert.Equal([Path.Join(empty, "deeper")], scan.EmptyDirectories),
            () => Assert.Empty(scan.InaccessibleDirectories),
            () => Assert.Empty(scan.SkippedLinks)
        );
    }

    [Fact]
    internal async Task ScanDirectoryAsync_DirectorySymbolicLink_IsReportedAsSkippedInsteadOfFollowed()
    {
        using var dir = new TempDir();
        var service = new DirectoryScanService();
        var root = dir.Combine("root");
        var outside = dir.Combine("outside");
        _ = Directory.CreateDirectory(root);
        _ = dir.WriteText(Path.Join("outside", "secret.txt"), "s");
        _ = dir.WriteText(Path.Join("root", "kept.txt"), "k");
        var link = Path.Join(root, "linked");

        try
        {
            _ = Directory.CreateSymbolicLink(link, outside);
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            Assert.Skip("This platform refuses directory symbolic links: " + ex.Message);
        }

        var scan = await service.ScanDirectoryAsync(root, TestContext.Current.CancellationToken);

        Assert.Multiple(
            () => Assert.Equal([Path.Join(root, "kept.txt")], scan.Files.Select(static file => file.FullPath)),
            () => Assert.Equal([link], scan.SkippedLinks)
        );
    }

    [Fact]
    internal async Task ScanDirectoryAsync_FileSymbolicLink_IsReportedAsSkippedInsteadOfBackedUp()
    {
        using var dir = new TempDir();
        var service = new DirectoryScanService();
        var root = dir.Combine("root");
        _ = Directory.CreateDirectory(root);
        var outside = dir.WriteText(Path.Join("outside", "secret.txt"), "s");
        _ = dir.WriteText(Path.Join("root", "kept.txt"), "k");
        var link = Path.Join(root, "linked-secret.txt");

        try
        {
            _ = File.CreateSymbolicLink(link, outside);
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            Assert.Skip("This platform refuses file symbolic links: " + ex.Message);
        }

        var scan = await service.ScanDirectoryAsync(root, TestContext.Current.CancellationToken);

        Assert.Multiple(
            () => Assert.Equal([Path.Join(root, "kept.txt")], scan.Files.Select(static file => file.FullPath)),
            () => Assert.Equal([link], scan.SkippedLinks)
        );
    }

    [Fact]
    internal async Task OpenReadStream_FileHeldOpenForWritingByAnotherHandle_CanStillBeRead()
    {
        using var dir = new TempDir();
        var service = new FileOperationsService();
        var path = dir.WriteText("log.txt", "first line");

        await using var writer = new FileStream(
            path,
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.ReadWrite
        );

        await using var reader = service.OpenReadStream(path, 4096);
        using var text = new StreamReader(reader);

        Assert.Equal(
            "first line",
            await text.ReadToEndAsync(TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    internal void AcquireExclusiveLock_HeldByOneHandle_RefusesASecondAndIsDeletedOnRelease()
    {
        using var dir = new TempDir();
        var service = new FileLockService();
        var lockPath = dir.Combine("backup.lock");

        using (service.AcquireExclusiveLock(lockPath))
        {
            Assert.Multiple(
                () => Assert.True(service.IsLockHeld(lockPath)),
                () => Assert.Throws<IOException>(() => service.AcquireExclusiveLock(lockPath))
            );
        }

        Assert.Multiple(
            () => Assert.False(service.IsLockHeld(lockPath)),
            () => Assert.False(File.Exists(lockPath))
        );
    }

    [Fact]
    internal void AcquireExclusiveLock_LockFileIsASymbolicLink_IsRefusedAndTheLinkedFileSurvives()
    {
        using var dir = new TempDir();
        var service = new FileLockService();
        var linked = dir.WriteText(Path.Join("outside", "ledger.txt"), "irreplaceable");
        var lockPath = dir.Combine("backup.lock");

        try
        {
            _ = File.CreateSymbolicLink(lockPath, linked);
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            Assert.Skip("This platform refuses file symbolic links: " + ex.Message);
        }

        _ = Assert.Throws<InvalidDataException>(() => service.AcquireExclusiveLock(lockPath));

        Assert.Multiple(
            () => Assert.Equal("irreplaceable", File.ReadAllText(linked)),
            () => Assert.NotNull(new FileInfo(lockPath).LinkTarget)
        );
    }

    [Fact]
    internal void AcquireExclusiveLock_LockFileIsADanglingSymbolicLink_IsRefusedAndCreatesNothing()
    {
        using var dir = new TempDir();
        var service = new FileLockService();
        var missing = dir.Combine("outside.txt");
        var lockPath = dir.Combine("backup.lock");

        try
        {
            _ = File.CreateSymbolicLink(lockPath, missing);
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            Assert.Skip("This platform refuses file symbolic links: " + ex.Message);
        }

        _ = Assert.Throws<InvalidDataException>(() => service.AcquireExclusiveLock(lockPath));

        Assert.False(File.Exists(missing), "The lock was created through the link.");
    }

    [Fact]
    internal void IsLockHeld_LockFileIsASymbolicLinkToAFileHeldOpen_IsNotAHeldLock()
    {
        using var dir = new TempDir();
        var service = new FileLockService();
        var linked = dir.WriteText(Path.Join("outside", "ledger.txt"), "irreplaceable");
        var lockPath = dir.Combine("backup.lock");

        try
        {
            _ = File.CreateSymbolicLink(lockPath, linked);
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            Assert.Skip("This platform refuses file symbolic links: " + ex.Message);
        }

        using (new FileStream(linked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.False(service.IsLockHeld(lockPath));
        }
    }

    [Fact]
    internal void ApplyFileMetadata_RecordedMetadata_RoundTripsThroughGetFileMetadata()
    {
        using var dir = new TempDir();
        var service = new FileMetadataService();
        var path = dir.WriteText("dated.txt", "content");
        var recorded = new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);

        service.ApplyFileMetadata(path, recorded, isReadOnly: true, isHidden: true, unixMode: null);

        try
        {
            var metadata = service.GetFileMetadata(path);

            Assert.Multiple(
                () => Assert.Equal(recorded, metadata.LastWriteTimeUtc),
                () => Assert.True(metadata.IsReadOnly),
                () => Assert.Equal(OperatingSystem.IsWindows(), metadata.IsHidden)
            );
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
    }

    [Fact]
    internal void ApplyFileMetadata_ClearsRecordedFlagsAndLeavesUnrecordedOnesAlone()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Hidden and read-only are file attributes only on Windows; Unix keeps them in the permission bits.");

        using var dir = new TempDir();
        var service = new FileMetadataService();
        var path = dir.WriteText("flags.txt", "content");
        var before = File.GetLastWriteTimeUtc(path);

        try
        {
            service.ApplyFileMetadata(path, null, isReadOnly: true, isHidden: true, unixMode: null);
            service.ApplyFileMetadata(path, null, isReadOnly: false, isHidden: false, unixMode: null);
            service.ApplyFileMetadata(path, null, isReadOnly: null, isHidden: null, unixMode: null);
            var metadata = service.GetFileMetadata(path);

            Assert.Multiple(
                () => Assert.False(metadata.IsReadOnly),
                () => Assert.False(metadata.IsHidden),
                () => Assert.Equal(before, metadata.LastWriteTimeUtc)
            );
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
    }

    [Fact]
    internal void ApplyRecordedFlags_ReadOnlyRecorded_IsSetReappliedUnchangedAndCleared()
    {
        using var dir = new TempDir();
        var path = dir.WriteText("flags.txt", "content");

        try
        {
            FileMetadataService.ApplyRecordedFlags(path, isReadOnly: true, isHidden: null);
            var afterSet = File.GetAttributes(path);
            FileMetadataService.ApplyRecordedFlags(path, isReadOnly: true, isHidden: null);
            var afterReapply = File.GetAttributes(path);
            FileMetadataService.ApplyRecordedFlags(path, isReadOnly: false, isHidden: null);
            var afterClear = File.GetAttributes(path);

            Assert.Multiple(
                () => Assert.True(afterSet.HasFlag(FileAttributes.ReadOnly)),
                () => Assert.Equal(afterSet, afterReapply),
                () => Assert.False(afterClear.HasFlag(FileAttributes.ReadOnly))
            );
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
    }

    [Fact]
    internal void ClearReadOnlyFlag_ClearsOnlyAReadOnlyFileAndIgnoresAMissingOne()
    {
        using var dir = new TempDir();
        var readOnly = dir.WriteText("locked.txt", "locked");
        var writable = dir.WriteText("open.txt", "open");
        var missing = dir.Combine("missing.txt");
        File.SetAttributes(readOnly, FileAttributes.ReadOnly);

        try
        {
            FileOperationsService.ClearReadOnlyFlag(readOnly);
            FileOperationsService.ClearReadOnlyFlag(writable);
            FileOperationsService.ClearReadOnlyFlag(missing);

            Assert.Multiple(
                () => Assert.False(File.GetAttributes(readOnly).HasFlag(FileAttributes.ReadOnly)),
                () => Assert.False(File.GetAttributes(writable).HasFlag(FileAttributes.ReadOnly)),
                () => Assert.False(File.Exists(missing))
            );
        }
        finally
        {
            File.SetAttributes(readOnly, FileAttributes.Normal);
        }
    }

    [Fact]
    internal async Task WriteFileAtomicallyAsync_ExistingReadOnlyTarget_IsReplaced()
    {
        using var dir = new TempDir();
        var service = new FileOperationsService();
        var path = dir.WriteText("restored.txt", "old");
        File.SetAttributes(path, FileAttributes.ReadOnly);

        await service.WriteFileAtomicallyAsync(
            path,
            (stream, token) => stream.WriteAsync("new"u8.ToArray(), token).AsTask(),
            TestContext.Current.CancellationToken
        );

        Assert.Equal(
            "new",
            await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    internal void SystemStorage_UnmountedRoot_IsNotReadyAndReportsNegativeSpace()
    {
        var service = new SystemStorageService();
        var unmountedRoot = FindUnmountedRoot();

        if (unmountedRoot is null)
        {
            Assert.Skip("Every drive letter is assigned, so no unmounted root is available.");
        }
        else
        {
            Assert.Multiple(
                () => Assert.False(service.IsDriveReady(unmountedRoot), $"'{unmountedRoot}' reported ready."),
                () => Assert.Equal(-1L, service.GetAvailableFreeSpace(unmountedRoot)),
                () => Assert.Null(service.GetDriveFormat(unmountedRoot))
            );
        }
    }

    /// <summary>
    /// Builds an absolute root that cannot resolve to a mounted volume: the highest unassigned drive
    /// letter on Windows, or a uniquely named absolute directory that cannot exist elsewhere.
    /// </summary>
    /// <remarks>
    /// A bare <c>Z:\</c> literal is meaningless off Windows — Unix accepts a backslash in a file name, so
    /// it resolves against the working directory and the test asserts nothing about unmounted volumes.
    /// Both branches here return an absolute path, so the outcome never depends on the working directory.
    /// </remarks>
    /// <returns>The unmounted root, or <see langword="null"/> when Windows has no free drive letter.</returns>
    private static string? FindUnmountedRoot()
    {
        if (!OperatingSystem.IsWindows())
        {
            return Path.Join(
                Path.GetPathRoot(Path.GetTempPath()) ?? Path.DirectorySeparatorChar.ToString(),
                "bzc-unmounted-" + Guid.NewGuid().ToString("N")
            );
        }

        var assigned = DriveInfo
            .GetDrives()
            .Select(drive => char.ToUpperInvariant(drive.Name[0]))
            .ToHashSet();

        for (var letter = 'Z'; letter >= 'D'; letter--)
        {
            if (!assigned.Contains(letter))
            {
                return $"{letter}:{Path.DirectorySeparatorChar}";
            }
        }

        return null;
    }
}
