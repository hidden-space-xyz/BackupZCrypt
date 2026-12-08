namespace BackupZCrypt.Application.Algorithms;

/// <summary>
/// Compresses chunks into Zstandard frames and decompresses them again.
/// </summary>
/// <remarks>
/// An archive records whether each chunk is compressed but not with which settings, so a single
/// compressor writes every compressed chunk and must read every one ever written.
/// </remarks>
public interface ICompressionStrategy
{
    /// <summary>
    /// Compresses the input stream.
    /// </summary>
    /// <param name="inputStream">The stream containing the data to compress.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A stream over the compressed data, positioned at offset zero.</returns>
    public Task<Stream> CompressAsync(Stream inputStream, CancellationToken cancellationToken = default);

    /// <summary>
    /// Decompresses the input stream.
    /// </summary>
    /// <param name="inputStream">The stream containing the compressed data.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A stream that yields the decompressed data.</returns>
    public Task<Stream> DecompressAsync(Stream inputStream, CancellationToken cancellationToken = default);
}
