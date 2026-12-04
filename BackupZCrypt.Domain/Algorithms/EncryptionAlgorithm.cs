namespace BackupZCrypt.Domain.Algorithms;

/// <summary>
/// Identifies the AEAD cipher used to encrypt chunks and the manifest.
/// </summary>
public enum EncryptionAlgorithm
{
    /// <summary>
    /// AES block cipher in GCM authenticated mode.
    /// </summary>
    Aes = 0,

    /// <summary>
    /// ChaCha20 stream cipher with Poly1305 authentication.
    /// </summary>
    ChaCha20 = 1,
}
