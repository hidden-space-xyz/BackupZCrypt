using BackupZCrypt.Infrastructure.FileSystem;
using BackupZCrypt.IntegrationTests.Support;
using BackupZCrypt.TestUtilities.FileSystem;

namespace BackupZCrypt.IntegrationTests.Infrastructure.FileSystem;

/// <summary>
/// Queries the drives of the machine the tests run on through <see cref="SystemStorageService"/>.
/// </summary>
public sealed class SystemStorageServiceTests
{
    private readonly SystemStorageService service = new();

    [Fact]
    internal void DriveHoldingTheTemporaryFolderIsReadyWithFreeSpaceAndAFormat()
    {
        using var directory = new TemporaryDirectory();

        var root = this.service.GetPathRoot(directory.FullPath);

        Assert.False(string.IsNullOrEmpty(root));
        Assert.Multiple(
            () => Assert.Equal(OperatingSystem.IsWindows() ? Path.GetPathRoot(directory.FullPath) : directory.FullPath, root),
            () => Assert.True(this.service.IsDriveReady(root!)),
            () => Assert.True(this.service.GetAvailableFreeSpace(root!) > 0),
            () => Assert.False(string.IsNullOrEmpty(this.service.GetDriveFormat(root!)))
        );
    }

    [Fact]
    internal void RootThatNamesNoDriveIsReportedAsUnavailable()
    {
        foreach (var root in UnavailableRoots())
        {
            Assert.Multiple(
                () => Assert.False(this.service.IsDriveReady(root), root),
                () => Assert.Null(this.service.GetDriveFormat(root))
            );
        }
    }

    [Fact]
    internal void FreeSpaceIsUnknownWhereNoFolderExists()
    {
        Assert.Equal(-1, this.service.GetAvailableFreeSpace(string.Empty));
        Assert.Equal(-1, this.service.GetAvailableFreeSpace(Path.Join("relative", "folder")));

        if (UnavailableRoots().FirstOrDefault(static root => root.EndsWith('\\')) is { } drive)
        {
            Assert.Equal(-1, this.service.GetAvailableFreeSpace(drive));
            Assert.Equal(-1, this.service.GetAvailableFreeSpace(drive + "folder"));
        }
    }

    [Fact]
    internal void FreeSpaceOfAMissingFolderIsReadAtTheNearestFolderThatExists()
    {
        using var directory = new TemporaryDirectory();

        Assert.True(this.service.GetAvailableFreeSpace(directory.Combine("missing", "deeper")) > 0);
    }

    [Fact]
    internal void FreeSpaceOfADrivePathWithoutALetterIsRead()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has device paths.");
        using var directory = new TemporaryDirectory();

        Assert.Multiple(
            () => Assert.True(this.service.GetAvailableFreeSpace(@"\\?\" + directory.Combine("missing", "deeper")) > 0),
            () => Assert.True(this.service.GetAvailableFreeSpace(@"\\.\" + directory.Combine("missing", "deeper")) > 0)
        );
    }

    [Fact]
    internal void FreeSpaceOfAFolderWithALongPathIsRead()
    {
        using var directory = new TemporaryDirectory();
        var folder = directory.CreateDirectory(Path.Join([.. Enumerable.Repeat(new string('d', 100), 3)]));

        Assert.Equal(folder, SystemStorageService.FindNearestFolder(folder));
        Assert.True(this.service.GetAvailableFreeSpace(folder) > 0);
    }

    [Fact]
    internal void FreeSpaceIsReadWhereALinkLeadsAndNotOnTheDriveThatHoldsTheLink()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows counts a link that leads nowhere as a folder.");
        using var directory = new TemporaryDirectory();
        var target = directory.CreateDirectory("target");
        var link = directory.Combine("link");
        FileSystemLinks.CreateDirectoryLinkOrSkip(link, target);

        Assert.True(this.service.GetAvailableFreeSpace(Path.Join(link, "missing")) > 0);

        Directory.Delete(target);

        Assert.Equal(-1, this.service.GetAvailableFreeSpace(Path.Join(link, "missing")));
        Assert.True(this.service.GetAvailableFreeSpace(directory.FullPath) > 0);
    }

    [Fact]
    internal void RootThatIsNotReadyStaysTheRootOfAFolderThatExistsBelowIt()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has device paths.");
        using var directory = new TemporaryDirectory();
        var folder = Enumerable
            .Range(1, 64)
            .Select(volume => $@"\\?\GLOBALROOT\Device\HarddiskVolume{volume}{directory.FullPath[2..]}")
            .FirstOrDefault(Directory.Exists);
        Assert.SkipWhen(folder is null, "The volume of the temporary folder has no numbered device path.");

        var root = this.service.GetPathRoot(folder!);

        Assert.Equal(@"\\?\GLOBALROOT\", root);
        Assert.False(this.service.IsDriveReady(root!));
    }

    [Fact]
    internal void RelativePathHasNoRoot()
    {
        Assert.Equal(string.Empty, this.service.GetPathRoot(Path.Join("relative", "folder")));
    }

    [Fact]
    internal void NetworkShareIsReadyWhileItCanBeReached()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows names network shares by their path.");
        using var directory = new TemporaryDirectory();
        var share = NetworkShare.OfOrSkip(directory.FullPath);

        var root = this.service.GetPathRoot(share);

        Assert.StartsWith(@"\\localhost\", root, StringComparison.Ordinal);
        Assert.True(this.service.IsDriveReady(root!));
        Assert.True(this.service.GetAvailableFreeSpace(Path.Join(share, "missing")) > 0);
        Assert.False(this.service.IsDriveReady(@"\\localhost\" + Guid.NewGuid().ToString("N")));
    }

    [Fact]
    internal void DrivePathWithoutALetterIsReadyWhenItExists()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has device paths.");
        using var directory = new TemporaryDirectory();
        var file = directory.WriteText("file.txt", "content");

        Assert.True(this.service.IsDriveReady(@"\\?\" + directory.FullPath));
        Assert.False(this.service.IsDriveReady(@"\\?\" + directory.Combine("missing")));
        Assert.False(this.service.IsDriveReady(@"\\?\" + file));
    }

    [Fact]
    internal void VolumeOfAPathIsFoundThroughTheNearestFolderThatExists()
    {
        using var directory = new TemporaryDirectory();
        var file = directory.WriteText("file.txt", "content");

        Assert.Equal(directory.FullPath, SystemStorageService.FindNearestFolder(directory.FullPath));
        Assert.Equal(directory.FullPath, SystemStorageService.FindNearestFolder(directory.Combine("missing", "deeper")));
        Assert.Equal(directory.FullPath, SystemStorageService.FindNearestFolder(Path.Join(file, "below")));
    }

    [Fact]
    internal void PathWithNoFolderThatExistsKeepsItsRoot()
    {
        Assert.Equal(string.Empty, SystemStorageService.FindNearestFolder(Path.Join("relative", "folder")));

        if (UnavailableRoots().FirstOrDefault(static root => root.EndsWith('\\')) is { } drive)
        {
            Assert.Equal(drive, SystemStorageService.FindNearestFolder(drive + "folder"));
        }
    }

    private static IEnumerable<string> UnavailableRoots()
    {
        yield return string.Empty;

        if (OperatingSystem.IsWindows())
        {
            var used = DriveInfo.GetDrives().Select(static drive => char.ToUpperInvariant(drive.Name[0])).ToHashSet();
            var free = Enumerable.Range('D', 'Z' - 'D' + 1).Select(static letter => (char)letter).FirstOrDefault(letter => !used.Contains(letter));

            if (free is not '\0')
            {
                yield return free + ":\\";
            }
        }
        else
        {
            yield return "/" + Guid.NewGuid().ToString("N");
        }
    }
}
