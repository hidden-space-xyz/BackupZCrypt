using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Test.Common;

/// <summary>
/// Test conveniences over <see cref="IEncryptionAlgorithmStrategy"/> and <see cref="ChunkCrypto"/>, whose
/// production callers encrypt and decrypt straight into buffers they own.
/// </summary>
internal static class EncryptionStrategyExtensions
{
    /// <summary>
    /// Encrypts into a new buffer of exactly the length the cipher produces: the ciphertext followed
    /// by the authentication tag.
    /// </summary>
    /// <param name="cipher">The cipher to encrypt with.</param>
    /// <param name="plaintext">The data to encrypt.</param>
    /// <param name="key">The symmetric encryption key, created by the cipher.</param>
    /// <param name="nonce">The nonce of the encryption.</param>
    /// <param name="associatedData">The additional authenticated data bound to the ciphertext.</param>
    /// <returns>The ciphertext with its appended authentication tag.</returns>
    public static byte[] EncryptToArray(
        this IEncryptionAlgorithmStrategy cipher,
        ReadOnlySpan<byte> plaintext,
        IEncryptionKey key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> associatedData
    )
    {
        var ciphertext = new byte[plaintext.Length + EncryptionConstants.GetTagSize(cipher.Id)];
        cipher.EncryptChunk(plaintext, key, nonce, associatedData, ciphertext);
        return ciphertext;
    }

    /// <summary>
    /// Verifies and decrypts into a new buffer of exactly the plaintext's length.
    /// </summary>
    /// <param name="cipher">The cipher to decrypt with.</param>
    /// <param name="ciphertext">The ciphertext with its appended authentication tag.</param>
    /// <param name="key">The symmetric encryption key, created by the cipher.</param>
    /// <param name="nonce">The nonce the data was encrypted under.</param>
    /// <param name="associatedData">The additional authenticated data bound to the ciphertext.</param>
    /// <returns>The plaintext.</returns>
    public static byte[] DecryptToArray(
        this IEncryptionAlgorithmStrategy cipher,
        ReadOnlySpan<byte> ciphertext,
        IEncryptionKey key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> associatedData
    )
    {
        var plaintext = new byte[Math.Max(ciphertext.Length - EncryptionConstants.GetTagSize(cipher.Id), 0)];
        cipher.DecryptChunk(ciphertext, key, nonce, associatedData, plaintext);
        return plaintext;
    }

    /// <summary>
    /// Seals chunk content into a new buffer of exactly the stored chunk's length.
    /// </summary>
    /// <param name="cipher">The cipher the chunk is sealed with.</param>
    /// <param name="content">The content to seal.</param>
    /// <param name="chunkHash">The chunk hash bound in as associated data.</param>
    /// <param name="key">The chunk encryption key.</param>
    /// <returns>The stored chunk.</returns>
    public static byte[] SealToArray(
        this IEncryptionAlgorithmStrategy cipher,
        ReadOnlySpan<byte> content,
        byte[] chunkHash,
        IEncryptionKey key
    )
    {
        var stored = new byte[content.Length + ChunkCrypto.GetSealOverhead(cipher.Id)];
        ChunkCrypto.Seal(content, chunkHash, key, cipher, stored);
        return stored;
    }

    /// <summary>
    /// Opens a stored chunk into a new buffer of exactly the content's length.
    /// </summary>
    /// <param name="cipher">The cipher the chunk was sealed with.</param>
    /// <param name="storedChunk">The stored chunk.</param>
    /// <param name="chunkHash">The chunk hash bound in as associated data.</param>
    /// <param name="key">The chunk encryption key.</param>
    /// <returns>The content that was sealed.</returns>
    public static byte[] OpenToArray(
        this IEncryptionAlgorithmStrategy cipher,
        ReadOnlySpan<byte> storedChunk,
        byte[] chunkHash,
        IEncryptionKey key
    )
    {
        var content = new byte[Math.Max(ChunkCrypto.GetContentLength(storedChunk.Length, cipher.Id), 0)];
        ChunkCrypto.Open(storedChunk, chunkHash, key, cipher, content);
        return content;
    }
}
