using BackupZCrypt.Infrastructure.FileSystem;
using BackupZCrypt.TestUtilities.FileSystem;

namespace BackupZCrypt.IntegrationTests.Infrastructure.FileSystem;

/// <summary>
/// Reads and applies file metadata on real files with <see cref="FileMetadataService"/>.
/// </summary>
public sealed class FileMetadataServiceTests
{
    private static readonly DateTime Modified = new(2015, 5, 6, 7, 8, 9, 123, DateTimeKind.Utc);

    private readonly FileMetadataService service = new();

    [Fact]
    internal void MetadataOfAFileReportsItsSizeTimeAndReadOnlyFlag()
    {
        using var directory = new TemporaryDirectory();
        var path = directory.WriteText("file.txt", "123456789");
        File.SetLastWriteTimeUtc(path, Modified);
        File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);

        var metadata = this.service.GetFileMetadata(path);

        Assert.Multiple(
            () => Assert.Equal(9, metadata.Size),
            () => Assert.Equal(Modified, metadata.LastWriteTimeUtc),
            () => Assert.Equal(DateTimeKind.Utc, metadata.LastWriteTimeUtc.Kind),
            () => Assert.True(metadata.IsReadOnly),
            () => Assert.False(metadata.IsHidden),
            () => Assert.Equal(OperatingSystem.IsWindows(), metadata.UnixMode is null)
        );
    }

    [Fact]
    internal void AppliedTimeAndReadOnlyFlagAreReadBackAndANullLeavesThemAsTheyAre()
    {
        using var directory = new TemporaryDirectory();
        var path = directory.WriteText("file.txt", "1");
        using var file = OpenForWriting(path);

        this.service.ApplyFileMetadata(file, Modified, isReadOnly: true, isHidden: null, unixMode: null);
        var applied = this.service.GetFileMetadata(path);
        this.service.ApplyFileMetadata(file, null, isReadOnly: null, isHidden: null, unixMode: null);
        var untouched = this.service.GetFileMetadata(path);

        Assert.Multiple(
            () => Assert.Equal(Modified, applied.LastWriteTimeUtc),
            () => Assert.True(applied.IsReadOnly),
            () => Assert.Equal(applied, untouched)
        );
    }

    [Fact]
    internal void HiddenAndReadOnlyFlagsAreSetAndClearedOnWindows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows records the hidden and read-only flags as attributes.");

        using var directory = new TemporaryDirectory();
        var path = directory.WriteText("file.txt", "1");
        using var file = OpenForWriting(path);

        this.service.ApplyFileMetadata(file, null, isReadOnly: true, isHidden: true, unixMode: null);
        var set = this.service.GetFileMetadata(path);
        this.service.ApplyFileMetadata(file, null, isReadOnly: false, isHidden: false, unixMode: null);
        var cleared = this.service.GetFileMetadata(path);

        Assert.Multiple(
            () => Assert.True(set.IsHidden),
            () => Assert.True(set.IsReadOnly),
            () => Assert.False(cleared.IsHidden),
            () => Assert.False(cleared.IsReadOnly)
        );
    }

    [Fact]
    internal void UnixModeIsAppliedAndReadBackOutsideWindows()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no Unix permission bits.");

        using var directory = new TemporaryDirectory();
        var path = directory.WriteText("file.txt", "1");
        const int mode = 0b110_100_000;
        using var file = OpenForWriting(path);

        this.service.ApplyFileMetadata(file, null, isReadOnly: null, isHidden: null, unixMode: mode | 0b1_000_000_000);

        Assert.Equal(mode, this.service.GetFileMetadata(path).UnixMode);
    }

    [Fact]
    internal void MetadataReachesTheOpenFileAndNotTheOneThatTookItsName()
    {
        using var directory = new TemporaryDirectory();
        var path = directory.WriteText("file.txt", "1");
        var moved = directory.Combine("moved.txt");
        using var file = OpenForWriting(path);
        File.Move(path, moved);
        _ = directory.WriteText("file.txt", "other");
        var other = this.service.GetFileMetadata(path);

        this.service.ApplyFileMetadata(file, Modified, isReadOnly: true, isHidden: null, unixMode: null);
        var applied = this.service.GetFileMetadata(moved);

        Assert.Multiple(
            () => Assert.Equal(Modified, applied.LastWriteTimeUtc),
            () => Assert.True(applied.IsReadOnly),
            () => Assert.False(other.IsReadOnly),
            () => Assert.Equal(other, this.service.GetFileMetadata(path))
        );
    }

    [Fact]
    internal void MetadataOfAMissingFileIsReportedAsNotFound()
    {
        using var directory = new TemporaryDirectory();

        _ = Assert.Throws<FileNotFoundException>(() => this.service.GetFileMetadata(directory.Combine("missing.txt")));
    }

    private static FileStream OpenForWriting(string path)
    {
        return new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
    }
}
