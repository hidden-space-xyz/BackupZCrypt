using System.Security.Cryptography;

using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Infrastructure.Algorithms.Encryption;
using BackupZCrypt.Infrastructure.Algorithms.Hashing;

using AeadAlgorithm = NSec.Cryptography.AeadAlgorithm;
using Key = NSec.Cryptography.Key;
using KeyBlobFormat = NSec.Cryptography.KeyBlobFormat;
using MacAlgorithm = NSec.Cryptography.MacAlgorithm;

namespace BackupZCrypt.Test.Common;

/// <summary>
/// Encryption and chunk hash keys for tests that need one without deriving it from a password. Production code
/// only expands keys from a master key; tests also import known raw keys, to check published test
/// vectors and the bytes pinned by the format fixtures.
/// </summary>
internal static class TestKeys
{
    /// <summary>
    /// Imports raw key bytes as a key of a cipher, held the way the production strategies hold theirs.
    /// </summary>
    /// <param name="algorithm">The cipher the key is for.</param>
    /// <param name="rawKey">The key bytes, exactly as long as the cipher's key.</param>
    /// <returns>The key, owned and disposed of by the caller.</returns>
    public static IEncryptionKey Import(EncryptionAlgorithm algorithm, ReadOnlySpan<byte> rawKey)
    {
        return new NSecEncryptionKey(
            algorithm,
            Key.Import(ToNSec(algorithm), rawKey, KeyBlobFormat.RawSymmetricKey)
        );
    }

    /// <summary>
    /// Creates a fresh random key of a cipher.
    /// </summary>
    /// <param name="algorithm">The cipher the key is for.</param>
    /// <returns>The key, owned and disposed of by the caller.</returns>
    public static IEncryptionKey Random(EncryptionAlgorithm algorithm)
    {
        return Import(algorithm, RandomNumberGenerator.GetBytes(EncryptionConstants.KeySize / 8));
    }

    /// <summary>
    /// Imports raw key bytes as a chunk hash key, held the way the production chunk hash strategy
    /// holds its keys.
    /// </summary>
    /// <param name="rawKey">The key bytes, 32 bytes long.</param>
    /// <returns>The key, owned and disposed of by the caller.</returns>
    public static IChunkHashKey ImportChunkHashKey(ReadOnlySpan<byte> rawKey)
    {
        return new NSecChunkHashKey(Key.Import(MacAlgorithm.Blake2b_256, rawKey, KeyBlobFormat.RawSymmetricKey));
    }

    /// <summary>
    /// Creates a fresh random chunk hash key.
    /// </summary>
    /// <returns>The key, owned and disposed of by the caller.</returns>
    public static IChunkHashKey RandomChunkHashKey()
    {
        return ImportChunkHashKey(RandomNumberGenerator.GetBytes(EncryptionConstants.KeySize / 8));
    }

    /// <summary>
    /// Returns the NSec cipher implementing an algorithm.
    /// </summary>
    /// <param name="algorithm">The cipher.</param>
    /// <returns>The NSec cipher.</returns>
    private static AeadAlgorithm ToNSec(EncryptionAlgorithm algorithm)
    {
        return algorithm switch
        {
            EncryptionAlgorithm.Aegis256 => AeadAlgorithm.Aegis256,
            EncryptionAlgorithm.XChaCha20Poly1305 => AeadAlgorithm.XChaCha20Poly1305,
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, "Unknown encryption algorithm."),
        };
    }
}
