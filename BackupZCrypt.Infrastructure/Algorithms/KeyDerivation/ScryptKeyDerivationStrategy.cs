using System.Security.Cryptography;
using System.Text;

using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;

using PasswordBasedKeyDerivationAlgorithm = NSec.Cryptography.PasswordBasedKeyDerivationAlgorithm;
using ScryptParameters = NSec.Cryptography.ScryptParameters;

namespace BackupZCrypt.Infrastructure.Algorithms.KeyDerivation;

/// <summary>
/// Key-derivation strategy using the memory-hard scrypt function (libsodium, through NSec), with the
/// memory cost the archive records as the cost parameter N, its time cost as the parallelization p,
/// and the block size <see cref="KeyDerivationPolicy.ScryptBlockSize"/> fixes. The UTF-8 password
/// bytes are cleared in a <see langword="finally"/> block, and the derived key is cleared if
/// derivation fails.
/// </summary>
/// <remarks>
/// libsodium takes a scrypt salt of <see cref="KeyDerivationPolicy.ScryptSaltSize"/> bytes, so the
/// master salt is padded with zero bytes to that length. The padding keeps every random bit of the
/// salt, and the result is the scrypt of RFC 7914 over the padded salt, which any implementation
/// reproduces. A salt of any other length than <see cref="EncryptionConstants.SaltSize"/> is
/// rejected, so two different salts never pad to the same bytes.
/// </remarks>
internal sealed class ScryptKeyDerivationStrategy : IKeyDerivationAlgorithmStrategy
{
    /// <summary>
    /// Gets the algorithm identifier (<see cref="KeyDerivationAlgorithm.Scrypt"/>) used to select this strategy.
    /// </summary>
    public KeyDerivationAlgorithm Id => KeyDerivationAlgorithm.Scrypt;

    /// <summary>
    /// Derives a key from a password and salt using scrypt, straight into the caller's buffer.
    /// </summary>
    /// <param name="password">The password to derive the key from.</param>
    /// <param name="salt">The salt that makes the derivation unique per backup.</param>
    /// <param name="parameters">The memory size in kibibytes, which is N, and the parallelization p.</param>
    /// <param name="key">The buffer that receives the derived key, as long as the key to derive.</param>
    /// <exception cref="CryptographicException">
    /// Key derivation fails, the salt is not <see cref="EncryptionConstants.SaltSize"/> bytes long, or
    /// libsodium rejects the parameters.
    /// </exception>
    public void DeriveKey(string password, byte[] salt, KeyDerivationParameters parameters, Span<byte> key)
    {
        byte[]? passwordBytes = null;
        var completed = false;

        try
        {
            if (salt.Length != EncryptionConstants.SaltSize)
            {
                throw new ArgumentException("The salt must be exactly 16 bytes long.", nameof(salt));
            }

            passwordBytes = Encoding.UTF8.GetBytes(password);
            var paddedSalt = new byte[KeyDerivationPolicy.ScryptSaltSize];
            salt.CopyTo(paddedSalt, 0);

            PasswordBasedKeyDerivationAlgorithm
                .Scrypt(
                    new ScryptParameters
                    {
                        Cost = parameters.MemorySize,
                        BlockSize = KeyDerivationPolicy.ScryptBlockSize,
                        Parallelization = parameters.Iterations,
                    }
                )
                .DeriveBytes(passwordBytes, paddedSalt, key);
            completed = true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new CryptographicException("Failed to derive key with scrypt.", ex);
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
