using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.UnitTests.Domain.Support;

/// <summary>
/// The production compressor, recording the length of every input it is given to compress and
/// optionally failing on a chosen one once its frame has been written.
/// </summary>
/// <param name="failOnCompression">The one-based compression that throws, or zero to never throw.</param>
internal sealed class RecordingCompressionStrategy(int failOnCompression = 0) : ICompressionStrategy
{
    internal InvalidOperationException CompressionFailure { get; } = new("Compression failed.");

    internal List<int> CompressedLengths { get; } = [];

    public int GetMaximumCompressedLength(int length)
    {
        return TestCrypto.Compression.GetMaximumCompressedLength(length);
    }

    public int Compress(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        this.CompressedLengths.Add(source.Length);
        var frameLength = TestCrypto.Compression.Compress(source, destination);

        return this.CompressedLengths.Count == failOnCompression ? throw this.CompressionFailure : frameLength;
    }

    public int Decompress(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        return TestCrypto.Compression.Decompress(source, destination);
    }
}
