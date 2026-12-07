namespace BackupZCrypt.Domain.Algorithms;

/// <summary>
/// Derives a symmetric key from a password and salt using a specific key derivation function.
/// </summary>
public interface IKeyDerivationAlgorithmStrategy : IAlgorithmStrategy<KeyDerivationAlgorithm>
{
    /// <summary>
    /// Derives a key from the given password and salt at the given cost into a buffer the caller
    /// owns, so the key lands in memory the caller controls and wipes instead of in a new array.
    /// </summary>
    /// <param name="password">The user-supplied password.</param>
    /// <param name="salt">The salt that makes the derivation unique.</param>
    /// <param name="parameters">The memory, iteration, and parallelism costs of the derivation.</param>
    /// <param name="key">
    /// The buffer that receives the derived key, exactly as long as the key to derive. It is zeroed
    /// if derivation fails.
    /// </param>
    /// <exception cref="System.Security.Cryptography.CryptographicException">
    /// Key derivation fails, including when the function does not accept <paramref name="parameters"/>.
    /// </exception>
    public void DeriveKey(string password, byte[] salt, KeyDerivationParameters parameters, Span<byte> key);
}
