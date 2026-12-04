using System.Security.Cryptography;

using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.Domain.Archive;

/// <summary>
/// The stored form of a chunk: the byte layout its content is sealed into and opened from, and the
/// keyed file name it is stored under. Centralized here so every path that seals, opens, or names
/// chunks (backup, restore, verify, and the benchmark, all through the engine's chunk sealer and
/// store) shares one identical layout and cannot silently diverge.
/// </summary>
/// <remarks>
/// A stored chunk is <c>nonce ‖ ciphertext ‖ tag</c>. The nonce is drawn at random for every sealing
/// and stored in front of the ciphertext, so its uniqueness never depends on what is encrypted:
/// sealing the same chunk again never repeats a nonce under the same key, even when a compressor
/// produces different bytes for it than it did before. The chunk's content hash is the associated
/// data, so stored bytes only authenticate as the chunk the manifest names.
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
    /// Seals the content of a chunk under a freshly generated nonce.
    /// </summary>
    /// <remarks>
    /// The nonce is generated and the content encrypted straight into the returned buffer, which the
    /// caller owns.
    /// </remarks>
    /// <param name="content">The bytes to encrypt: the chunk, or its compressed form.</param>
    /// <param name="chunkHash">The SHA-256 content hash of the chunk, bound in as associated data.</param>
    /// <param name="encryptionKey">The chunk encryption sub-key.</param>
    /// <param name="encryption">The cipher the archive's chunks are encrypted with.</param>
    /// <returns>The stored chunk: the nonce followed by the ciphertext and its tag.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The cipher implements no defined algorithm.</exception>
    public static byte[] Seal(
        ReadOnlySpan<byte> content,
        byte[] chunkHash,
        byte[] encryptionKey,
        IEncryptionAlgorithmStrategy encryption
    )
    {
        ArgumentNullException.ThrowIfNull(chunkHash);
        ArgumentNullException.ThrowIfNull(encryptionKey);
        ArgumentNullException.ThrowIfNull(encryption);

        var nonceSize = EncryptionConstants.GetNonceSize(encryption.Id);
        var storedChunk = new byte[checked(content.Length + GetSealOverhead(encryption.Id))];
        var nonce = storedChunk.AsSpan(0, nonceSize);
        RandomNumberGenerator.Fill(nonce);

        encryption.EncryptChunk(
            content,
            encryptionKey,
            nonce,
            chunkHash,
            storedChunk.AsSpan(nonceSize)
        );

        return storedChunk;
    }

    /// <summary>
    /// Authenticates and decrypts a stored chunk under the nonce it carries.
    /// </summary>
    /// <param name="storedChunk">The stored chunk: the nonce followed by the ciphertext and its tag.</param>
    /// <param name="chunkHash">The SHA-256 content hash the manifest records for the chunk.</param>
    /// <param name="encryptionKey">The chunk encryption sub-key.</param>
    /// <param name="encryption">The cipher the archive's chunks are encrypted with.</param>
    /// <returns>The content that was sealed, which the caller owns and must zero.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The cipher implements no defined algorithm.</exception>
    /// <exception cref="CryptographicException">
    /// The stored chunk is too short to hold a nonce and a tag, or it fails authentication because
    /// it was tampered with, belongs to another chunk, or the key is wrong.
    /// </exception>
    public static byte[] Open(
        ReadOnlySpan<byte> storedChunk,
        byte[] chunkHash,
        byte[] encryptionKey,
        IEncryptionAlgorithmStrategy encryption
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

        return encryption.DecryptChunk(
            storedChunk[nonceSize..],
            encryptionKey,
            storedChunk[..nonceSize],
            chunkHash
        );
    }

    /// <summary>
    /// Computes a chunk's on-disk file name: the lowercase hex of <c>HMAC-SHA256(namingKey, chunkHash)</c>
    /// followed by <see cref="BackupConstants.AppFileExtension"/>, the shape
    /// <see cref="BackupLayout.IsChunkFileName"/> recognizes.
    /// </summary>
    /// <remarks>
    /// Keying the name keeps the content hashes off disk, so someone reading the chunks directory
    /// cannot test whether a known file is part of the backup. The intermediate HMAC is zeroed.
    /// </remarks>
    /// <param name="namingKey">The chunk-naming sub-key.</param>
    /// <param name="chunkHash">The SHA-256 content hash of the chunk.</param>
    /// <returns>The chunk file name with its extension.</returns>
    public static string ComputeChunkFileName(byte[] namingKey, byte[] chunkHash)
    {
        var hmac = HMACSHA256.HashData(namingKey, chunkHash);
        try
        {
            return Convert.ToHexStringLower(hmac) + BackupConstants.AppFileExtension;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(hmac);
        }
    }
}
