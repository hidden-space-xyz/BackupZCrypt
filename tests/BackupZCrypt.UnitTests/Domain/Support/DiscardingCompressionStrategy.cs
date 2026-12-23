using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.UnitTests.Domain.Support;

/// <summary>
/// A compressor that turns every input into a single byte, for tests that write more data than is
/// worth compressing and never read it back.
/// </summary>
internal sealed class DiscardingCompressionStrategy : ICompressionStrategy
{
    public int GetMaximumCompressedLength(int length)
    {
        return 1;
    }

    public int Compress(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        destination[0] = 0;
        return 1;
    }

    public int Decompress(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        throw new NotSupportedException();
    }
}
