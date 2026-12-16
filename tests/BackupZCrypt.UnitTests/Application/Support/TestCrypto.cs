using BackupZCrypt.Application.Engine;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Infrastructure.Algorithms.Compression;
using BackupZCrypt.Infrastructure.Algorithms.Encryption;
using BackupZCrypt.Infrastructure.Algorithms.Hashing;

namespace BackupZCrypt.UnitTests.Application.Support;

/// <summary>
/// The production ciphers, compressor, and chunk hash, with keys expanded from a fixed master key, so a
/// test seals and opens real chunks without running a key derivation function.
/// </summary>
internal static class TestCrypto
{
    public static readonly ZstdCompressionStrategy Compression = new();

    public static readonly Blake2bChunkHashStrategy ChunkHash = new();

    public static IEncryptionAlgorithmStrategy Encryption(EncryptionAlgorithm algorithm)
    {
        return algorithm switch
        {
            EncryptionAlgorithm.Aegis256 => new Aegis256EncryptionStrategy(),
            EncryptionAlgorithm.XChaCha20Poly1305 => new XChaCha20Poly1305EncryptionStrategy(),
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, null),
        };
    }

    public static ArchiveKeys CreateKeys(EncryptionAlgorithm algorithm, byte seed)
    {
        Span<byte> masterKey = stackalloc byte[EncryptionConstants.KeySize / 8];
        masterKey.Fill(seed);
        return ArchiveKeys.FromMasterKey(masterKey, Encryption(algorithm), ChunkHash);
    }

    public static ChunkSealer CreateCipher(ArchiveKeys keys, EncryptionAlgorithm algorithm)
    {
        return new ChunkSealer(keys.ChunkEncryptionKey, Encryption(algorithm), Compression, keys.ChunkHashKey, ChunkHash);
    }
}
