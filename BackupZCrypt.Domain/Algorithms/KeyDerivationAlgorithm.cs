namespace BackupZCrypt.Domain.Algorithms;

/// <summary>
/// Identifies the password-based key derivation function used to derive the master key.
/// </summary>
public enum KeyDerivationAlgorithm
{
    /// <summary>
    /// Argon2id, a memory-hard function resistant to GPU and side-channel attacks.
    /// </summary>
    Argon2id = 0,

    /// <summary>
    /// Scrypt, a memory-hard function built on the Salsa20/8 core whose memory access order depends on
    /// the password.
    /// </summary>
    Scrypt = 1,
}
