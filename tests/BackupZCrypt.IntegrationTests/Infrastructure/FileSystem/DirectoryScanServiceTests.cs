using BackupZCrypt.Infrastructure.FileSystem;
using BackupZCrypt.IntegrationTests.Support;
using BackupZCrypt.TestUtilities.FileSystem;

namespace BackupZCrypt.IntegrationTests.Infrastructure.FileSystem;

/// <summary>
/// Walks real folders with <see cref="DirectoryScanService"/>, including links and folders the current
/// user cannot read.
/// </summary>
public sealed class DirectoryScanServiceTests
{
    private readonly DirectoryScanService service = new();

    [Fact]
    internal async Task ScanReportsEveryFileWithItsSizeAndTimeAndOnlyTheFoldersThatHoldNothing()
    {
        using var directory = new TemporaryDirectory();
        var small = directory.WriteText("small.txt", "12345");
        var nested = directory.WriteText(Path.Join("a", "b", "nested.txt"), "1234567890");
        var empty = directory.WriteFile("empty.bin", []);
        var leaf = directory.CreateDirectory(Path.Join("holder", "leaf"));
        var modified = new DateTime(2010, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(nested, modified);

        var scan = await this.service.ScanDirectoryAsync(directory.FullPath, BackupWorkspace.Token);

        Assert.Multiple(
            () => Assert.Equal(
                [(nested, 10L), (empty, 0L), (small, 5L)],
                scan.Files.OrderBy(static file => file.FullPath, StringComparer.Ordinal).Select(static file => (file.FullPath, file.Length))
            ),
            () => Assert.Equal(modified, scan.Files.Single(file => file.FullPath == nested).LastWriteTimeUtc),
            () => Assert.All(scan.Files, static file => Assert.Equal(DateTimeKind.Utc, file.LastWriteTimeUtc.Kind)),
            () => Assert.Equal([leaf], scan.EmptyDirectories),
            () => Assert.Empty(scan.InaccessibleDirectories),
            () => Assert.Empty(scan.SkippedLinks)
        );
    }

    [Fact]
    internal async Task EmptyRootIsNotReportedAsAnEmptyFolder()
    {
        using var directory = new TemporaryDirectory();

        var scan = await this.service.ScanDirectoryAsync(directory.FullPath, BackupWorkspace.Token);

        Assert.Multiple(
            () => Assert.Empty(scan.Files),
            () => Assert.Empty(scan.EmptyDirectories)
        );
    }

    [Fact]
    internal async Task LinkedFolderIsReportedAsSkippedAndNeverEntered()
    {
        using var directory = new TemporaryDirectory();
        var root = directory.CreateDirectory("root");
        var kept = directory.WriteText(Path.Join("root", "kept.txt"), "1");
        var holder = directory.CreateDirectory(Path.Join("root", "holder"));
        var outside = directory.CreateDirectory("outside");
        _ = directory.WriteText(Path.Join("outside", "secret.txt"), "2");
        var link = Path.Join(holder, "linked");
        FileSystemLinks.CreateDirectoryLinkOrSkip(link, outside);

        var scan = await this.service.ScanDirectoryAsync(root, BackupWorkspace.Token);

        Assert.Multiple(
            () => Assert.Equal([kept], scan.Files.Select(static file => file.FullPath)),
            () => Assert.Equal([link], scan.SkippedLinks),
            () => Assert.Equal([holder], scan.EmptyDirectories)
        );
    }

    [Fact]
    internal async Task LinkedFileIsReportedAsSkipped()
    {
        using var directory = new TemporaryDirectory();
        var root = directory.CreateDirectory("root");
        var target = directory.WriteText("target.txt", "1");
        var link = Path.Join(root, "linked.txt");
        FileSystemLinks.CreateFileLinkOrSkip(link, target);

        var scan = await this.service.ScanDirectoryAsync(root, BackupWorkspace.Token);

        Assert.Multiple(
            () => Assert.Empty(scan.Files),
            () => Assert.Equal([link], scan.SkippedLinks)
        );
    }

    [Fact]
    internal async Task UnreadableFolderIsReportedWithItsErrorAndItsSiblingsAreStillScanned()
    {
        using var directory = new TemporaryDirectory();
        var sibling = directory.WriteText("sibling.txt", "1");
        var locked = directory.CreateDirectory("locked");
        _ = directory.WriteText(Path.Join("locked", "hidden.txt"), "2");
        using var denial = DirectoryAccess.DenyListingOrSkip(locked);

        var scan = await this.service.ScanDirectoryAsync(directory.FullPath, BackupWorkspace.Token);

        var inaccessible = Assert.Single(scan.InaccessibleDirectories);
        Assert.Multiple(
            () => Assert.Equal(locked, inaccessible.Path),
            () => Assert.IsType<UnauthorizedAccessException>(inaccessible.Error),
            () => Assert.Equal([sibling], scan.Files.Select(static file => file.FullPath)),
            () => Assert.Empty(scan.EmptyDirectories)
        );
    }

    [Fact]
    internal async Task MissingRootIsReportedAsNotFound()
    {
        using var directory = new TemporaryDirectory();

        _ = await Assert.ThrowsAsync<DirectoryNotFoundException>(
            () => this.service.ScanDirectoryAsync(directory.Combine("missing"), BackupWorkspace.Token)
        );
    }

    [Fact]
    internal async Task CancelledScanStops()
    {
        using var directory = new TemporaryDirectory();
        _ = directory.WriteText(Path.Join("a", "file.txt"), "1");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(BackupWorkspace.Token);
        await cancellation.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => this.service.ScanDirectoryAsync(directory.FullPath, cancellation.Token)
        );
    }
}
