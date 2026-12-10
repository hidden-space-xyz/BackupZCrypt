using BackupZCrypt.Application.Engine;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.UnitTests.Application.Support;

/// <summary>
/// A chunk sealer over real keys, which owns the keys and wipes them when disposed of.
/// </summary>
internal sealed class TestCipher : IDisposable
{
    public TestCipher(EncryptionAlgorithm algorithm = EncryptionAlgorithm.XChaCha20Poly1305, byte seed = 1)
    {
        this.Algorithm = algorithm;
        this.Keys = TestCrypto.CreateKeys(algorithm, seed);
        this.Cipher = TestCrypto.CreateCipher(this.Keys, algorithm);
    }

    public EncryptionAlgorithm Algorithm { get; }

    public ArchiveKeys Keys { get; }

    public ChunkCipherSet Cipher { get; }

    public ChunkSealer Sealer => this.Cipher.Sealer;

    public int Overhead => ChunkCrypto.GetSealOverhead(this.Algorithm);

    public string HashOf(ReadOnlySpan<byte> plaintext)
    {
        return Convert.ToBase64String(this.Sealer.Hash(plaintext));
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
