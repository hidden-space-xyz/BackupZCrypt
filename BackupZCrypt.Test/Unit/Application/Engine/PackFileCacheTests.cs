using BackupZCrypt.Application.Engine;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Test.Common;

using NSubstitute;

namespace BackupZCrypt.Test.Unit.Application.Engine;

/// <summary>
/// Unit tests for <see cref="PackFileCache"/>: a pack is opened once while reads share it, idle packs
/// beyond the capacity are closed least recently used first, a pack in use is never closed under a
/// read, and nothing is left open once the cache and its leases are disposed of.
/// </summary>
public sealed class PackFileCacheTests
{
    /// <summary>
    /// The chunks directory the substituted file system serves packs from.
    /// </summary>
    private static readonly string ChunksDir = Path.Join(Path.GetTempPath(), "bzc-pack-cache-tests");

    [Fact]
    internal void Acquire_SamePackTwice_OpensItOnceAndSharesIt()
    {
        var (fileOperations, files) = Serving("a");
        using PackFileCache cache = new(fileOperations, ChunksDir, 4);

        using var first = cache.Acquire(Name("a"));
        using var second = cache.Acquire(Name("a"));

        Assert.Multiple(
            () => Assert.Same(first.File, second.File),
            () => Assert.Equal(7, first.Length),
            () => _ = fileOperations.Received(1).OpenRandomAccess(Arg.Any<string>()),
            () => Assert.Single(files)
        );
    }

    [Fact]
    internal void Release_IdlePacksBeyondTheCapacity_ClosesTheLeastRecentlyUsed()
    {
        var (fileOperations, files) = Serving("a", "b", "c");
        using PackFileCache cache = new(fileOperations, ChunksDir, 2);

        cache.Acquire(Name("a")).Dispose();
        cache.Acquire(Name("b")).Dispose();
        cache.Acquire(Name("a")).Dispose();
        cache.Acquire(Name("c")).Dispose();

        Assert.Multiple(
            () => Assert.False(files[Name("a")].IsDisposed),
            () => Assert.True(files[Name("b")].IsDisposed),
            () => Assert.False(files[Name("c")].IsDisposed),
            () => Assert.Equal(2, cache.OpenCount)
        );
    }

    [Fact]
    internal void Release_PackStillInUse_IsNeverClosed()
    {
        var (fileOperations, files) = Serving("a", "b");
        using PackFileCache cache = new(fileOperations, ChunksDir, 0);

        using var held = cache.Acquire(Name("a"));
        cache.Acquire(Name("b")).Dispose();

        Assert.Multiple(
            () => Assert.False(files[Name("a")].IsDisposed),
            () => Assert.True(files[Name("b")].IsDisposed)
        );
    }

    [Fact]
    internal void Dispose_ClosesIdlePacksAtOnceAndPacksInUseOnceReleased()
    {
        var (fileOperations, files) = Serving("a", "b");
        PackFileCache cache = new(fileOperations, ChunksDir, 4);
        cache.Acquire(Name("a")).Dispose();
        var held = cache.Acquire(Name("b"));

        cache.Dispose();
        var heldOpenAfterDispose = !files[Name("b")].IsDisposed;
        held.Dispose();
        held.Dispose();

        Assert.Multiple(
            () => Assert.True(files[Name("a")].IsDisposed),
            () => Assert.True(heldOpenAfterDispose),
            () => Assert.True(files[Name("b")].IsDisposed),
            () => Assert.Equal(0, cache.OpenCount),
            () => Assert.Throws<ObjectDisposedException>(() => cache.Acquire(Name("a")))
        );
    }

    [Fact]
    internal void Acquire_PackSetAside_OpensTheSetAsideFile()
    {
        var fileOperations = Substitute.For<IFileOperationsService>();
        var setAside = BackupLayout.PackFilePath(ChunksDir, Name("a")) + BackupConstants.QuarantineExtension;
        _ = fileOperations.FileExists(setAside).Returns(true);
        _ = fileOperations.OpenRandomAccess(setAside).Returns(new MemoryRandomAccessFile(new byte[3]));
        using PackFileCache cache = new(fileOperations, ChunksDir, 4);

        using var lease = cache.Acquire(Name("a"));

        Assert.Equal(3, lease.Length);
    }

    [Fact]
    internal void Acquire_MissingPack_IsReportedAndNotRemembered()
    {
        var fileOperations = Substitute.For<IFileOperationsService>();
        using PackFileCache cache = new(fileOperations, ChunksDir, 4);

        _ = Assert.Throws<MissingChunkException>(() => cache.Acquire(Name("a")));
        _ = Assert.Throws<MissingChunkException>(() => cache.Acquire(Name("a")));

        Assert.Multiple(
            () => _ = fileOperations.Received(2).FileExists(BackupLayout.PackFilePath(ChunksDir, Name("a"))),
            () => Assert.Equal(0, cache.OpenCount)
        );
    }

    [Fact]
    internal async Task Acquire_TwoReadersOpeningOnePackAtOnce_KeepOneHandleAndCloseTheOther()
    {
        using Barrier bothOpening = new(2);
        List<MemoryRandomAccessFile> opened = [];
        var fileOperations = Substitute.For<IFileOperationsService>();
        _ = fileOperations.FileExists(Arg.Any<string>()).Returns(true);
        _ = fileOperations.OpenRandomAccess(Arg.Any<string>()).Returns(call =>
        {
            MemoryRandomAccessFile file = new(new byte[5]);
            lock (opened)
            {
                opened.Add(file);
            }

            _ = bothOpening.SignalAndWait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            return file;
        });
        using PackFileCache cache = new(fileOperations, ChunksDir, 4);

        var leases = await Task.WhenAll(
            Task.Run(() => cache.Acquire(Name("a")), TestContext.Current.CancellationToken),
            Task.Run(() => cache.Acquire(Name("a")), TestContext.Current.CancellationToken)
        );

        Assert.Multiple(
            () => Assert.Same(leases[0].File, leases[1].File),
            () => Assert.Equal(2, opened.Count),
            () => Assert.Single(opened, static file => file.IsDisposed),
            () => Assert.Equal(1, cache.OpenCount)
        );

        foreach (var lease in leases)
        {
            lease.Dispose();
        }
    }

    [Fact]
    internal async Task Acquire_CacheDisposedWhileThePackOpens_ClosesTheNewHandleAndRefuses()
    {
        using ManualResetEventSlim opening = new();
        using ManualResetEventSlim proceed = new();
        MemoryRandomAccessFile file = new(new byte[5]);
        var fileOperations = Substitute.For<IFileOperationsService>();
        _ = fileOperations.FileExists(Arg.Any<string>()).Returns(true);
        _ = fileOperations.OpenRandomAccess(Arg.Any<string>()).Returns(_ =>
        {
            opening.Set();
            proceed.Wait(TestContext.Current.CancellationToken);
            return file;
        });
        PackFileCache cache = new(fileOperations, ChunksDir, 4);

        var acquiring = Task.Run(() => cache.Acquire(Name("a")), TestContext.Current.CancellationToken);
        opening.Wait(TestContext.Current.CancellationToken);
        cache.Dispose();
        proceed.Set();

        _ = await Assert.ThrowsAsync<ObjectDisposedException>(() => acquiring);
        Assert.True(file.IsDisposed);
    }

    /// <summary>
    /// Builds a pack name from a short label.
    /// </summary>
    /// <param name="label">One lowercase hexadecimal digit repeated to fill the name.</param>
    /// <returns>The pack name.</returns>
    private static string Name(string label)
    {
        return new string(label[0], 32);
    }

    /// <summary>
    /// Creates a file system that serves a seven-byte pack under each of the given labels, recording
    /// the file it opens for each.
    /// </summary>
    /// <param name="labels">The labels of the packs it serves.</param>
    /// <returns>The substituted file system and the files it opened, by pack name.</returns>
    private static (IFileOperationsService FileOperations, Dictionary<string, MemoryRandomAccessFile> Files) Serving(
        params string[] labels
    )
    {
        var fileOperations = Substitute.For<IFileOperationsService>();
        Dictionary<string, MemoryRandomAccessFile> files = [];

        foreach (var label in labels)
        {
            var name = Name(label);
            var path = BackupLayout.PackFilePath(ChunksDir, name);
            _ = fileOperations.FileExists(path).Returns(true);
            _ = fileOperations.OpenRandomAccess(path).Returns(_ =>
            {
                MemoryRandomAccessFile file = new(new byte[7]);
                files[name] = file;
                return file;
            });
        }

        return (fileOperations, files);
    }
}
