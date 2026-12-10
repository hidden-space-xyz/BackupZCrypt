using BackupZCrypt.Application.Engine;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.TestUtilities.Fakes;
using BackupZCrypt.UnitTests.Application.Support;

using NSubstitute;

namespace BackupZCrypt.UnitTests.Application.Engine;

/// <summary>
/// Tests for <see cref="PackFileCache"/>.
/// </summary>
public sealed class PackFileCacheTests
{
    private const string First = "00000000000000000000000000000001";

    private const string Second = "00000000000000000000000000000002";

    private const string Third = "00000000000000000000000000000003";

    private static readonly string Chunks = TestPaths.Combine("backup", "chunks");

    [Fact]
    internal void APackIsOpenedOnceAndMeasuredWhenOpened()
    {
        var fileSystem = WithPacks(First);
        using var cache = new PackFileCache(fileSystem, Chunks, 4);

        using (var lease = cache.Acquire(First))
        {
            Assert.Equal(10, lease.Length);
        }

        using (var again = cache.Acquire(First))
        {
            Assert.Same(fileSystem.RandomAccessFiles[0], again.File);
        }

        Assert.Equal(1, fileSystem.CountOf(FileOperation.OpenRandomAccess));
        Assert.Equal(1, cache.OpenCount);
    }

    [Fact]
    internal void APackSetAsideByVerificationIsReadFromItsNewName()
    {
        var fileSystem = new InMemoryFileSystem();
        var quarantined = fileSystem.AddFile(
            BackupLayout.PackFilePath(Chunks, First) + BackupConstants.QuarantineExtension,
            new byte[7]
        );
        using var cache = new PackFileCache(fileSystem, Chunks, 4);

        using var lease = cache.Acquire(First);

        Assert.Equal(7, lease.Length);
        Assert.Equal(1, fileSystem.CountOf(FileOperation.OpenRandomAccess, quarantined));
    }

    [Fact]
    internal void APackUnderItsOwnNameIsPreferredOverASetAsideCopy()
    {
        var fileSystem = WithPacks(First);
        _ = fileSystem.AddFile(BackupLayout.PackFilePath(Chunks, First) + BackupConstants.QuarantineExtension, new byte[7]);
        using var cache = new PackFileCache(fileSystem, Chunks, 4);

        using var lease = cache.Acquire(First);

        Assert.Equal(10, lease.Length);
    }

    [Fact]
    internal void AMissingPackIsReportedAndNotRemembered()
    {
        var fileSystem = new InMemoryFileSystem();
        using var cache = new PackFileCache(fileSystem, Chunks, 4);

        _ = Assert.Throws<MissingChunkException>(() => cache.Acquire(First));
        Assert.Equal(0, cache.OpenCount);

        _ = fileSystem.AddFile(BackupLayout.PackFilePath(Chunks, First), new byte[3]);

        using var lease = cache.Acquire(First);
        Assert.Equal(3, lease.Length);
    }

    [Fact]
    internal void IdlePacksBeyondTheCapacityAreClosedLeastRecentlyUsedFirst()
    {
        var fileSystem = WithPacks(First, Second, Third);
        using var cache = new PackFileCache(fileSystem, Chunks, 2);

        cache.Acquire(First).Dispose();
        cache.Acquire(Second).Dispose();
        cache.Acquire(First).Dispose();
        cache.Acquire(Third).Dispose();

        var files = fileSystem.RandomAccessFiles;
        Assert.Equal(3, files.Count);
        Assert.False(files[0].IsDisposed);
        Assert.True(files[1].IsDisposed);
        Assert.False(files[2].IsDisposed);
        Assert.Equal(2, cache.OpenCount);
    }

    [Fact]
    internal void APackInUseIsNeverClosedToMakeRoom()
    {
        var fileSystem = WithPacks(First, Second, Third);
        using var cache = new PackFileCache(fileSystem, Chunks, 0);

        using var held = cache.Acquire(First);
        cache.Acquire(Second).Dispose();
        cache.Acquire(Third).Dispose();

        Assert.False(fileSystem.RandomAccessFiles[0].IsDisposed);
        Assert.True(fileSystem.RandomAccessFiles[1].IsDisposed);
        Assert.True(fileSystem.RandomAccessFiles[2].IsDisposed);
        Assert.Equal(1, cache.OpenCount);
    }

    [Fact]
    internal void GivingALeaseBackTwiceCountsOnce()
    {
        var fileSystem = WithPacks(First);
        using var cache = new PackFileCache(fileSystem, Chunks, 0);
        var first = cache.Acquire(First);
        var second = cache.Acquire(First);

        first.Dispose();
        first.Dispose();

        Assert.False(fileSystem.RandomAccessFiles[0].IsDisposed);

        second.Dispose();

        Assert.True(fileSystem.RandomAccessFiles[0].IsDisposed);
    }

    [Fact]
    internal void DisposingClosesIdlePacksAtOnceAndPacksInUseWhenTheirReadEnds()
    {
        var fileSystem = WithPacks(First, Second);
        var cache = new PackFileCache(fileSystem, Chunks, 4);
        cache.Acquire(First).Dispose();
        var inUse = cache.Acquire(Second);

        cache.Dispose();

        Assert.True(fileSystem.RandomAccessFiles[0].IsDisposed);
        Assert.False(fileSystem.RandomAccessFiles[1].IsDisposed);

        inUse.Dispose();

        Assert.True(fileSystem.RandomAccessFiles[1].IsDisposed);
        Assert.Equal(0, cache.OpenCount);
        _ = Assert.Throws<ObjectDisposedException>(() => cache.Acquire(First));
    }

    [Fact]
    internal async Task TwoReadsOpeningThePackAtOnceShareOneHandleAndCloseTheOther()
    {
        var opened = new List<MemoryRandomAccessFile>();
        using var bothOpening = new Barrier(2);
        var fileOperations = Substitute.For<IFileOperationsService>();
        _ = fileOperations.FileExists(Arg.Any<string>()).Returns(true);
        _ = fileOperations.OpenRandomAccess(Arg.Any<string>()).Returns(_ =>
        {
            var file = new MemoryRandomAccessFile(new byte[4]);

            lock (opened)
            {
                opened.Add(file);
            }

            bothOpening.SignalAndWait(TestContext.Current.CancellationToken);
            return file;
        });
        using var cache = new PackFileCache(fileOperations, Chunks, 4);

        var leases = await Task.WhenAll(
            Task.Run(() => cache.Acquire(First), TestContext.Current.CancellationToken),
            Task.Run(() => cache.Acquire(First), TestContext.Current.CancellationToken)
        );

        Assert.Same(leases[0].File, leases[1].File);
        Assert.Equal(2, opened.Count);
        Assert.Single(opened, static file => file.IsDisposed);
        Assert.Equal(1, cache.OpenCount);
        leases[0].Dispose();
        leases[1].Dispose();
    }

    [Fact]
    internal async Task APackOpenedWhileTheCacheIsDisposedIsClosedAndRefused()
    {
        var file = new MemoryRandomAccessFile(new byte[4]);
        var opening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        var fileOperations = Substitute.For<IFileOperationsService>();
        _ = fileOperations.FileExists(Arg.Any<string>()).Returns(true);
        _ = fileOperations.OpenRandomAccess(Arg.Any<string>()).Returns(_ =>
        {
            opening.SetResult();
            resume.Wait(TestContext.Current.CancellationToken);
            return file;
        });
        var cache = new PackFileCache(fileOperations, Chunks, 4);

        var acquiring = Task.Run(() => cache.Acquire(First), TestContext.Current.CancellationToken);
        await opening.Task;
        cache.Dispose();
        resume.Set();

        _ = await Assert.ThrowsAsync<ObjectDisposedException>(() => acquiring);
        Assert.True(file.IsDisposed);
    }

    private static InMemoryFileSystem WithPacks(params string[] names)
    {
        var fileSystem = new InMemoryFileSystem();

        foreach (var name in names)
        {
            _ = fileSystem.AddFile(BackupLayout.PackFilePath(Chunks, name), new byte[10]);
        }

        return fileSystem;
    }
}
