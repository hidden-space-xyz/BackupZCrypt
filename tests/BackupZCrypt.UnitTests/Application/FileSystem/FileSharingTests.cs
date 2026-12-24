using BackupZCrypt.Application.FileSystem;

namespace BackupZCrypt.UnitTests.Application.FileSystem;

/// <summary>
/// Tests for <see cref="FileSharing"/>.
/// </summary>
public sealed class FileSharingTests
{
    [Theory]
    [InlineData(unchecked((int)0x80070020))]
    [InlineData(unchecked((int)0x80070021))]
    [InlineData(11)]
    [InlineData(35)]
    internal void AFileHeldByAnotherProgramIsAViolation(int error)
    {
        Assert.True(FileSharing.IsViolation(new IOException("held", error)));
    }

    [Theory]
    [InlineData(unchecked((int)0x80070015))]
    [InlineData(unchecked((int)0x80070070))]
    [InlineData(28)]
    internal void AnyOtherDiskErrorIsNoViolation(int error)
    {
        Assert.False(FileSharing.IsViolation(new IOException("broken", error)));
    }

    [Fact]
    internal void AFailureThatIsNoDiskErrorIsNoViolation()
    {
        Assert.False(FileSharing.IsViolation(new UnauthorizedAccessException()));
        Assert.False(FileSharing.IsViolation(new FileNotFoundException()));
    }
}
