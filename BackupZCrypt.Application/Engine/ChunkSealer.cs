using System.Buffers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Engine;

/// <summary>
/// Turns a chunk's plaintext into the bytes an archive stores for it and back: Zstandard compression
/// when the chunk is to be stored compressed, followed by the authenticated encryption
/// <see cref="ChunkCrypto"/> lays out, under a fresh nonce stored with the chunk and with the chunk
/// hash bound in as associated data.
/// </summary>
/// <remarks>
/// <para>
/// This is the one path to the stored chunk layout. The writer, the reader, and the benchmark all go
/// through it, so what a backup writes, what a restore accepts, and what the benchmark times cannot
/// drift apart.
/// </para>
/// <para>
/// The sealer holds the caller's key rather than a copy of it, such as the one
/// <see cref="ArchiveKeys"/> owns, so it neither extends the lifetime of the key nor survives its
/// disposal: whoever owns the key still disposes of it. The decrypted chunk and the compressed copy
/// of the chunk are zeroed on every path, as is the in-memory buffer compression wrote into whenever
/// it exposes one; buffers a compression or decompression stream keeps internally are beyond its reach.
/// The plaintext, the chunk hash, and the stored bytes belong to the caller.
/// </para>
/// </remarks>
/// <param name="encryptionKey">The sub-key chunk contents are encrypted with.</param>
/// <param name="encryptionStrategy">The cipher chunks are encrypted with.</param>
/// <param name="compressionStrategy">The compressor chunks stored compressed are compressed and decompressed with.</param>
internal sealed class ChunkSealer(
    IEncryptionKey encryptionKey,
    IEncryptionAlgorithmStrategy encryptionStrategy,
    ICompressionStrategy compressionStrategy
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
    /// Compression runs before encryption so ciphertext is never compressed. Under
    /// <see cref="ChunkCompression.WhenWorthwhile"/> a chunk compression does not shrink enough, as
    /// <see cref="CompressionPolicy.IsWorthKeeping"/> judges, is sealed as its plaintext instead.
    /// Every sealing draws a fresh nonce, so the same chunk never yields the same stored bytes twice;
    /// identical content still deduplicates, because a chunk is found by the content hash the manifest
    /// records for it rather than by its ciphertext.
    /// </remarks>
    /// <param name="chunk">The plaintext of the chunk, owned by the caller.</param>
    /// <param name="chunkHash">The SHA-256 content hash of the chunk, owned by the caller.</param>
    /// <param name="compression">Whether the chunk is compressed before it is encrypted.</param>
    /// <param name="cancellationToken">A token to cancel the compression.</param>
    /// <returns>
    /// The stored bytes, which the caller owns and must zero, and whether they hold the chunk
    /// compressed.
    /// </returns>
    /// <exception cref="InvalidDataException">The compressed chunk would exceed the largest stored chunk the reader accepts.</exception>
    internal async Task<(byte[] StoredChunk, bool Compressed)> SealAsync(
        ReadOnlyMemory<byte> chunk,
        byte[] chunkHash,
        ChunkCompression compression,
        CancellationToken cancellationToken
    )
    {
        byte[]? compressed = null;

        try
        {
            if (compression is not ChunkCompression.Never)
            {
                compressed = await CompressAsync(compressionStrategy, chunk, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (
                compressed is not null
                && (
                    compression is ChunkCompression.Always
                    || CompressionPolicy.IsWorthKeeping(chunk.Length, compressed.Length)
                )
            )
            {
                if (compressed.Length > EngineLimits.MaximumCompressedChunkSize)
                {
                    throw new InvalidDataException("Compressed chunk exceeds the supported size.");
                }

                return (ChunkCrypto.Seal(compressed, chunkHash, encryptionKey, encryptionStrategy), true);
            }

            return (ChunkCrypto.Seal(chunk.Span, chunkHash, encryptionKey, encryptionStrategy), false);
        }
        finally
        {
            if (compressed is not null)
            {
                CryptographicOperations.ZeroMemory(compressed);
            }
        }
    }

    /// <summary>
    /// Authenticates and decrypts stored chunk bytes, decompresses them when the chunk is stored
    /// compressed, writes the plaintext to <paramref name="destination"/>, and checks it against the
    /// chunk's hash.
    /// </summary>
    /// <remarks>
    /// A tampered chunk fails authentication before any of it reaches <paramref name="destination"/>,
    /// and decompression is bounded by <paramref name="chunkSize"/> so a crafted chunk cannot expand
    /// past the size the manifest declares. The plaintext is then hashed and compared with
    /// <paramref name="chunkHash"/>, end to end, so a chunk that decompresses to anything but the
    /// bytes backed up is refused. An uncompressed chunk is checked before it is written; a
    /// compressed one streams to <paramref name="destination"/> first, which the caller discards when
    /// the check fails.
    /// </remarks>
    /// <param name="storedChunk">The stored bytes of the chunk, owned by the caller.</param>
    /// <param name="chunkHash">The SHA-256 content hash the manifest records for the chunk, owned by the caller.</param>
    /// <param name="chunkSize">The plaintext length the manifest records for the chunk.</param>
    /// <param name="compressed">Whether the manifest records the chunk as stored compressed.</param>
    /// <param name="destination">The stream the plaintext is written to.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The number of plaintext bytes written to <paramref name="destination"/>.</returns>
    /// <exception cref="CryptographicException">
    /// The chunk fails authentication, or its plaintext length or hash differs from what the manifest
    /// records.
    /// </exception>
    /// <exception cref="InvalidDataException">The chunk decompresses beyond <paramref name="chunkSize"/>.</exception>
    internal async Task<long> OpenAsync(
        byte[] storedChunk,
        byte[] chunkHash,
        int chunkSize,
        bool compressed,
        Stream destination,
        CancellationToken cancellationToken
    )
    {
        byte[]? decrypted = null;

        try
        {
            decrypted = ChunkCrypto.Open(storedChunk, chunkHash, encryptionKey, encryptionStrategy);

            if (compressed)
            {
                await using MemoryStream compressedStream = new(decrypted, writable: false);

                await using var decompressedStream = await compressionStrategy
                    .DecompressAsync(compressedStream, cancellationToken)
                    .ConfigureAwait(false);

                using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

                var decompressedSize = await CopyToWithHashAsync(
                        decompressedStream,
                        destination,
                        hasher,
                        chunkSize,
                        cancellationToken
                    )
                    .ConfigureAwait(false);

                if (decompressedSize != chunkSize)
                {
                    throw new CryptographicException(
                        "Decompressed chunk size does not match the manifest."
                    );
                }

                EnsureHashMatches(hasher.GetHashAndReset(), chunkHash);

                return decompressedSize;
            }

            if (decrypted.Length != chunkSize)
            {
                throw new CryptographicException("Chunk size does not match the manifest.");
            }

            EnsureHashMatches(SHA256.HashData(decrypted), chunkHash);
            await destination.WriteAsync(decrypted, cancellationToken).ConfigureAwait(false);

            return decrypted.Length;
        }
        finally
        {
            if (decrypted is not null)
            {
                CryptographicOperations.ZeroMemory(decrypted);
            }
        }
    }

    /// <summary>
    /// Seals the content of a stored chunk again under a fresh nonce, without decompressing it, so a
    /// chunk can move to another pack without its stored bytes reappearing there unchanged.
    /// </summary>
    /// <remarks>
    /// Copying the stored bytes as they are would let someone comparing the old and the new pack find
    /// where each chunk starts and ends. The decrypted content is zeroed.
    /// </remarks>
    /// <param name="storedChunk">The stored bytes of the chunk.</param>
    /// <param name="chunkHash">The SHA-256 content hash the manifest records for the chunk, owned by the caller.</param>
    /// <returns>The new stored bytes, of the same length, which the caller owns.</returns>
    /// <exception cref="CryptographicException">The chunk fails authentication.</exception>
    internal byte[] Reseal(ReadOnlySpan<byte> storedChunk, byte[] chunkHash)
    {
        byte[]? content = null;

        try
        {
            content = ChunkCrypto.Open(storedChunk, chunkHash, encryptionKey, encryptionStrategy);

            return ChunkCrypto.Seal(content, chunkHash, encryptionKey, encryptionStrategy);
        }
        finally
        {
            if (content is not null)
            {
                CryptographicOperations.ZeroMemory(content);
            }
        }
    }

    /// <summary>
    /// Compares the hash of a chunk's plaintext with the one the manifest records, in constant time,
    /// and zeroes the computed hash.
    /// </summary>
    /// <param name="actualHash">The hash computed from the plaintext, which this method zeroes.</param>
    /// <param name="expectedHash">The hash the manifest records.</param>
    /// <exception cref="CryptographicException">The hashes differ.</exception>
    private static void EnsureHashMatches(byte[] actualHash, byte[] expectedHash)
    {
        try
        {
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
    /// Compresses a chunk entirely in memory, wiping the in-memory buffers the compressed bytes passed
    /// through, and the returned copy too when compression fails after it was made.
    /// </summary>
    /// <param name="compressionStrategy">The compression to apply.</param>
    /// <param name="chunk">The plaintext of the chunk.</param>
    /// <param name="cancellationToken">A token to cancel the compression.</param>
    /// <returns>The compressed bytes, which the caller owns and must zero.</returns>
    private static async Task<byte[]> CompressAsync(
        ICompressionStrategy compressionStrategy,
        ReadOnlyMemory<byte> chunk,
        CancellationToken cancellationToken
    )
    {
        byte[]? compressed = null;

        try
        {
            await using (var input = CreateReadOnlyStream(chunk))
            await using (
                var compressedStream = await compressionStrategy
                    .CompressAsync(input, cancellationToken)
                    .ConfigureAwait(false)
            )
            {
                compressed = compressedStream is MemoryStream compressedMemory
                    ? CopyAndWipe(compressedMemory)
                    : await BufferAndWipeAsync(compressedStream, cancellationToken)
                        .ConfigureAwait(false);
            }

            return compressed;
        }
        catch
        {
            if (compressed is not null)
            {
                CryptographicOperations.ZeroMemory(compressed);
            }

            throw;
        }
    }

    /// <summary>
    /// Reads a stream to its end into a new array through an in-memory buffer that is wiped on every
    /// path.
    /// </summary>
    /// <param name="source">The stream to read.</param>
    /// <param name="cancellationToken">A token to cancel the read.</param>
    /// <returns>The bytes read.</returns>
    private static async Task<byte[]> BufferAndWipeAsync(Stream source, CancellationToken cancellationToken)
    {
        await using MemoryStream buffer = new();

        try
        {
            await source.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);

            return buffer.ToArray();
        }
        finally
        {
            Wipe(buffer);
        }
    }

    /// <summary>
    /// Copies the contents of a memory stream into a new array, then zeroes the stream's buffer.
    /// </summary>
    /// <param name="stream">The stream whose contents are copied.</param>
    /// <returns>The copied contents.</returns>
    private static byte[] CopyAndWipe(MemoryStream stream)
    {
        try
        {
            return stream.ToArray();
        }
        finally
        {
            Wipe(stream);
        }
    }

    /// <summary>
    /// Zeroes the contents of a memory stream's buffer when the stream exposes it.
    /// </summary>
    /// <param name="stream">The stream whose buffer is zeroed.</param>
    private static void Wipe(MemoryStream stream)
    {
        if (stream.TryGetBuffer(out var segment))
        {
            CryptographicOperations.ZeroMemory(segment.Array!.AsSpan(segment.Offset, segment.Count));
        }
    }

    /// <summary>
    /// Wraps a block of memory in a non-writable stream, reusing the backing array when the memory
    /// exposes one so chunk data is not copied.
    /// </summary>
    /// <param name="data">The bytes to expose as a stream.</param>
    /// <returns>A read-only stream over the data.</returns>
    private static MemoryStream CreateReadOnlyStream(ReadOnlyMemory<byte> data)
    {
        return MemoryMarshal.TryGetArray(data, out var segment)
            ? new MemoryStream(segment.Array!, segment.Offset, segment.Count, writable: false)
            : new MemoryStream(data.ToArray(), writable: false);
    }

    /// <summary>
    /// Copies a stream to a destination while appending the copied bytes to a running hash, stopping
    /// with an error if the copy would exceed the caller's byte budget.
    /// </summary>
    /// <remarks>
    /// The budget bounds decompression to the size the manifest declares for the chunk, so a crafted
    /// chunk cannot expand without limit. The pooled buffer is zeroed before it is returned.
    /// </remarks>
    /// <param name="source">The stream to read from.</param>
    /// <param name="destination">The stream the bytes are written to.</param>
    /// <param name="hasher">The running hash the copied bytes are appended to.</param>
    /// <param name="maxBytes">The maximum number of bytes this copy is allowed to produce.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The number of bytes copied.</returns>
    /// <exception cref="InvalidDataException">The source yields more than <paramref name="maxBytes"/> bytes.</exception>
    private static async Task<long> CopyToWithHashAsync(
        Stream source,
        Stream destination,
        IncrementalHash hasher,
        long maxBytes,
        CancellationToken cancellationToken
    )
    {
        var buffer = ArrayPool<byte>.Shared.Rent(StreamConstants.CopyBufferSize);
        long total = 0;

        try
        {
            while (true)
            {
                var read = await source
                    .ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)
                    .ConfigureAwait(false);

                if (read is 0)
                {
                    return total;
                }

                total += read;

                if (total > maxBytes)
                {
                    throw new InvalidDataException(
                        "Decompressed data exceeds the size declared in the manifest."
                    );
                }

                hasher.AppendData(buffer.AsSpan(0, read));
                await destination
                    .WriteAsync(buffer.AsMemory(0, read), cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer.AsSpan(0, buffer.Length));
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
