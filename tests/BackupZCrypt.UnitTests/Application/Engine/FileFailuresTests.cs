using System.Security.Cryptography;

using BackupZCrypt.Application.Engine;

namespace BackupZCrypt.UnitTests.Application.Engine;

/// <summary>
/// Tests for <see cref="FileFailures"/>.
/// </summary>
public sealed class FileFailuresTests
{
    [Theory]
    [InlineData(typeof(IOException), true)]
    [InlineData(typeof(FileNotFoundException), true)]
    [InlineData(typeof(PathTooLongException), true)]
    [InlineData(typeof(EndOfStreamException), true)]
    [InlineData(typeof(MissingChunkException), true)]
    [InlineData(typeof(InvalidDataException), true)]
    [InlineData(typeof(UnauthorizedAccessException), true)]
    [InlineData(typeof(CryptographicException), false)]
    [InlineData(typeof(InvalidOperationException), false)]
    [InlineData(typeof(OperationCanceledException), false)]
    [InlineData(typeof(ArgumentException), false)]
    internal void OnlyFileSystemAndDataFailuresAreConfinedToOneFile(Type exceptionType, bool confined)
    {
        var exception = (Exception)Activator.CreateInstance(exceptionType)!;

        Assert.Equal(confined, FileFailures.IsConfinedToOneFile(exception));
    }
}
