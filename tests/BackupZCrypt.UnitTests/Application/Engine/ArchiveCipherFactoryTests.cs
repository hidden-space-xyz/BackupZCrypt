using System.Security.Cryptography;

using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.Engine;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.TestUtilities.Hosting;
using BackupZCrypt.UnitTests.Application.Support;

namespace BackupZCrypt.UnitTests.Application.Engine;

/// <summary>
/// Tests for <see cref="ArchiveCipherFactory"/>.
/// </summary>
public sealed class ArchiveCipherFactoryTests
{
    private static readonly byte[] Salt = [.. Enumerable.Range(0, EncryptionConstants.SaltSize).Select(static value => (byte)value)];

    private static readonly byte[] Plaintext = DeterministicData.CompressibleBytes(2000, 1);

    private readonly FastKeyDerivationStrategy argon = new(KeyDerivationAlgorithm.Argon2id);

    private readonly FastKeyDerivationStrategy scrypt = new(KeyDerivationAlgorithm.Scrypt);

    [Theory]
    [InlineData(KeyDerivationAlgorithm.Argon2id, EncryptionAlgorithm.Aegis256)]
    [InlineData(KeyDerivationAlgorithm.Scrypt, EncryptionAlgorithm.XChaCha20Poly1305)]
    internal void KeysDerivedTwiceFromTheSameInputsOpenEachOthersChunks(KeyDerivationAlgorithm kdf, EncryptionAlgorithm cipher)
    {
        var factory = this.Factory();

        using var first = Derive(factory, TestPasswords.Strong, kdf, cipher);
        using var second = Derive(factory, TestPasswords.Strong, kdf, cipher);
        var (stored, compressed, hash) = Seal(factory.CreateChunkCipher(first, cipher));
        using var opened = factory.CreateChunkCipher(second, cipher).Sealer.Open(stored, hash, Plaintext.Length, compressed);

        Assert.Equal(Plaintext, opened.Span.ToArray());
        Assert.Equal(kdf is KeyDerivationAlgorithm.Argon2id ? 2 : 0, this.argon.DerivationCount);
        Assert.Equal(kdf is KeyDerivationAlgorithm.Scrypt ? 2 : 0, this.scrypt.DerivationCount);
    }

    [Theory]
    [InlineData("password")]
    [InlineData("salt")]
    [InlineData("kdf")]
    internal void KeysDerivedFromOtherInputsCannotOpenTheChunks(string difference)
    {
        var factory = this.Factory();
        using var original = Derive(factory, TestPasswords.Strong, KeyDerivationAlgorithm.Argon2id, EncryptionAlgorithm.XChaCha20Poly1305);
        using var other = difference switch
        {
            "password" => Derive(factory, TestPasswords.OtherStrong, KeyDerivationAlgorithm.Argon2id, EncryptionAlgorithm.XChaCha20Poly1305),
            "salt" => factory.DeriveKeys(
                TestPasswords.Strong,
                [.. Enumerable.Reverse(Salt)],
                KeyDerivationAlgorithm.Argon2id,
                KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Argon2id),
                EncryptionAlgorithm.XChaCha20Poly1305
            ),
            _ => factory.DeriveKeys(
                TestPasswords.Strong,
                Salt,
                KeyDerivationAlgorithm.Scrypt,
                KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Scrypt),
                EncryptionAlgorithm.XChaCha20Poly1305
            ),
        };
        var (stored, compressed, hash) = Seal(factory.CreateChunkCipher(original, EncryptionAlgorithm.XChaCha20Poly1305));

        _ = Assert.Throws<CryptographicException>(
            () => factory.CreateChunkCipher(other, EncryptionAlgorithm.XChaCha20Poly1305).Sealer.Open(stored, hash, Plaintext.Length, compressed)
        );
    }

    [Fact]
    internal void AnAlgorithmWithoutARegisteredStrategyIsRefused()
    {
        var factory = new ArchiveCipherFactory(
            TestCrypto.Compression,
            TestCrypto.ChunkHash,
            new StrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>([TestCrypto.Encryption(EncryptionAlgorithm.Aegis256)]),
            new StrategyRegistry<KeyDerivationAlgorithm, IKeyDerivationAlgorithmStrategy>([this.argon])
        );
        using var keys = Derive(factory, TestPasswords.Strong, KeyDerivationAlgorithm.Argon2id, EncryptionAlgorithm.Aegis256);

        _ = Assert.Throws<ArgumentOutOfRangeException>(
            () => Derive(factory, TestPasswords.Strong, KeyDerivationAlgorithm.Scrypt, EncryptionAlgorithm.Aegis256)
        );
        _ = Assert.Throws<ArgumentOutOfRangeException>(
            () => Derive(factory, TestPasswords.Strong, KeyDerivationAlgorithm.Argon2id, EncryptionAlgorithm.XChaCha20Poly1305)
        );
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => factory.CreateChunkCipher(keys, EncryptionAlgorithm.XChaCha20Poly1305));
        Assert.Equal(1, this.argon.DerivationCount);
    }

    private static ArchiveKeys Derive(ArchiveCipherFactory factory, string password, KeyDerivationAlgorithm kdf, EncryptionAlgorithm cipher)
    {
        return factory.DeriveKeys(password, Salt, kdf, KeyDerivationPolicy.GetDefault(kdf), cipher);
    }

    private static (byte[] Stored, bool Compressed, byte[] Hash) Seal(ChunkCipherSet cipher)
    {
        var hash = cipher.Sealer.Hash(Plaintext);
        var (stored, compressed) = cipher.Sealer.Seal(Plaintext, hash, ChunkCompression.Always);

        using (stored)
        {
            return (stored.Span.ToArray(), compressed, hash);
        }
    }

    private ArchiveCipherFactory Factory()
    {
        return new ArchiveCipherFactory(
            TestCrypto.Compression,
            TestCrypto.ChunkHash,
            new StrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>(
                [TestCrypto.Encryption(EncryptionAlgorithm.Aegis256), TestCrypto.Encryption(EncryptionAlgorithm.XChaCha20Poly1305)]
            ),
            new StrategyRegistry<KeyDerivationAlgorithm, IKeyDerivationAlgorithmStrategy>([this.argon, this.scrypt])
        );
    }
}
