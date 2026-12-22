using BackupZCrypt.TestUtilities.Data;

namespace BackupZCrypt.PerformanceTests.Support;

/// <summary>
/// Generates the bytes of a <see cref="ChunkContent"/>.
/// </summary>
internal static class ChunkContentExtensions
{
    /// <summary>
    /// Returns deterministic bytes of the kind.
    /// </summary>
    /// <param name="content">The kind of bytes.</param>
    /// <param name="length">The number of bytes.</param>
    /// <param name="seed">The seed that fixes the bytes.</param>
    /// <returns>The bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="content"/> is not a defined kind of bytes.</exception>
    internal static byte[] Generate(this ChunkContent content, int length, int seed)
    {
        return content switch
        {
            ChunkContent.Text => DeterministicData.CompressibleBytes(length, seed),
            ChunkContent.Random => DeterministicData.RandomBytes(length, seed),
            _ => throw new ArgumentOutOfRangeException(nameof(content), content, "Unknown chunk content."),
        };
    }
}
