using System.Security.Cryptography;

using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Engine;

/// <summary>
/// Turns a chunk's plaintext into the bytes an archive stores for it and back: Zstandard compression
/// when the chunk is to be stored compressed, followed by the authenticated encryption
/// <see cref="ChunkCrypto"/> lays out, under a fresh nonce stored with the chunk and with the chunk
/// hash bound in as associated data. It also computes that hash, keyed with the archive's chunk hash
/// sub-key.
/// </summary>
/// <remarks>
/// <para>
/// This is the one path to the stored chunk layout and to the chunk hash. The writer, the reader,
/// and the benchmark all go through it, so what a backup writes, what a restore accepts, and what the
/// benchmark times cannot drift apart.
/// </para>
/// <para>
/// The sealer holds the caller's keys rather than copies of them, such as the ones
/// <see cref="ArchiveKeys"/> owns, so it neither extends the lifetime of the keys nor survives their
/// disposal: whoever owns the keys still disposes of them. Every buffer it works in, the compressed
/// copy and the decrypted content included, is a <see cref="PooledBuffer"/> wiped once it is no
/// longer needed, and compression and decompression write straight into those buffers, so no copy
/// derived from the plaintext is left behind in memory nobody wipes. The plaintext and the chunk hash
/// belong to the caller.
/// </para>
/// </remarks>
/// <param name="encryptionKey">The sub-key chunk contents are encrypted with.</param>
/// <param name="encryptionStrategy">The cipher chunks are encrypted with.</param>
/// <param name="compressionStrategy">The compressor chunks stored compressed are compressed and decompressed with.</param>
/// <param name="hashKey">The sub-key chunk hashes are computed under.</param>
/// <param name="hashStrategy">The strategy that computes chunk hashes.</param>
internal sealed class ChunkSealer(
    IEncryptionKey encryptionKey,
    IEncryptionAlgorithmStrategy encryptionStrategy,
    ICompressionStrategy compressionStrategy,
    IChunkHashKey hashKey,
    IChunkHashStrategy hashStrategy
)
{
    /// <summary>
    /// Gets the number of bytes the cipher adds to every stored chunk: the nonce and the
    /// authentication tag.
    /// </summary>
    private int SealOverhead => ChunkCrypto.GetSealOverhead(encryptionStrategy.Id);

    /// <summary>
    /// Returns the largest stored length a chunk of the given plaintext size can have.
    /// </summary>
    /// <remarks>
    /// An uncompressed chunk is stored as exactly its plaintext plus the nonce and the authentication
    /// tag. A compressed one can be any length up to <see cref="EngineLimits.MaximumCompressedChunkSize"/>
    /// plus the nonce and the tag.
    /// </remarks>
    /// <param name="chunkSize">The plaintext length the manifest records for the chunk.</param>
    /// <param name="compressed">Whether the manifest records the chunk as stored compressed.</param>
    /// <returns>The greatest stored length to accept and allocate for the chunk.</returns>
    /// <exception cref="OverflowException">The size cannot be represented with the nonce and the tag added.</exception>
    internal int MaximumStoredSize(int chunkSize, bool compressed)
    {
        return compressed
            ? EngineLimits.MaximumCompressedChunkSize + this.SealOverhead
            : checked(chunkSize + this.SealOverhead);
    }

    /// <summary>
    /// Computes the keyed hash that identifies a chunk.
    /// </summary>
    /// <param name="chunk">The plaintext of the chunk, owned by the caller.</param>
    /// <returns>
    /// The <see cref="EncryptionConstants.ChunkHashSize"/>-byte hash, which the caller owns and should
    /// wipe once it is no longer needed.
    /// </returns>
    internal byte[] Hash(ReadOnlySpan<byte> chunk)
    {
        var chunkHash = new byte[EncryptionConstants.ChunkHashSize];
        hashStrategy.ComputeHash(chunk, hashKey, chunkHash);
        return chunkHash;
    }

    /// <summary>
    /// Determines whether a stored chunk of the given length could hold a chunk of the given plaintext
    /// size, so an impossible location is refused before anything is read from it.
    /// </summary>
    /// <param name="storedSize">The length of the stored chunk.</param>
    /// <param name="chunkSize">The plaintext length the manifest records for the chunk.</param>
    /// <param name="compressed">Whether the manifest records the chunk as stored compressed.</param>
    /// <returns><see langword="true"/> when the length is possible for the chunk.</returns>
    /// <exception cref="OverflowException">The size cannot be represented with the nonce and the tag added.</exception>
    internal bool IsPlausibleStoredSize(long storedSize, int chunkSize, bool compressed)
    {
        var maximumStoredSize = this.MaximumStoredSize(chunkSize, compressed);

        return storedSize >= this.SealOverhead
            && storedSize <= maximumStoredSize
            && (compressed || storedSize == maximumStoredSize);
    }

    /// <summary>
    /// Compresses a chunk as <paramref name="compression"/> asks and encrypts it into the bytes stored
    /// on disk.
    /// </summary>
    /// <remarks>
    /// Compression runs before encryption so ciphertext is never compressed. Every sealing draws a
    /// fresh nonce, so the same chunk never yields the same stored bytes twice; identical content still
    /// deduplicates, because a chunk is found by the keyed hash the manifest records for it rather
    /// than by its ciphertext.
    /// </remarks>
    /// <param name="chunk">The plaintext of the chunk, owned by the caller.</param>
    /// <param name="chunkHash">The keyed hash of the chunk, owned by the caller.</param>
    /// <param name="compression">Whether the chunk is compressed before it is encrypted.</param>
    /// <returns>
    /// The stored bytes, which the caller owns and must dispose of, and whether they hold the chunk
    /// compressed.
    /// </returns>
    /// <exception cref="InvalidDataException">The compressed chunk would exceed the largest stored chunk the reader accepts.</exception>
    internal (PooledBuffer StoredChunk, bool Compressed) Seal(
        ReadOnlySpan<byte> chunk,
        byte[] chunkHash,
        ChunkCompression compression
    )
    {
        if (compression is ChunkCompression.Never)
        {
            return (this.SealContent(chunk, chunkHash), false);
        }

        using var compressed = PooledBuffer.Rent(compressionStrategy.GetMaximumCompressedLength(chunk.Length));
        var compressedLength = compressionStrategy.Compress(chunk, compressed.Span);

        if (compressedLength > EngineLimits.MaximumCompressedChunkSize)
        {
            throw new InvalidDataException("Compressed chunk exceeds the supported size.");
        }

        return (this.SealContent(compressed.Span[..compressedLength], chunkHash), true);
    }

    /// <summary>
    /// Authenticates and decrypts stored chunk bytes, decompresses them when the chunk is stored
    /// compressed, and checks the plaintext against the chunk's size and hash before handing it over.
    /// </summary>
    /// <remarks>
    /// A tampered chunk fails authentication before any of it is decompressed, and decompression is
    /// bounded by <paramref name="chunkSize"/> so a crafted chunk cannot expand past the size the
    /// manifest declares. The plaintext is then hashed and compared with
    /// <paramref name="chunkHash"/>, end to end, so a chunk that decompresses to anything but the
    /// bytes backed up is refused, and nothing it held reaches the caller: every buffer it passed
    /// through is wiped.
    /// </remarks>
    /// <param name="storedChunk">The stored bytes of the chunk, owned by the caller.</param>
    /// <param name="chunkHash">The keyed hash the manifest records for the chunk, owned by the caller.</param>
    /// <param name="chunkSize">The plaintext length the manifest records for the chunk.</param>
    /// <param name="compressed">Whether the manifest records the chunk as stored compressed.</param>
    /// <returns>The verified plaintext, exactly <paramref name="chunkSize"/> bytes long, which the caller owns and must dispose of.</returns>
    /// <exception cref="CryptographicException">
    /// The chunk fails authentication, or its plaintext length or hash differs from what the manifest
    /// records.
    /// </exception>
    /// <exception cref="InvalidDataException">The chunk decompresses beyond <paramref name="chunkSize"/> or is not valid compressed data.</exception>
    internal PooledBuffer Open(ReadOnlySpan<byte> storedChunk, byte[] chunkHash, int chunkSize, bool compressed)
    {
        var contentLength = ChunkCrypto.GetContentLength(storedChunk.Length, encryptionStrategy.Id);

        if (contentLength < 0)
        {
            throw new CryptographicException("Stored chunk is too short to hold a nonce and a tag.");
        }

        if (!compressed && contentLength != chunkSize)
        {
            throw new CryptographicException("Chunk size does not match the manifest.");
        }

        var plaintext = PooledBuffer.Rent(chunkSize);

        try
        {
            if (compressed)
            {
                using var content = PooledBuffer.Rent(contentLength);
                ChunkCrypto.Open(storedChunk, chunkHash, encryptionKey, encryptionStrategy, content.Span);

                if (compressionStrategy.Decompress(content.Span, plaintext.Span) != chunkSize)
                {
                    throw new CryptographicException("Decompressed chunk size does not match the manifest.");
                }
            }
            else
            {
                ChunkCrypto.Open(storedChunk, chunkHash, encryptionKey, encryptionStrategy, plaintext.Span);
            }

            this.EnsureHashMatches(plaintext.Span, chunkHash);

            return plaintext;
        }
        catch
        {
            plaintext.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Seals the content of a stored chunk again under a fresh nonce, without decompressing it, so a
    /// chunk can move to another pack without its stored bytes reappearing there unchanged.
    /// </summary>
    /// <remarks>
    /// Copying the stored bytes as they are would let someone comparing the old and the new pack find
    /// where each chunk starts and ends. The decrypted content is wiped.
    /// </remarks>
    /// <param name="storedChunk">The stored bytes of the chunk.</param>
    /// <param name="chunkHash">The keyed hash the manifest records for the chunk, owned by the caller.</param>
    /// <returns>The new stored bytes, of the same length, which the caller owns and must dispose of.</returns>
    /// <exception cref="CryptographicException">The chunk fails authentication.</exception>
    internal PooledBuffer Reseal(ReadOnlySpan<byte> storedChunk, byte[] chunkHash)
    {
        var contentLength = ChunkCrypto.GetContentLength(storedChunk.Length, encryptionStrategy.Id);

        if (contentLength < 0)
        {
            throw new CryptographicException("Stored chunk is too short to hold a nonce and a tag.");
        }

        using var content = PooledBuffer.Rent(contentLength);
        ChunkCrypto.Open(storedChunk, chunkHash, encryptionKey, encryptionStrategy, content.Span);

        return this.SealContent(content.Span, chunkHash);
    }

    /// <summary>
    /// Compares the keyed hash of a chunk's plaintext with the one the manifest records, in constant
    /// time, and wipes the computed hash.
    /// </summary>
    /// <param name="plaintext">The plaintext of the chunk.</param>
    /// <param name="expectedHash">The hash the manifest records.</param>
    /// <exception cref="CryptographicException">The hashes differ.</exception>
    private void EnsureHashMatches(ReadOnlySpan<byte> plaintext, byte[] expectedHash)
    {
        Span<byte> actualHash = stackalloc byte[EncryptionConstants.ChunkHashSize];

        try
        {
            hashStrategy.ComputeHash(plaintext, hashKey, actualHash);

            if (!CryptographicOperations.FixedTimeEquals(actualHash, expectedHash))
            {
                throw new CryptographicException("Chunk hash does not match the manifest.");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(actualHash);
        }
    }

    /// <summary>
    /// Encrypts content into a new stored chunk under a fresh nonce.
    /// </summary>
    /// <param name="content">The bytes to encrypt: the chunk, or its compressed form.</param>
    /// <param name="chunkHash">The keyed hash of the chunk.</param>
    /// <returns>The stored chunk, which the caller owns and must dispose of.</returns>
    private PooledBuffer SealContent(ReadOnlySpan<byte> content, byte[] chunkHash)
    {
        var storedChunk = PooledBuffer.Rent(checked(content.Length + this.SealOverhead));

        try
        {
            ChunkCrypto.Seal(content, chunkHash, encryptionKey, encryptionStrategy, storedChunk.Span);
            return storedChunk;
        }
        catch
        {
            storedChunk.Dispose();
            throw;
        }
    }
}
