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
}
