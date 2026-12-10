using System.Globalization;
using System.Security.Cryptography;
using System.Text;

using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.TestUtilities.Hosting;

/// <summary>
/// A stand-in for a memory-hard key derivation function that derives the key with HKDF-SHA256 in
/// microseconds. The key still depends on the password, the salt, the algorithm, and the parameters, so
/// a wrong password still fails to open an archive; only the cost of guessing is gone, which is why this
/// strategy must never leave the tests.
/// </summary>
/// <param name="id">The algorithm this strategy stands in for.</param>
public sealed class FastKeyDerivationStrategy(KeyDerivationAlgorithm id) : IKeyDerivationAlgorithmStrategy
{
    private int derivationCount;

    /// <inheritdoc />
    public KeyDerivationAlgorithm Id { get; } = id;

    /// <summary>
    /// Gets how many keys this instance has derived.
    /// </summary>
    public int DerivationCount => Volatile.Read(ref this.derivationCount);

    /// <inheritdoc />
    public void DeriveKey(string password, byte[] salt, KeyDerivationParameters parameters, Span<byte> key)
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentNullException.ThrowIfNull(salt);

        _ = Interlocked.Increment(ref this.derivationCount);

        var info = Encoding.UTF8.GetBytes(
            string.Create(CultureInfo.InvariantCulture, $"{this.Id}:{parameters.MemorySize}:{parameters.Iterations}")
        );

        HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(password), key, salt, info);
    }
}
