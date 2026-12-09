namespace BackupZCrypt.Domain.Algorithms;

/// <summary>
/// Compresses chunks and the manifest document into Zstandard frames and decompresses them again,
/// entirely between buffers the caller provides.
/// </summary>
/// <remarks>
/// <para>
/// An archive records whether each chunk is compressed but not with which settings, so a single
/// compressor writes every compressed chunk and the manifest and must read every one ever written.
/// </para>
/// <para>
/// Working on caller-owned buffers keeps every byte derived from the plaintext in memory the caller
/// controls and wipes, instead of in buffers a stream grows and abandons, and lets the caller reuse
/// pooled buffers instead of allocating new ones for every chunk.
/// </para>
/// </remarks>
public interface ICompressionStrategy
{
    /// <summary>
    /// Returns the largest number of bytes compressing an input of the given length can produce, so
    /// the caller can size the destination of <see cref="Compress"/>.
    /// </summary>
    /// <param name="length">The length of the input, in bytes.</param>
    /// <returns>The largest compressed length.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="length"/> is negative.</exception>
    public int GetMaximumCompressedLength(int length);

    /// <summary>
    /// Compresses <paramref name="source"/> into <paramref name="destination"/>.
    /// </summary>
    /// <param name="source">The bytes to compress.</param>
    /// <param name="destination">
    /// The buffer the compressed frame is written to, at least
    /// <see cref="GetMaximumCompressedLength"/> bytes long for the input.
    /// </param>
    /// <returns>The number of bytes written to <paramref name="destination"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is too short for the compressed frame.</exception>
    public int Compress(ReadOnlySpan<byte> source, Span<byte> destination);

    /// <summary>
    /// Decompresses <paramref name="source"/> into <paramref name="destination"/>, never writing past
    /// its end.
    /// </summary>
    /// <remarks>
    /// The destination bounds decompression: compressed data that would expand beyond it is refused
    /// rather than read to its end.
    /// </remarks>
    /// <param name="source">The compressed frames to decompress.</param>
    /// <param name="destination">The buffer the decompressed bytes are written to.</param>
    /// <returns>The number of bytes written to <paramref name="destination"/>.</returns>
    /// <exception cref="InvalidDataException">
    /// <paramref name="source"/> is not valid compressed data, or it decompresses to more bytes than
    /// <paramref name="destination"/> holds.
    /// </exception>
    public int Decompress(ReadOnlySpan<byte> source, Span<byte> destination);
}
