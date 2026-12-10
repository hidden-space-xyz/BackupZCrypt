using BackupZCrypt.Application.Engine;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Infrastructure.FileSystem;
using BackupZCrypt.Test.Common;

using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace BackupZCrypt.Test.Unit.Application.Engine;

/// <summary>
/// Unit tests for <see cref="PackWriter"/>, which gathers a run's stored chunks into padded pack
/// files: where each chunk lands, when a pack is closed and how it is padded, that a pack is flushed
/// without holding up the chunks that follow, and that a pack that could not be written fails the
/// whole run rather than whichever file came next.
/// </summary>
public sealed class PackWriterTests
{
    /// <summary>
    /// The chunks directory the packs are named under when only the substituted file system sees it.
    /// </summary>
    private static readonly string ChunksDir = Path.Join(Path.GetTempPath(), "bzc-pack-writer-tests");

    [Fact]
    internal async Task Append_ChunksThatFit_ShareOnePackAtConsecutiveOffsetsWithoutWritingIt()
    {
        var fileOperations = Substitute.For<IFileOperationsService>();
        using PackWriter sut = new(fileOperations, ChunksDir);

        var first = await sut.AppendAsync(new byte[100], CancellationToken.None);
        var second = await sut.AppendAsync(new byte[50], CancellationToken.None);

        Assert.Multiple(
            () => Assert.True(BackupLayout.IsPackName(first.Pack)),
            () => Assert.Equal((first.Pack, 0), first),
            () => Assert.Equal((first.Pack, 100), second),
            () => Assert.Empty(sut.WrittenPacks),
            () => _ = fileOperations.DidNotReceiveWithAnyArgs().WriteFileAtomicallyAsync(default!, default!, TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    internal async Task Append_ChunkThatWouldOverflowThePack_ClosesItAndStartsAnother()
    {
        using TempDir backup = new();
        using PackWriter sut = new(new FileOperationsService(), backup.Path);
        var filler = Filled(BackupConstants.MaximumPackSize - 10, 0x11);

        var first = await sut.AppendAsync(filler, CancellationToken.None);
        var second = await sut.AppendAsync(Filled(11, 0x22), CancellationToken.None);
        await sut.CompleteAsync(CancellationToken.None);

        var firstPack = await File.ReadAllBytesAsync(BackupLayout.PackFilePath(backup.Path, first.Pack), TestContext.Current.CancellationToken);

        Assert.Multiple(
            () => Assert.NotEqual(first.Pack, second.Pack),
            () => Assert.Equal(0, second.Offset),
            () => Assert.Equal(
                [BackupLayout.PackFilePath(backup.Path, first.Pack), BackupLayout.PackFilePath(backup.Path, second.Pack)],
                sut.WrittenPacks
            ),
            () => Assert.Equal(BackupConstants.MaximumPackSize, firstPack.Length),
            () => Assert.Equal(filler, firstPack[..filler.Length])
        );
    }

    [Fact]
    internal async Task Append_ManyPacksThroughTheTwoBuffers_WritesEveryPackWithExactlyItsOwnChunks()
    {
        using TempDir backup = new();
        using PackWriter sut = new(new FileOperationsService(), backup.Path);
        List<(string Pack, int Offset, byte[] Chunk)> appended = [];

        for (byte index = 0; index < 7; index++)
        {
            var chunk = Filled((BackupConstants.MaximumPackSize / 2) + 1 + index, (byte)(index + 1));
            var (pack, offset) = await sut.AppendAsync(chunk, CancellationToken.None);
            appended.Add((pack, offset, chunk));
        }

        await sut.CompleteAsync(CancellationToken.None);

        Assert.Equal(7, sut.WrittenPacks.Count);

        foreach (var (pack, offset, chunk) in appended)
        {
            var file = await File.ReadAllBytesAsync(BackupLayout.PackFilePath(backup.Path, pack), TestContext.Current.CancellationToken);

            Assert.Multiple(
                () => Assert.Equal(0, offset),
                () => Assert.Equal(LengthPadding.GetPaddedLength(chunk.Length), file.Length),
                () => Assert.Equal(chunk, file[..chunk.Length])
            );
        }
    }

    [Fact]
    internal async Task Complete_WritesTheOpenPackPaddedWithRandomBytes()
    {
        using TempDir backup = new();
        using PackWriter sut = new(new FileOperationsService(), backup.Path);
        var chunk = Filled(129, 0x33);

        var (pack, _) = await sut.AppendAsync(chunk, CancellationToken.None);
        await sut.CompleteAsync(CancellationToken.None);

        var file = await File.ReadAllBytesAsync(BackupLayout.PackFilePath(backup.Path, pack), TestContext.Current.CancellationToken);

        Assert.Multiple(
            () => Assert.Equal(LengthPadding.GetPaddedLength(chunk.Length), file.Length),
            () => Assert.Equal(chunk, file[..chunk.Length]),
            () => Assert.Contains(file[chunk.Length..], static b => b is not 0)
        );
    }

    [Fact]
    internal async Task Complete_NothingAppended_WritesNothing()
    {
        var fileOperations = Substitute.For<IFileOperationsService>();
        using PackWriter sut = new(fileOperations, ChunksDir);

        await sut.CompleteAsync(CancellationToken.None);

        Assert.Multiple(
            () => Assert.Empty(sut.WrittenPacks),
            () => _ = fileOperations.DidNotReceiveWithAnyArgs().WriteFileAtomicallyAsync(default!, default!, TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    internal async Task Append_ClosingAPack_DoesNotWaitForItsWriteToReachTheDisk()
    {
        using ManualResetEventSlim writeReleased = new();
        var fileOperations = Substitute.For<IFileOperationsService>();
        _ = fileOperations
            .WriteFileAtomicallyAsync(Arg.Any<string>(), Arg.Any<Func<Stream, CancellationToken, Task>>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                writeReleased.Wait(TestContext.Current.CancellationToken);
                return Task.CompletedTask;
            });
        using PackWriter sut = new(fileOperations, ChunksDir);
        _ = await sut.AppendAsync(new byte[BackupConstants.MaximumPackSize], CancellationToken.None);

        var appended = sut.AppendAsync(new byte[1], CancellationToken.None);
        var finishedFirst = await Task.WhenAny(appended, Task.Delay(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        writeReleased.Set();
        await sut.CompleteAsync(CancellationToken.None);

        Assert.Multiple(
            () => Assert.Same(appended, finishedFirst),
            () => Assert.Equal(2, sut.WrittenPacks.Count)
        );
    }

    [Fact]
    internal async Task PackWriteThatFails_IsReportedAsFatalByTheNextCloseAndByComplete()
    {
        var fileOperations = Substitute.For<IFileOperationsService>();
        _ = fileOperations
            .WriteFileAtomicallyAsync(Arg.Any<string>(), Arg.Any<Func<Stream, CancellationToken, Task>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new IOException("disk full"));
        using PackWriter sut = new(fileOperations, ChunksDir);
        _ = await sut.AppendAsync(new byte[BackupConstants.MaximumPackSize], CancellationToken.None);
        _ = await sut.AppendAsync(new byte[BackupConstants.MaximumPackSize], CancellationToken.None);

        var onAppend = await Assert.ThrowsAsync<InvalidOperationException>(
            () => sut.AppendAsync(new byte[1], CancellationToken.None)
        );
        var onComplete = await Assert.ThrowsAsync<InvalidOperationException>(
            () => sut.CompleteAsync(CancellationToken.None)
        );

        Assert.Multiple(
            () => Assert.Equal("disk full", onAppend.Message),
            () => Assert.IsType<IOException>(onAppend.InnerException),
            () => Assert.Equal("disk full", onComplete.Message)
        );
    }

    [Fact]
    internal async Task Settle_WriteThatFailed_CompletesQuietly()
    {
        var fileOperations = Substitute.For<IFileOperationsService>();
        _ = fileOperations
            .WriteFileAtomicallyAsync(Arg.Any<string>(), Arg.Any<Func<Stream, CancellationToken, Task>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new IOException("disk full"));
        using PackWriter sut = new(fileOperations, ChunksDir);
        _ = await sut.AppendAsync(new byte[BackupConstants.MaximumPackSize], CancellationToken.None);
        _ = await sut.AppendAsync(new byte[1], CancellationToken.None);

        var exception = await Record.ExceptionAsync(sut.SettleAsync);

        Assert.Multiple(
            () => Assert.Null(exception),
            () => Assert.Single(sut.WrittenPacks)
        );
    }

    [Fact]
    internal async Task Append_ChunkLargerThanAPack_IsRefused()
    {
        using PackWriter sut = new(Substitute.For<IFileOperationsService>(), ChunksDir);

        _ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => sut.AppendAsync(new byte[BackupConstants.MaximumPackSize + 1], CancellationToken.None)
        );
    }

    /// <summary>
    /// Creates an array filled with one byte value.
    /// </summary>
    /// <param name="length">The array length.</param>
    /// <param name="value">The byte every position holds.</param>
    /// <returns>The array.</returns>
    private static byte[] Filled(int length, byte value)
    {
        var bytes = new byte[length];
        Array.Fill(bytes, value);
        return bytes;
    }
}
