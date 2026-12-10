using BackupZCrypt.Infrastructure.FileSystem;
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
        using TemporaryDirectory directory = new();

        var root = this.service.GetPathRoot(directory.FullPath);

        Assert.False(string.IsNullOrEmpty(root));
        Assert.Multiple(
            () => Assert.Equal(Path.GetPathRoot(directory.FullPath), root),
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
                () => Assert.Equal(-1, this.service.GetAvailableFreeSpace(root)),
                () => Assert.Null(this.service.GetDriveFormat(root))
            );
        }
    }

    [Fact]
    internal void RelativePathHasNoRoot()
    {
        Assert.Equal(string.Empty, this.service.GetPathRoot(Path.Join("relative", "folder")));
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
