using System.Security.Cryptography;
using System.Text;

using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.UnitTests.Domain.Support;

/// <summary>
/// A key derivation strategy that records what it was asked to derive and writes a key that depends
/// on the password and salt, or throws a chosen exception instead.
/// </summary>
/// <param name="id">The algorithm the strategy claims to implement.</param>
/// <param name="failure">The exception every derivation throws, or <see langword="null"/>.</param>
internal sealed class RecordingKeyDerivationStrategy(KeyDerivationAlgorithm id, Exception? failure = null)
    : IKeyDerivationAlgorithmStrategy
{
    public KeyDerivationAlgorithm Id { get; } = id;

    internal List<(string Password, byte[] Salt, KeyDerivationParameters Parameters, byte[] Key)> Derivations { get; } = [];

    public void DeriveKey(string password, byte[] salt, KeyDerivationParameters parameters, Span<byte> key)
    {
        if (failure is not null)
        {
            this.Derivations.Add((password, salt, parameters, []));
            throw failure;
        }

        HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(password), key, salt, []);
        this.Derivations.Add((password, salt, parameters, key.ToArray()));
    }
}
