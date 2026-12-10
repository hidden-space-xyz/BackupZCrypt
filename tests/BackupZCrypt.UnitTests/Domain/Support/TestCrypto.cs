using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Infrastructure.Algorithms.Compression;
using BackupZCrypt.Infrastructure.Algorithms.Encryption;
using BackupZCrypt.Infrastructure.Algorithms.Hashing;

namespace BackupZCrypt.UnitTests.Domain.Support;

/// <summary>
/// The production cipher, compression, and chunk hash strategies, which are cheap and deterministic
/// enough to serve as real collaborators, with helpers that build fixed test keys.
/// </summary>
internal static class TestCrypto
{
    internal static readonly ZstdCompressionStrategy Compression = new();

    internal static readonly Blake2bChunkHashStrategy ChunkHash = new();

    private static readonly Aegis256EncryptionStrategy Aegis256 = new();

    private static readonly XChaCha20Poly1305EncryptionStrategy XChaCha20Poly1305 = new();

    internal static IEncryptionAlgorithmStrategy Encryption(EncryptionAlgorithm algorithm)
    {
        return algorithm switch
        {
            EncryptionAlgorithm.Aegis256 => Aegis256,
            EncryptionAlgorithm.XChaCha20Poly1305 => XChaCha20Poly1305,
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, null),
        };
    }

    internal static byte[] MasterKey(byte seed)
    {
        var key = new byte[32];

        for (var i = 0; i < key.Length; i++)
        {
            key[i] = unchecked((byte)(seed + (i * 7)));
        }

        return key;
    }

    internal static IEncryptionKey Key(EncryptionAlgorithm algorithm, byte seed = 1)
    {
        return Encryption(algorithm).ExpandKey(MasterKey(seed), "test"u8);
    }

    internal static byte[] Bytes(int length, byte seed)
    {
        var bytes = new byte[length];

        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] = unchecked((byte)(seed + (i * 31)));
        }

        return bytes;
    }

    internal static bool IsZero(ReadOnlySpan<byte> bytes)
    {
        return !bytes.ContainsAnyExcept((byte)0);
    }

    internal static byte[] Compress(ReadOnlySpan<byte> source)
    {
        var frame = new byte[Compression.GetMaximumCompressedLength(source.Length)];
        return frame[..Compression.Compress(source, frame)];
    }
}
