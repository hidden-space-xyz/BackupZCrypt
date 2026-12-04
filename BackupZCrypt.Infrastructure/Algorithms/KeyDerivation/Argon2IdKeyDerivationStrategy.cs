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
    /// Derives a key of the requested size from a password and salt using Argon2id.
    /// </summary>
    /// <param name="password">The password to derive the key from.</param>
    /// <param name="salt">The salt that makes the derivation unique per backup.</param>
    /// <param name="keySize">The desired key length in bits.</param>
    /// <returns>The derived key, <paramref name="keySize"/> bits in length.</returns>
    /// <exception cref="CryptographicException">Key derivation fails.</exception>
    public byte[] DeriveKey(string password, byte[] salt, int keySize)
    {
        var key = new byte[keySize / 8];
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
            return key;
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
