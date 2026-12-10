namespace BackupZCrypt.Domain.Algorithms;

/// <summary>
/// Encrypts and decrypts individual chunks, and the manifest, using a specific AEAD cipher, under
/// keys the strategy itself creates.
/// </summary>
public interface IEncryptionAlgorithmStrategy : IAlgorithmStrategy<EncryptionAlgorithm>
{
    /// <summary>
    /// Expands a key for this cipher from a master key with HKDF-Expand over SHA-256 (RFC 5869),
    /// straight into memory the strategy manages, so the key's bytes never reach the caller.
    /// </summary>
    /// <param name="masterKey">The pseudorandom key to expand, at least 32 bytes long, which stays owned by the caller.</param>
    /// <param name="context">The label binding the key to one purpose.</param>
    /// <returns>The key, owned and disposed of by the caller.</returns>
    /// <exception cref="ArgumentException"><paramref name="masterKey"/> is shorter than 32 bytes.</exception>
    public IEncryptionKey ExpandKey(ReadOnlySpan<byte> masterKey, ReadOnlySpan<byte> context);

    /// <summary>
    /// Encrypts a chunk straight into the buffer it is stored in, as the ciphertext followed by the
    /// authentication tag.
    /// </summary>
    /// <param name="plaintext">The chunk data to encrypt.</param>
    /// <param name="key">The symmetric encryption key, created by this strategy.</param>
    /// <param name="nonce">The nonce for this chunk, of the cipher's nonce size and never used before with the key.</param>
    /// <param name="associatedData">The additional authenticated data bound to the ciphertext.</param>
    /// <param name="destination">
    /// The buffer that receives the ciphertext and its tag: exactly as long as the plaintext plus the
    /// authentication tag. It is zeroed if encryption fails.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="destination"/> is not exactly that long, <paramref name="key"/> was not created
    /// by this strategy, or <paramref name="nonce"/> does not have the size the cipher requires.
    /// </exception>
    /// <exception cref="ObjectDisposedException"><paramref name="key"/> has been disposed of.</exception>
    public void EncryptChunk(
        ReadOnlySpan<byte> plaintext,
        IEncryptionKey key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> associatedData,
        Span<byte> destination
    );

    /// <summary>
    /// Verifies the authentication tag and decrypts a chunk straight into a buffer the caller owns,
    /// so the plaintext lands in memory the caller controls and wipes instead of in a new array.
    /// </summary>
    /// <param name="ciphertext">The ciphertext with its appended authentication tag.</param>
    /// <param name="key">The symmetric encryption key, created by this strategy.</param>
    /// <param name="nonce">The nonce that was used to encrypt the chunk.</param>
    /// <param name="associatedData">The additional authenticated data that was bound to the ciphertext.</param>
    /// <param name="destination">
    /// The buffer that receives the plaintext: exactly as long as the ciphertext less the
    /// authentication tag. It is zeroed if decryption fails, so nothing unauthenticated is left in it.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="destination"/> is not exactly that long, <paramref name="key"/> was not created
    /// by this strategy, or <paramref name="nonce"/> does not have the size the cipher requires.
    /// </exception>
    /// <exception cref="ObjectDisposedException"><paramref name="key"/> has been disposed of.</exception>
    /// <exception cref="System.Security.Cryptography.CryptographicException">
    /// The ciphertext is shorter than the authentication tag, or tag verification fails because the
    /// ciphertext, nonce, or associated data was tampered with or the key is wrong.
    /// </exception>
    public void DecryptChunk(
        ReadOnlySpan<byte> ciphertext,
        IEncryptionKey key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> associatedData,
        Span<byte> destination
    );
}
