namespace BackupZCrypt.Domain.Algorithms;

/// <summary>
/// Identifies the AEAD cipher used to encrypt chunks and the manifest.
/// </summary>
public enum EncryptionAlgorithm
{
    /// <summary>
    /// AEGIS-256, an authenticated cipher built on the AES round function, with a 256-bit nonce and a
    /// 256-bit authentication tag.
    /// </summary>
    Aegis256 = 0,

    /// <summary>
    /// The XChaCha20 stream cipher with Poly1305 authentication, with a 192-bit nonce and a 128-bit
    /// authentication tag.
    /// </summary>
    XChaCha20Poly1305 = 1,
}
