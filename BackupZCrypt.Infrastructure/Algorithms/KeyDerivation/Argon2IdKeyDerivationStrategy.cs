using System.Security.Cryptography;
using System.Text;

using BackupZCrypt.Domain.Algorithms;

using Argon2Parameters = NSec.Cryptography.Argon2Parameters;
using PasswordBasedKeyDerivationAlgorithm = NSec.Cryptography.PasswordBasedKeyDerivationAlgorithm;

namespace BackupZCrypt.Infrastructure.Algorithms.KeyDerivation;

/// <summary>
/// Key-derivation strategy using the memory-hard Argon2id function (libsodium, through NSec), tuned
/// with fixed memory, iteration, and parallelism cost parameters. The UTF-8 password bytes are
/// cleared in a <see langword="finally"/> block, and the derived key is cleared if derivation fails.
/// </summary>
internal sealed class Argon2IdKeyDerivationStrategy : IKeyDerivationAlgorithmStrategy
{
    /// <summary>
    /// The Argon2id memory cost in kibibytes (262144 KiB, or 256 MiB). A large working set is what
    /// denies an attacker cheap massively parallel guessing on GPUs or custom hardware.
    /// </summary>
    private const long MemoryCost = 262144;

    /// <summary>
    /// The Argon2id time cost: the number of passes made over the memory block.
    /// </summary>
    private const long Iterations = 4;

    /// <summary>
    /// The number of Argon2id lanes. libsodium computes a single lane and accepts no other value.
    /// </summary>
    private const int Parallelism = 1;

    /// <summary>
    /// Gets the algorithm identifier (<see cref="KeyDerivationAlgorithm.Argon2id"/>) used to select this strategy.
    /// </summary>
    public KeyDerivationAlgorithm Id => KeyDerivationAlgorithm.Argon2id;

    /// <summary>
    /// Derives a key from a password and salt using Argon2id, straight into the caller's buffer.
    /// </summary>
    /// <param name="password">The password to derive the key from.</param>
    /// <param name="salt">The salt that makes the derivation unique per backup.</param>
    /// <param name="key">The buffer that receives the derived key, as long as the key to derive.</param>
    /// <exception cref="CryptographicException">Key derivation fails.</exception>
    public void DeriveKey(string password, byte[] salt, Span<byte> key)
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
                        MemorySize = MemoryCost,
                        NumberOfPasses = Iterations,
                        DegreeOfParallelism = Parallelism,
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
