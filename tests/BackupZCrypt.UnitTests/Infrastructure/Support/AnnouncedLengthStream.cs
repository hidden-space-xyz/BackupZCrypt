namespace BackupZCrypt.UnitTests.Infrastructure.Support;

/// <summary>
/// A seekable read-only stream that announces a length other than the number of bytes it delivers,
/// as a file that grows while it is read does.
/// </summary>
/// <param name="data">The bytes the stream delivers.</param>
/// <param name="announcedLength">The length the stream reports.</param>
internal sealed class AnnouncedLengthStream(byte[] data, long announcedLength) : MemoryStream(data, writable: false)
{
    public override long Length => announcedLength;
}
