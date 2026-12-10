using BackupZCrypt.Infrastructure.FileSystem;
using BackupZCrypt.IntegrationTests.Support;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.TestUtilities.FileSystem;

namespace BackupZCrypt.IntegrationTests.Infrastructure.FileSystem;

/// <summary>
/// Reads real files at arbitrary offsets through the <see cref="RandomAccessFile"/> that
/// <see cref="FileOperationsService.OpenRandomAccess"/> opens.
/// </summary>
public sealed class RandomAccessFileTests
{
    private readonly FileOperationsService service = new();

    [Fact]
    internal async Task ReadsAtAnyOffsetAndReportsTheLengthTheFileHadWhenOpened()
    {
        using TemporaryDirectory directory = new();
        var content = DeterministicData.RandomBytes(10_000, 170);
        var path = directory.WriteFile("pack.bin", content);
        using var file = this.service.OpenRandomAccess(path);
        var middle = new byte[100];
        var tail = new byte[50];

        var middleRead = await file.ReadAsync(5_000, middle, BackupWorkspace.Token);
        var tailRead = await file.ReadAsync(9_980, tail, BackupWorkspace.Token);
        var pastEnd = await file.ReadAsync(10_000, new byte[10], BackupWorkspace.Token);

        Assert.Multiple(
            () => Assert.Equal(10_000, file.Length),
            () => Assert.Equal(100, middleRead),
            () => Assert.Equal(content[5_000..5_100], middle),
            () => Assert.Equal(20, tailRead),
            () => Assert.Equal(content[9_980..], tail[..20]),
            () => Assert.Equal(0, pastEnd)
        );
    }

    [Fact]
    internal async Task KeepsReadingAFileThatIsRenamedAndThenDeletedWhileOpen()
    {
        using TemporaryDirectory directory = new();
        var content = DeterministicData.RandomBytes(4_000, 171);
        var path = directory.WriteFile("pack.bin", content);
        var renamed = directory.Combine("pack.bin.corrupt");
        using var file = this.service.OpenRandomAccess(path);

        File.Move(path, renamed);
        File.Delete(renamed);
        var buffer = new byte[4_000];
        var read = await file.ReadAsync(0, buffer, BackupWorkspace.Token);

        Assert.Equal(4_000, read);
        Assert.Equal(content, buffer);
    }

    [Fact]
    internal void DisposingReleasesTheFileForExclusiveUse()
    {
        using TemporaryDirectory directory = new();
        var path = directory.WriteFile("pack.bin", DeterministicData.RandomBytes(100, 172));

        var file = this.service.OpenRandomAccess(path);
        file.Dispose();

        using FileStream exclusive = new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(100, exclusive.Length);
    }

    [Fact]
    internal void OpeningAMissingFileIsReportedAsNotFound()
    {
        using TemporaryDirectory directory = new();

        _ = Assert.Throws<FileNotFoundException>(() => this.service.OpenRandomAccess(directory.Combine("missing.bin")));
    }
}
