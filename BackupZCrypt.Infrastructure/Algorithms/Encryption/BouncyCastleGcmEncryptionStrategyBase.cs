using System.Security.Cryptography;

using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;

using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

namespace BackupZCrypt.Infrastructure.Algorithms.Encryption;

/// <summary>
/// Base class for AEAD encryption strategies backed by BouncyCastle GCM block ciphers
/// (used for block algorithms the platform does not provide natively, for example Twofish,
/// Serpent, Camellia). Handles the shared GCM encrypt/decrypt flow with the authentication
/// tag appended to the ciphertext, reading the input and writing the output in place rather than
/// through copies, and zeroes the output buffer on failure; derived types supply the concrete
/// cipher via <see cref="CreateCipher"/>.
/// </summary>
internal abstract class BouncyCastleGcmEncryptionStrategyBase : IEncryptionAlgorithmStrategy
{
    /// <summary>
    /// The GCM authentication tag length in bits (128). BouncyCastle's <see cref="AeadParameters"/>
    /// expects the MAC size in bits, unlike the platform primitives that take it in bytes.
    /// </summary>
    private const int MacSize = EncryptionConstants.MacSize;

    /// <summary>
    /// Gets the algorithm identifier used to select the concrete strategy.
    /// </summary>
    public abstract EncryptionAlgorithm Id { get; }

    /// <summary>
    /// Encrypts a single chunk with the derived type's GCM cipher, writing the ciphertext with the
    /// authentication tag appended into <paramref name="destination"/>.
    /// </summary>
    /// <param name="plaintext">The chunk to encrypt.</param>
    /// <param name="key">The encryption key.</param>
    /// <param name="nonce">The unique per-chunk nonce.</param>
    /// <param name="associatedData">The additional authenticated data bound to the ciphertext but not encrypted.</param>
    /// <param name="destination">The buffer that receives the ciphertext followed by the authentication tag.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="destination"/> is not exactly as long as the plaintext plus the tag.
    /// </exception>
    public void EncryptChunk(
        ReadOnlySpan<byte> plaintext,
        byte[] key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> associatedData,
        Span<byte> destination
    )
    {
        if (destination.Length - EncryptionConstants.TagSize != plaintext.Length)
        {
            throw new ArgumentException(
                "The destination must be exactly as long as the plaintext plus the authentication tag.",
                nameof(destination)
            );
        }

        try
        {
            var cipher = CreateInitializedCipher(forEncryption: true, key, nonce, associatedData);
            var written = cipher.ProcessBytes(plaintext, destination);
            _ = cipher.DoFinal(destination[written..]);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(destination);
            throw;
        }
    }

    /// <summary>
    /// Verifies the appended authentication tag and decrypts a single chunk with the derived
    /// type's GCM cipher. On any failure the output buffer is zeroed before the exception propagates.
    /// </summary>
    /// <param name="ciphertext">The ciphertext with the authentication tag appended.</param>
    /// <param name="key">The encryption key.</param>
    /// <param name="nonce">The nonce used during encryption.</param>
    /// <param name="associatedData">The additional authenticated data supplied during encryption.</param>
    /// <returns>The recovered plaintext.</returns>
    /// <exception cref="CryptographicException">
    /// The ciphertext is shorter than the tag, or authentication or decryption fails, such as on
    /// tampering or a wrong key (a BouncyCastle <c>InvalidCipherTextException</c> is wrapped as a
    /// <see cref="CryptographicException"/>).
    /// </exception>
    public byte[] DecryptChunk(
        ReadOnlySpan<byte> ciphertext,
        byte[] key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> associatedData
    )
    {
        if (ciphertext.Length < EncryptionConstants.TagSize)
        {
            throw new CryptographicException();
        }

        var plaintext = new byte[ciphertext.Length - EncryptionConstants.TagSize];

        try
        {
            var cipher = CreateInitializedCipher(forEncryption: false, key, nonce, associatedData);
            var written = cipher.ProcessBytes(ciphertext, plaintext);
            _ = cipher.DoFinal(plaintext.AsSpan(written));

            return plaintext;
        }
        catch (InvalidCipherTextException ex)
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw new CryptographicException(ex.Message, ex);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw;
        }
    }

    /// <summary>
    /// Creates a fresh, uninitialized AEAD GCM cipher instance for the concrete algorithm.
    /// A new instance is returned per call so encryption and decryption never share cipher state.
    /// </summary>
    /// <returns>The GCM-mode AEAD cipher to use for the current operation.</returns>
    protected abstract IAeadCipher CreateCipher();

    /// <summary>
    /// Creates the concrete cipher, initializes it for one encryption or decryption, and feeds it the
    /// associated data.
    /// </summary>
    /// <remarks>
    /// The associated data is read straight from the caller's span rather than copied into the
    /// cipher parameters, so no copy of it, such as a chunk's content hash, outlives the call.
    /// </remarks>
    /// <param name="forEncryption"><see langword="true"/> to encrypt; <see langword="false"/> to decrypt.</param>
    /// <param name="key">The encryption key.</param>
    /// <param name="nonce">The nonce of the operation.</param>
    /// <param name="associatedData">The additional authenticated data of the operation.</param>
    /// <returns>The initialized cipher.</returns>
    private IAeadCipher CreateInitializedCipher(
        bool forEncryption,
        byte[] key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> associatedData
    )
    {
        var cipher = CreateCipher();
        cipher.Init(forEncryption, new AeadParameters(new KeyParameter(key), MacSize, nonce.ToArray()));
        cipher.ProcessAadBytes(associatedData);

        return cipher;
    }
}
