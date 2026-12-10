using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.Domain.Archive;

/// <summary>
/// Cryptographic sizes of the archive format, which the key schedule, the manifest, the chunk layout,
/// and every cipher implementation agree on: the key and salt sizes every archive shares, and the
/// nonce and authentication tag sizes each cipher defines.
/// </summary>
public static class EncryptionConstants
{
    /// <summary>
    /// The symmetric key size in bits, applied to the password-derived master key and to every HKDF-derived sub-key.
    /// </summary>
    public const int KeySize = 256;

    /// <summary>
    /// The salt size in bytes used for key derivation: the 128 bits RFC 9106 recommends for Argon2id,
    /// which Scrypt receives padded with zero bytes to <see cref="KeyDerivationPolicy.ScryptSaltSize"/>.
    /// </summary>
    public const int SaltSize = 16;

    /// <summary>
    /// The size in bytes of the keyed BLAKE2b-256 hash that identifies a chunk in the manifest and is
    /// bound into its stored bytes as associated data.
    /// </summary>
    public const int ChunkHashSize = 32;

    /// <summary>
    /// Gets the size in bytes of the nonce a cipher seals under, which every stored chunk and the
    /// manifest keep in front of their ciphertext.
    /// </summary>
    /// <remarks>
    /// Every nonce is drawn at random, so each cipher's nonce is long enough that no realistic number
    /// of sealings under one key ever repeats it: 256 bits for AEGIS-256 and 192 bits for
    /// XChaCha20-Poly1305.
    /// </remarks>
    /// <param name="algorithm">The cipher.</param>
    /// <returns>The nonce size in bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="algorithm"/> is not a defined cipher.</exception>
    public static int GetNonceSize(EncryptionAlgorithm algorithm)
    {
        return algorithm switch
        {
            EncryptionAlgorithm.Aegis256 => 32,
            EncryptionAlgorithm.XChaCha20Poly1305 => 24,
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, "Unknown encryption algorithm."),
        };
    }

    /// <summary>
    /// Gets the size in bytes of the authentication tag a cipher appends to its ciphertext: 256 bits
    /// for AEGIS-256 and 128 bits for XChaCha20-Poly1305.
    /// </summary>
    /// <param name="algorithm">The cipher.</param>
    /// <returns>The authentication tag size in bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="algorithm"/> is not a defined cipher.</exception>
    public static int GetTagSize(EncryptionAlgorithm algorithm)
    {
        return algorithm switch
        {
            EncryptionAlgorithm.Aegis256 => 32,
            EncryptionAlgorithm.XChaCha20Poly1305 => 16,
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, "Unknown encryption algorithm."),
        };
    }
}
