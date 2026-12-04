namespace BackupZCrypt.Domain.Algorithms;

/// <summary>
/// Encrypts and decrypts individual chunks, and the manifest, using a specific AEAD cipher.
/// </summary>
public interface IEncryptionAlgorithmStrategy : IAlgorithmStrategy<EncryptionAlgorithm>
{
    /// <summary>
    /// Encrypts a chunk straight into the buffer it is stored in, as the ciphertext followed by the
    /// authentication tag.
    /// </summary>
    /// <param name="plaintext">The chunk data to encrypt.</param>
    /// <param name="key">The symmetric encryption key.</param>
    /// <param name="nonce">The nonce for this chunk, of the cipher's nonce size and never used before with the key.</param>
    /// <param name="associatedData">The additional authenticated data bound to the ciphertext.</param>
    /// <param name="destination">
    /// The buffer that receives the ciphertext and its tag: exactly as long as the plaintext plus the
    /// authentication tag. It is zeroed if encryption fails.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="destination"/> is not exactly that long, or <paramref name="key"/> or
    /// <paramref name="nonce"/> does not have the size the cipher requires.
    /// </exception>
    public void EncryptChunk(
        ReadOnlySpan<byte> plaintext,
        byte[] key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> associatedData,
        Span<byte> destination
    );

    /// <summary>
    /// Verifies the authentication tag and decrypts a chunk.
    /// </summary>
    /// <param name="ciphertext">The ciphertext with its appended authentication tag.</param>
    /// <param name="key">The symmetric encryption key.</param>
    /// <param name="nonce">The nonce that was used to encrypt the chunk.</param>
    /// <param name="associatedData">The additional authenticated data that was bound to the ciphertext.</param>
    /// <returns>The recovered plaintext.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="key"/> or <paramref name="nonce"/> does not have the size the cipher requires.
    /// </exception>
    /// <exception cref="System.Security.Cryptography.CryptographicException">
    /// The ciphertext is shorter than the authentication tag, or tag verification fails because the
    /// ciphertext, nonce, or associated data was tampered with or the key is wrong.
    /// </exception>
    public byte[] DecryptChunk(
        ReadOnlySpan<byte> ciphertext,
        byte[] key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> associatedData
    );
}
