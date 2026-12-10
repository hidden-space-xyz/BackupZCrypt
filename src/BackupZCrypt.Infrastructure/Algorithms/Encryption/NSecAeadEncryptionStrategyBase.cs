using System.Security.Cryptography;

using BackupZCrypt.Domain.Algorithms;

using AeadAlgorithm = NSec.Cryptography.AeadAlgorithm;
using Key = NSec.Cryptography.Key;
using NSecKeyDerivationAlgorithm = NSec.Cryptography.KeyDerivationAlgorithm;

namespace BackupZCrypt.Infrastructure.Algorithms.Encryption;

/// <summary>
/// Base class for AEAD encryption strategies backed by a libsodium cipher through NSec. Handles the
/// shared flow: keys are expanded with HKDF-SHA256 straight into libsodium-held memory and never
/// exported, the ciphertext and its appended authentication tag are produced directly into the
/// caller's buffer, that buffer is zeroed if the cipher throws, and the recovered plaintext is
/// zeroed whenever authentication fails. Derived types only name the cipher through
/// <see cref="Algorithm"/>.
/// </summary>
internal abstract class NSecAeadEncryptionStrategyBase : IEncryptionAlgorithmStrategy
{
    /// <summary>
    /// Gets the algorithm identifier used to select the concrete strategy.
    /// </summary>
    public abstract EncryptionAlgorithm Id { get; }

    /// <summary>
    /// Gets the NSec cipher that implements <see cref="Id"/>.
    /// </summary>
    protected abstract AeadAlgorithm Algorithm { get; }

    /// <summary>
    /// Expands a key for the derived type's cipher from a master key with HKDF-Expand over SHA-256,
    /// writing it straight into memory libsodium allocates for a key that cannot be exported.
    /// </summary>
    /// <param name="masterKey">The pseudorandom key to expand, at least 32 bytes long.</param>
    /// <param name="context">The label binding the key to one purpose.</param>
    /// <returns>The key, owned and disposed of by the caller.</returns>
    /// <exception cref="ArgumentException"><paramref name="masterKey"/> is shorter than 32 bytes.</exception>
    public IEncryptionKey ExpandKey(ReadOnlySpan<byte> masterKey, ReadOnlySpan<byte> context)
    {
        return new NSecEncryptionKey(
            this.Id,
            NSecKeyDerivationAlgorithm.HkdfSha256.ExpandKey(masterKey, context, this.Algorithm)
        );
    }

    /// <summary>
    /// Encrypts a single chunk with the derived type's cipher, writing the ciphertext with the
    /// authentication tag appended into <paramref name="destination"/>.
    /// </summary>
    /// <param name="plaintext">The chunk to encrypt.</param>
    /// <param name="key">The encryption key, created by this strategy.</param>
    /// <param name="nonce">The unique per-chunk nonce, exactly as long as the cipher's nonce.</param>
    /// <param name="associatedData">The additional authenticated data bound to the ciphertext but not encrypted.</param>
    /// <param name="destination">The buffer that receives the ciphertext followed by the authentication tag.</param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="destination"/> is not exactly as long as the plaintext plus the tag,
    /// <paramref name="key"/> was not created by this strategy, or <paramref name="nonce"/> does not
    /// have the size the cipher requires.
    /// </exception>
    /// <exception cref="ObjectDisposedException"><paramref name="key"/> has been disposed of.</exception>
    public void EncryptChunk(
        ReadOnlySpan<byte> plaintext,
        IEncryptionKey key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> associatedData,
        Span<byte> destination
    )
    {
        var algorithm = this.Algorithm;

        if (destination.Length - algorithm.TagSize != plaintext.Length)
        {
            throw new ArgumentException(
                "The destination must be exactly as long as the plaintext plus the authentication tag.",
                nameof(destination)
            );
        }

        var aeadKey = this.GetKey(key);

        try
        {
            algorithm.Encrypt(aeadKey, nonce, associatedData, plaintext, destination);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(destination);
            throw;
        }
    }

    /// <summary>
    /// Verifies the appended authentication tag and decrypts a single chunk with the derived type's
    /// cipher straight into the caller's buffer. On any failure the buffer is zeroed before the
    /// exception propagates.
    /// </summary>
    /// <param name="ciphertext">The ciphertext with the authentication tag appended.</param>
    /// <param name="key">The encryption key, created by this strategy.</param>
    /// <param name="nonce">The nonce used during encryption, exactly as long as the cipher's nonce.</param>
    /// <param name="associatedData">The additional authenticated data supplied during encryption.</param>
    /// <param name="destination">The buffer that receives the plaintext, exactly as long as the ciphertext less the tag.</param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="destination"/> does not have the plaintext's length, <paramref name="key"/> was
    /// not created by this strategy, or <paramref name="nonce"/> does not have the size the cipher
    /// requires.
    /// </exception>
    /// <exception cref="ObjectDisposedException"><paramref name="key"/> has been disposed of.</exception>
    /// <exception cref="CryptographicException">
    /// The ciphertext is shorter than the tag, or authentication fails (tampering or wrong key).
    /// </exception>
    public void DecryptChunk(
        ReadOnlySpan<byte> ciphertext,
        IEncryptionKey key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> associatedData,
        Span<byte> destination
    )
    {
        var algorithm = this.Algorithm;

        if (nonce.Length != algorithm.NonceSize)
        {
            throw new ArgumentException("The nonce does not have the size the cipher requires.", nameof(nonce));
        }

        var aeadKey = this.GetKey(key);

        if (ciphertext.Length < algorithm.TagSize)
        {
            throw new CryptographicException("The ciphertext is too short to hold an authentication tag.");
        }

        if (destination.Length != ciphertext.Length - algorithm.TagSize)
        {
            throw new ArgumentException(
                "The destination must be exactly as long as the ciphertext less the authentication tag.",
                nameof(destination)
            );
        }

        try
        {
            if (!algorithm.Decrypt(aeadKey, nonce, associatedData, ciphertext, destination))
            {
                throw new CryptographicException(
                    "The ciphertext failed authentication: it was tampered with or the key is wrong."
                );
            }
        }
        catch
        {
            CryptographicOperations.ZeroMemory(destination);
            throw;
        }
    }

    /// <summary>
    /// Returns the NSec key behind a key this strategy created.
    /// </summary>
    /// <param name="key">The key to unwrap.</param>
    /// <returns>The NSec key the cipher encrypts and decrypts with.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="key"/> was not created by this strategy.</exception>
    private Key GetKey(IEncryptionKey key)
    {
        ArgumentNullException.ThrowIfNull(key);

        return key is NSecEncryptionKey nsecKey && nsecKey.Algorithm == this.Id
            ? nsecKey.Key
            : throw new ArgumentException("The key was not created for this cipher.", nameof(key));
    }
}
