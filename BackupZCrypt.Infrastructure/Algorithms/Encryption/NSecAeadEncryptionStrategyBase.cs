using System.Security.Cryptography;

using BackupZCrypt.Domain.Algorithms;

using AeadAlgorithm = NSec.Cryptography.AeadAlgorithm;
using Key = NSec.Cryptography.Key;
using KeyBlobFormat = NSec.Cryptography.KeyBlobFormat;

namespace BackupZCrypt.Infrastructure.Algorithms.Encryption;

/// <summary>
/// Base class for AEAD encryption strategies backed by a libsodium cipher through NSec. Handles the
/// shared flow: the raw key is imported into a key object that wipes its copy when disposed, the
/// ciphertext and its appended authentication tag are produced directly into the caller's buffer,
/// that buffer is zeroed if the cipher throws, and the recovered plaintext is zeroed whenever
/// authentication fails. Derived types only name the cipher through <see cref="Algorithm"/>.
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
    /// Encrypts a single chunk with the derived type's cipher, writing the ciphertext with the
    /// authentication tag appended into <paramref name="destination"/>.
    /// </summary>
    /// <param name="plaintext">The chunk to encrypt.</param>
    /// <param name="key">The encryption key, exactly as long as the cipher's key.</param>
    /// <param name="nonce">The unique per-chunk nonce, exactly as long as the cipher's nonce.</param>
    /// <param name="associatedData">The additional authenticated data bound to the ciphertext but not encrypted.</param>
    /// <param name="destination">The buffer that receives the ciphertext followed by the authentication tag.</param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="destination"/> is not exactly as long as the plaintext plus the tag, or
    /// <paramref name="key"/> or <paramref name="nonce"/> does not have the size the cipher requires.
    /// </exception>
    public void EncryptChunk(
        ReadOnlySpan<byte> plaintext,
        byte[] key,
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

        using var aeadKey = ImportKey(algorithm, key);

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
    /// cipher. On any failure the plaintext buffer is zeroed before the exception propagates.
    /// </summary>
    /// <param name="ciphertext">The ciphertext with the authentication tag appended.</param>
    /// <param name="key">The encryption key, exactly as long as the cipher's key.</param>
    /// <param name="nonce">The nonce used during encryption, exactly as long as the cipher's nonce.</param>
    /// <param name="associatedData">The additional authenticated data supplied during encryption.</param>
    /// <returns>The recovered plaintext.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="key"/> or <paramref name="nonce"/> does not have the size the cipher requires.
    /// </exception>
    /// <exception cref="CryptographicException">
    /// The ciphertext is shorter than the tag, or authentication fails (tampering or wrong key).
    /// </exception>
    public byte[] DecryptChunk(
        ReadOnlySpan<byte> ciphertext,
        byte[] key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> associatedData
    )
    {
        var algorithm = this.Algorithm;

        if (nonce.Length != algorithm.NonceSize)
        {
            throw new ArgumentException("The nonce does not have the size the cipher requires.", nameof(nonce));
        }

        using var aeadKey = ImportKey(algorithm, key);

        if (ciphertext.Length < algorithm.TagSize)
        {
            throw new CryptographicException("The ciphertext is too short to hold an authentication tag.");
        }

        var plaintext = new byte[ciphertext.Length - algorithm.TagSize];

        try
        {
            if (!algorithm.Decrypt(aeadKey, nonce, associatedData, ciphertext, plaintext))
            {
                throw new CryptographicException(
                    "The ciphertext failed authentication: it was tampered with or the key is wrong."
                );
            }

            return plaintext;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw;
        }
    }

    /// <summary>
    /// Imports a raw key for the cipher into a key object, which holds its own copy of the key and
    /// wipes it when disposed.
    /// </summary>
    /// <param name="algorithm">The cipher the key is for.</param>
    /// <param name="key">The raw key bytes.</param>
    /// <returns>The imported key, owned by the caller.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="key"/> does not have the size the cipher requires.</exception>
    private static Key ImportKey(AeadAlgorithm algorithm, byte[] key)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (key.Length != algorithm.KeySize)
        {
            throw new ArgumentException("The key does not have the size the cipher requires.", nameof(key));
        }

        return Key.Import(algorithm, key, KeyBlobFormat.RawSymmetricKey);
    }
}
