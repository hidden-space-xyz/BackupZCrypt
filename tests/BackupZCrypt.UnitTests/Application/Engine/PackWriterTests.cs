using BackupZCrypt.Application.Engine;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.UnitTests.Application.Support;

namespace BackupZCrypt.UnitTests.Application.Engine;

/// <summary>
/// Tests for <see cref="PackWriter"/>.
/// </summary>
public sealed class PackWriterTests
{
    private static readonly string Chunks = TestPaths.Combine("backup", "chunks");

    [Fact]
    internal async Task ChunksAreAppendedBackToBackAndThePackIsPaddedWhenCompleted()
    {
        var fileSystem = NewFileSystem();
        using var writer = new PackWriter(fileSystem, Chunks);
        var first = DeterministicData.RandomBytes(100, 1);
        var second = DeterministicData.RandomBytes(250, 2);

        var (firstPack, firstOffset) = await writer.AppendAsync(first, TestContext.Current.CancellationToken);
        var (secondPack, secondOffset) = await writer.AppendAsync(second, TestContext.Current.CancellationToken);
        await writer.CompleteAsync(TestContext.Current.CancellationToken);

        Assert.True(BackupLayout.IsPackName(firstPack));
        Assert.Equal(firstPack, secondPack);
        Assert.Equal(0, firstOffset);
        Assert.Equal(100, secondOffset);

        var packPath = BackupLayout.PackFilePath(Chunks, firstPack);
        var content = fileSystem.ReadFile(packPath);
        Assert.Equal(LengthPadding.GetPaddedLength(350), content.Length);
        Assert.Equal(first, content[..100]);
        Assert.Equal(second, content[100..350]);
        Assert.Equal([packPath], writer.WrittenPacks);
    }

    [Fact]
    internal async Task AChunkThatWouldOverfillThePackStartsANewOne()
    {
        var fileSystem = NewFileSystem();
        using var writer = new PackWriter(fileSystem, Chunks);
        var large = new byte[BackupConstants.MaximumPackSize - 10];
        var small = DeterministicData.RandomBytes(11, 3);

        var (firstPack, _) = await writer.AppendAsync(large, TestContext.Current.CancellationToken);
        var (secondPack, secondOffset) = await writer.AppendAsync(small, TestContext.Current.CancellationToken);
        await writer.CompleteAsync(TestContext.Current.CancellationToken);

        Assert.NotEqual(firstPack, secondPack);
        Assert.Equal(0, secondOffset);
        Assert.Equal(
            [BackupLayout.PackFilePath(Chunks, firstPack), BackupLayout.PackFilePath(Chunks, secondPack)],
            writer.WrittenPacks
        );
        Assert.Equal(small, fileSystem.ReadFile(BackupLayout.PackFilePath(Chunks, secondPack))[..11]);
    }

    [Fact]
    internal async Task AChunkThatExactlyFillsThePackStaysInIt()
    {
        var fileSystem = NewFileSystem();
        using var writer = new PackWriter(fileSystem, Chunks);

        var (firstPack, _) = await writer.AppendAsync(new byte[BackupConstants.MaximumPackSize - 10], TestContext.Current.CancellationToken);
        var (secondPack, offset) = await writer.AppendAsync(new byte[10], TestContext.Current.CancellationToken);
        await writer.CompleteAsync(TestContext.Current.CancellationToken);

        Assert.Equal(firstPack, secondPack);
        Assert.Equal(BackupConstants.MaximumPackSize - 10, offset);
        Assert.Equal(BackupConstants.MaximumPackSize, fileSystem.ReadFile(Assert.Single(writer.WrittenPacks)).Length);
    }

    [Fact]
    internal async Task AChunkLargerThanAPackIsRejectedBeforeAnythingIsWritten()
    {
        var fileSystem = NewFileSystem();
        using var writer = new PackWriter(fileSystem, Chunks);

        _ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => writer.AppendAsync(new byte[BackupConstants.MaximumPackSize + 1], TestContext.Current.CancellationToken)
        );
        await writer.CompleteAsync(TestContext.Current.CancellationToken);

        Assert.Empty(writer.WrittenPacks);
    }

    [Fact]
    internal async Task CompletingWithNothingAppendedWritesNothing()
    {
        var fileSystem = NewFileSystem();
        using var writer = new PackWriter(fileSystem, Chunks);

        await writer.CompleteAsync(TestContext.Current.CancellationToken);

        Assert.Empty(writer.WrittenPacks);
        Assert.Equal(0, fileSystem.CountOf(FileOperation.Write));
    }

    [Fact]
    internal async Task ChunksAppendedAfterCompletionGoToANewPack()
    {
        var fileSystem = NewFileSystem();
        using var writer = new PackWriter(fileSystem, Chunks);

        var (firstPack, _) = await writer.AppendAsync(new byte[5], TestContext.Current.CancellationToken);
        await writer.CompleteAsync(TestContext.Current.CancellationToken);
        var (secondPack, offset) = await writer.AppendAsync(new byte[5], TestContext.Current.CancellationToken);
        await writer.CompleteAsync(TestContext.Current.CancellationToken);

        Assert.NotEqual(firstPack, secondPack);
        Assert.Equal(0, offset);
        Assert.Equal(2, writer.WrittenPacks.Count);
        Assert.Equal(2, fileSystem.CountOf(FileOperation.Write));
    }

    [Fact]
    internal async Task AFailedPackWriteIsFatalForEveryLaterCall()
    {
        var fileSystem = NewFileSystem();
        var failure = new IOException("disk full");
        fileSystem.Fault = (operation, _) => operation is FileOperation.Write ? failure : null;
        using var writer = new PackWriter(fileSystem, Chunks);
        _ = await writer.AppendAsync(new byte[BackupConstants.MaximumPackSize], TestContext.Current.CancellationToken);
        _ = await writer.AppendAsync(new byte[1], TestContext.Current.CancellationToken);

        var onAppend = await Assert.ThrowsAsync<InvalidOperationException>(
            () => writer.AppendAsync(new byte[BackupConstants.MaximumPackSize], TestContext.Current.CancellationToken)
        );
        var onComplete = await Assert.ThrowsAsync<InvalidOperationException>(
            () => writer.CompleteAsync(TestContext.Current.CancellationToken)
        );

        Assert.Same(failure, onAppend.InnerException);
        Assert.Same(failure, onComplete.InnerException);
        Assert.Equal("disk full", onAppend.Message);
    }

    [Fact]
    internal async Task SettlingWaitsForTheWriteInFlightAndIgnoresItsFailure()
    {
        var fileSystem = NewFileSystem();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fileSystem.BeforePublish = async _ =>
        {
            started.SetResult();
            await release.Task;
            throw new IOException("late failure");
        };
        using var writer = new PackWriter(fileSystem, Chunks);
        _ = await writer.AppendAsync(new byte[BackupConstants.MaximumPackSize], TestContext.Current.CancellationToken);
        _ = await writer.AppendAsync(new byte[1], TestContext.Current.CancellationToken);
        await started.Task;

        var settling = writer.SettleAsync();

        Assert.False(settling.IsCompleted);

        release.SetResult();
        await settling;

        Assert.Single(writer.WrittenPacks);
    }

    [Fact]
    internal async Task APackWaitsForThePreviousOneToBeOnDiskBeforeItIsWritten()
    {
        var fileSystem = NewFileSystem();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = 0;
        fileSystem.BeforePublish = async _ =>
        {
            if (Interlocked.Increment(ref writes) is 1)
            {
                firstStarted.SetResult();
                await release.Task;
            }
        };
        using var writer = new PackWriter(fileSystem, Chunks);
        _ = await writer.AppendAsync(new byte[BackupConstants.MaximumPackSize], TestContext.Current.CancellationToken);
        _ = await writer.AppendAsync(new byte[BackupConstants.MaximumPackSize], TestContext.Current.CancellationToken);
        await firstStarted.Task;

        var third = writer.AppendAsync(new byte[1], TestContext.Current.CancellationToken);

        Assert.False(third.IsCompleted);
        Assert.Equal(1, Volatile.Read(ref writes));

        release.SetResult();
        var (_, offset) = await third;
        await writer.CompleteAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, offset);
        Assert.Equal(3, writer.WrittenPacks.Count);
        Assert.All(writer.WrittenPacks, path => Assert.True(fileSystem.FileExists(path)));
    }

    [Fact]
    internal async Task ACancelledAppendAppendsNothing()
    {
        var fileSystem = NewFileSystem();
        using var writer = new PackWriter(fileSystem, Chunks);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => writer.AppendAsync(new byte[5], cancellation.Token));
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => writer.CompleteAsync(cancellation.Token));
        await writer.CompleteAsync(TestContext.Current.CancellationToken);

        Assert.Empty(writer.WrittenPacks);
    }

    private static InMemoryFileSystem NewFileSystem()
    {
        var fileSystem = new InMemoryFileSystem();
        _ = fileSystem.AddDirectory(Chunks);
        return fileSystem;
    }
}
