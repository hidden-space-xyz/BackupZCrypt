using System.Text;

using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.Test.Common;

/// <summary>
/// A key derivation strategy that stands in for Argon2id in unit tests: it derives a key from the
/// password alone, instantly and deterministically, and records every password it is asked for.
/// </summary>
internal sealed class RecordingKeyDerivationStrategy : IKeyDerivationAlgorithmStrategy
{
    /// <summary>
    /// Gets the algorithm the strategy stands in for.
    /// </summary>
    public KeyDerivationAlgorithm Id => KeyDerivationAlgorithm.Argon2id;

    /// <summary>
    /// Gets every password the strategy was asked to derive a key from, in order.
    /// </summary>
    public List<string> Passwords { get; } = [];

    /// <summary>
    /// Gets the cost parameters of every derivation the strategy was asked for, in order.
    /// </summary>
    public List<KeyDerivationParameters> Parameters { get; } = [];

    /// <summary>
    /// Returns the key the strategy derives from a password.
    /// </summary>
    /// <param name="password">The password.</param>
    /// <param name="keySize">The key length in bytes.</param>
    /// <returns>The key.</returns>
    public static byte[] KeyFor(string password, int keySize)
    {
        var key = new byte[keySize];
        var seed = Encoding.Unicode.GetBytes(password);

        for (var i = 0; i < key.Length; i++)
        {
            key[i] = (byte)(seed[i % seed.Length] + i);
        }

        return key;
    }

    /// <summary>
    /// Records the password and the cost parameters, and writes the key derived from the password.
    /// </summary>
    /// <param name="password">The password.</param>
    /// <param name="salt">The salt, which the stand-in ignores.</param>
    /// <param name="parameters">The cost parameters, which the stand-in records but does not apply.</param>
    /// <param name="key">The buffer that receives the key.</param>
    public void DeriveKey(string password, byte[] salt, KeyDerivationParameters parameters, Span<byte> key)
    {
        this.Passwords.Add(password);
        this.Parameters.Add(parameters);
        KeyFor(password, key.Length).CopyTo(key);
    }
}
