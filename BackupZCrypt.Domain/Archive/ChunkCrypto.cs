using System.Security.Cryptography;

using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.Domain.Archive;

/// <summary>
/// The stored form of a chunk: the byte layout its content is sealed into and opened from.
/// Centralized here so every path that seals or opens chunks (backup, restore, verify, and the
/// benchmark, all through the engine's chunk sealer and store) shares one identical layout and cannot
/// silently diverge.
/// </summary>
/// <remarks>
/// A stored chunk is <c>nonce ‖ ciphertext ‖ tag</c>, written into a pack file at the location the
/// manifest records for it. The nonce is drawn at random for every sealing and stored in front of the
/// ciphertext, so its uniqueness never depends on what is encrypted: sealing the same chunk again
/// never repeats a nonce under the same key, even when a compressor produces different bytes for it
/// than it did before. The keyed hash that identifies the chunk is the associated data, so stored
/// bytes only authenticate as the chunk the manifest names, wherever in a pack they are found. Both
/// directions work on buffers the caller provides, so the engine can seal and open chunks in pooled
/// memory it wipes.
/// </remarks>
public static class ChunkCrypto
{
    /// <summary>
    /// Gets the number of bytes a stored chunk holds besides its sealed content: the nonce in front of
    /// it and the authentication tag behind it, whose sizes the cipher defines.
    /// </summary>
    /// <param name="algorithm">The cipher the archive's chunks are encrypted with.</param>
    /// <returns>The nonce size plus the tag size of the cipher, in bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="algorithm"/> is not a defined cipher.</exception>
    public static int GetSealOverhead(EncryptionAlgorithm algorithm)
    {
        return EncryptionConstants.GetNonceSize(algorithm) + EncryptionConstants.GetTagSize(algorithm);
    }

    /// <summary>
    /// Seals the content of a chunk under a freshly generated nonce, straight into the buffer it is
    /// stored from.
    /// </summary>
    /// <param name="content">The bytes to encrypt: the chunk, or its compressed form.</param>
    /// <param name="chunkHash">The keyed hash that identifies the chunk, bound in as associated data.</param>
    /// <param name="encryptionKey">The chunk encryption sub-key.</param>
    /// <param name="encryption">The cipher the archive's chunks are encrypted with.</param>
    /// <param name="destination">
    /// The buffer that receives the stored chunk, the nonce followed by the ciphertext and its tag:
    /// exactly as long as the content plus <see cref="GetSealOverhead"/>.
    /// </param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="destination"/> does not have the stored chunk's length.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The cipher implements no defined algorithm.</exception>
    public static void Seal(
        ReadOnlySpan<byte> content,
        byte[] chunkHash,
        IEncryptionKey encryptionKey,
        IEncryptionAlgorithmStrategy encryption,
        Span<byte> destination
    )
    {
        ArgumentNullException.ThrowIfNull(chunkHash);
        ArgumentNullException.ThrowIfNull(encryptionKey);
        ArgumentNullException.ThrowIfNull(encryption);

        if (destination.Length != (long)content.Length + GetSealOverhead(encryption.Id))
        {
            throw new ArgumentException(
                "The destination must be exactly as long as the content plus the nonce and the tag.",
                nameof(destination)
            );
        }

        var nonceSize = EncryptionConstants.GetNonceSize(encryption.Id);
        var nonce = destination[..nonceSize];
        RandomNumberGenerator.Fill(nonce);

        encryption.EncryptChunk(content, encryptionKey, nonce, chunkHash, destination[nonceSize..]);
    }

    /// <summary>
    /// Returns the length of the content a stored chunk of the given length opens to.
    /// </summary>
    /// <param name="storedLength">The length of the stored chunk.</param>
    /// <param name="algorithm">The cipher the archive's chunks are encrypted with.</param>
    /// <returns>The content length, or a negative number when the stored chunk cannot hold a nonce and a tag.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="algorithm"/> is not a defined cipher.</exception>
    public static int GetContentLength(int storedLength, EncryptionAlgorithm algorithm)
    {
        return storedLength - GetSealOverhead(algorithm);
    }

    /// <summary>
    /// Authenticates and decrypts a stored chunk under the nonce it carries, straight into a buffer
    /// the caller owns.
    /// </summary>
    /// <param name="storedChunk">The stored chunk: the nonce followed by the ciphertext and its tag.</param>
    /// <param name="chunkHash">The keyed hash the manifest records for the chunk.</param>
    /// <param name="encryptionKey">The chunk encryption sub-key.</param>
    /// <param name="encryption">The cipher the archive's chunks are encrypted with.</param>
    /// <param name="destination">
    /// The buffer that receives the content that was sealed: exactly as long as
    /// <see cref="GetContentLength"/> gives for the stored chunk. It is zeroed if the chunk fails
    /// authentication.
    /// </param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="destination"/> does not have the content's length.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The cipher implements no defined algorithm.</exception>
    /// <exception cref="CryptographicException">
    /// The stored chunk is too short to hold a nonce and a tag, or it fails authentication because
    /// it was tampered with, belongs to another chunk, or the key is wrong.
    /// </exception>
    public static void Open(
        ReadOnlySpan<byte> storedChunk,
        byte[] chunkHash,
        IEncryptionKey encryptionKey,
        IEncryptionAlgorithmStrategy encryption,
        Span<byte> destination
    )
    {
        ArgumentNullException.ThrowIfNull(chunkHash);
        ArgumentNullException.ThrowIfNull(encryptionKey);
        ArgumentNullException.ThrowIfNull(encryption);

        if (storedChunk.Length < GetSealOverhead(encryption.Id))
        {
            throw new CryptographicException("Stored chunk is too short to hold a nonce and a tag.");
        }

        var nonceSize = EncryptionConstants.GetNonceSize(encryption.Id);

        encryption.DecryptChunk(
            storedChunk[nonceSize..],
            encryptionKey,
            storedChunk[..nonceSize],
            chunkHash,
            destination
        );
    }
}
