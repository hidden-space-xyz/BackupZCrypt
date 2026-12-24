using BackupZCrypt.Application.FileSystem;

namespace BackupZCrypt.UnitTests.Application.FileSystem;

/// <summary>
/// Tests for <see cref="HostFileName"/>.
/// </summary>
public sealed class HostFileNameTests
{
    [Theory]
    [InlineData("report.txt")]
    [InlineData(".hidden")]
    [InlineData(" leading")]
    [InlineData("two words")]
    [InlineData("PROGRA~1")]
    [InlineData("bad\ud800.txt")]
    internal void AnOrdinaryNameIsReachableEverywhere(string name)
    {
        Assert.True(HostFileName.IsReachable(name));
    }

    [Theory]
    [InlineData("folder ")]
    [InlineData("folder.")]
    [InlineData("file.txt ")]
    [InlineData("file.txt...")]
    [InlineData("tilde~1.")]
    [InlineData(" ")]
    [InlineData("NUL")]
    internal void ANameWindowsAltersIsReachableOnlyElsewhere(string name)
    {
        Assert.Equal(!OperatingSystem.IsWindows(), HostFileName.IsReachable(name));
    }

    [Fact]
    internal void AMissingNameIsRejected()
    {
        _ = Assert.Throws<ArgumentNullException>(() => HostFileName.IsReachable(null!));
    }
}
