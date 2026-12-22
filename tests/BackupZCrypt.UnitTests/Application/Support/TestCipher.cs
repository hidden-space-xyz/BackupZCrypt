using BackupZCrypt.Application.Engine;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.UnitTests.Domain.Support;

namespace BackupZCrypt.UnitTests.Application.Support;

/// <summary>
/// A chunk sealer over real keys, which it owns and wipes when disposed of. The keys are expanded from a
/// fixed master key, so a test seals and opens real chunks without running a key derivation function.
/// </summary>
internal sealed class TestCipher : IDisposable
{
    public TestCipher(EncryptionAlgorithm algorithm = EncryptionAlgorithm.XChaCha20Poly1305, byte seed = 1)
    {
        this.Algorithm = algorithm;

        Span<byte> masterKey = stackalloc byte[EncryptionConstants.KeySize / 8];
        masterKey.Fill(seed);
        this.Keys = ArchiveKeys.FromMasterKey(masterKey, TestCrypto.Encryption(algorithm), TestCrypto.ChunkHash);

        this.Sealer = new ChunkSealer(
            this.Keys.ChunkEncryptionKey,
            TestCrypto.Encryption(algorithm),
            TestCrypto.Compression,
            this.Keys.ChunkHashKey,
            TestCrypto.ChunkHash
        );
    }

    public EncryptionAlgorithm Algorithm { get; }

    public ArchiveKeys Keys { get; }

    public ChunkSealer Sealer { get; }

    public int Overhead => ChunkCrypto.GetSealOverhead(this.Algorithm);

    public ChunkHash HashOf(ReadOnlySpan<byte> plaintext)
    {
        return ChunkHash.FromBytes(this.Sealer.Hash(plaintext));
    }

    public byte[] Seal(ReadOnlySpan<byte> plaintext, ChunkCompression compression, out bool compressed)
    {
        var (stored, isCompressed) = this.Sealer.Seal(plaintext, this.Sealer.Hash(plaintext), compression);

        using (stored)
        {
            compressed = isCompressed;
            return stored.Span.ToArray();
        }
    }

    public void Dispose()
    {
        this.Keys.Dispose();
    }
}
