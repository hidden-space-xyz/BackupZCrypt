using System.Security.Cryptography;
using System.Text;

using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;

using Argon2Parameters = NSec.Cryptography.Argon2Parameters;
using PasswordBasedKeyDerivationAlgorithm = NSec.Cryptography.PasswordBasedKeyDerivationAlgorithm;

namespace BackupZCrypt.Infrastructure.Algorithms.KeyDerivation;

/// <summary>
/// Key-derivation strategy using the memory-hard Argon2id function (libsodium, through NSec), at the
/// memory and iteration costs the archive records and the single lane
/// <see cref="KeyDerivationPolicy.Argon2idParallelism"/> fixes. The UTF-8 password bytes are cleared
/// in a <see langword="finally"/> block, and the derived key is cleared if derivation fails.
/// </summary>
internal sealed class Argon2IdKeyDerivationStrategy : IKeyDerivationAlgorithmStrategy
{
    /// <summary>
    /// Gets the algorithm identifier (<see cref="KeyDerivationAlgorithm.Argon2id"/>) used to select this strategy.
    /// </summary>
    public KeyDerivationAlgorithm Id => KeyDerivationAlgorithm.Argon2id;

    /// <summary>
    /// Derives a key from a password and salt using Argon2id, straight into the caller's buffer.
    /// </summary>
    /// <param name="password">The password to derive the key from.</param>
    /// <param name="salt">The salt that makes the derivation unique per backup.</param>
    /// <param name="parameters">The memory size in kibibytes and the number of passes.</param>
    /// <param name="key">The buffer that receives the derived key, as long as the key to derive.</param>
    /// <exception cref="CryptographicException">Key derivation fails, or libsodium rejects the parameters.</exception>
    public void DeriveKey(string password, byte[] salt, KeyDerivationParameters parameters, Span<byte> key)
    {
        byte[]? passwordBytes = null;
        var completed = false;

        try
        {
            passwordBytes = Encoding.UTF8.GetBytes(password);
            PasswordBasedKeyDerivationAlgorithm
                .Argon2id(
                    new Argon2Parameters
                    {
                        MemorySize = parameters.MemorySize,
                        NumberOfPasses = parameters.Iterations,
                        DegreeOfParallelism = KeyDerivationPolicy.Argon2idParallelism,
                    }
                )
                .DeriveBytes(passwordBytes, salt, key);
            completed = true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new CryptographicException("Failed to derive key with Argon2id.", ex);
        }
        finally
        {
            if (!completed)
            {
                CryptographicOperations.ZeroMemory(key);
            }

            if (passwordBytes is not null)
            {
                CryptographicOperations.ZeroMemory(passwordBytes);
            }
        }
    }
}
