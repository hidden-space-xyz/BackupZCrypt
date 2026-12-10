using System.Security.Cryptography;

using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.UnitTests.Domain.Support;

namespace BackupZCrypt.UnitTests.Domain.Archive;

/// <summary>
/// Tests the archive key schedule: password normalization, policy enforcement, the sub-key labels,
/// and that no key survives a failure.
/// </summary>
public sealed class ArchiveKeysTests
{
    private static readonly KeyDerivationParameters Argon2idDefaults =
        KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Argon2id);

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256, "aegis-256")]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, "xchacha20-poly1305")]
    internal void FromMasterKey_ExpandsEachSubKeyFromTheMasterKeyUnderItsVersionedLabel(
        EncryptionAlgorithm algorithm,
        string cipherLabel
    )
    {
        var encryption = new FakeEncryptionStrategy(algorithm);
        var chunkHash = new FakeChunkHashStrategy();
        var masterKey = TestCrypto.MasterKey(3);

        using var keys = ArchiveKeys.FromMasterKey(masterKey, encryption, chunkHash);

        Assert.Equal(
            [
                "BackupZCrypt/v1/" + cipherLabel + "/chunk-encryption",
                "BackupZCrypt/v1/" + cipherLabel + "/manifest-encryption",
            ],
            encryption.Expansions.Select(static expansion => expansion.Context)
        );
        Assert.Equal(["BackupZCrypt/v1/blake2b-256/chunk-hash"], chunkHash.Expansions.Select(static e => e.Context));
        Assert.All(encryption.Expansions.Concat(chunkHash.Expansions), e => Assert.Equal(masterKey, e.MasterKey));
        Assert.Same(encryption.CreatedKeys[0], keys.ChunkEncryptionKey);
        Assert.Same(encryption.CreatedKeys[1], keys.ManifestEncryptionKey);
        Assert.Same(chunkHash.CreatedKeys[0], keys.ChunkHashKey);
    }

    [Fact]
    internal void FromMasterKey_WithUndefinedCipher_ThrowsBeforeExpandingAnyKey()
    {
        var encryption = new FakeEncryptionStrategy((EncryptionAlgorithm)7);
        var chunkHash = new FakeChunkHashStrategy();

        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => ArchiveKeys.FromMasterKey(TestCrypto.MasterKey(1), encryption, chunkHash)
        );

        Assert.Equal("algorithm", exception.ParamName);
        Assert.Empty(encryption.Expansions);
        Assert.Empty(chunkHash.Expansions);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    internal void FromMasterKey_WhenAnEncryptionKeyExpansionFails_DisposesEveryKeyAlreadyExpanded(int failingExpansion)
    {
        var encryption = new FakeEncryptionStrategy(EncryptionAlgorithm.Aegis256, failingExpansion);
        var chunkHash = new FakeChunkHashStrategy();

        var exception = Assert.Throws<InvalidOperationException>(
            () => ArchiveKeys.FromMasterKey(TestCrypto.MasterKey(1), encryption, chunkHash)
        );

        Assert.Same(encryption.ExpansionFailure, exception);
        Assert.Equal(failingExpansion - 1, encryption.CreatedKeys.Count);
        Assert.All(encryption.CreatedKeys, static key => Assert.True(key.IsDisposed));
        Assert.Empty(chunkHash.Expansions);
    }

    [Fact]
    internal void FromMasterKey_WhenChunkHashKeyExpansionFails_DisposesBothEncryptionKeys()
    {
        var encryption = new FakeEncryptionStrategy(EncryptionAlgorithm.XChaCha20Poly1305);
        var chunkHash = new FakeChunkHashStrategy(fail: true);

        var exception = Assert.Throws<InvalidOperationException>(
            () => ArchiveKeys.FromMasterKey(TestCrypto.MasterKey(1), encryption, chunkHash)
        );

        Assert.Same(chunkHash.ExpansionFailure, exception);
        Assert.Equal(2, encryption.CreatedKeys.Count);
        Assert.All(encryption.CreatedKeys, static key => Assert.True(key.IsDisposed));
    }

    [Fact]
    internal void FromMasterKey_WithNullStrategy_Throws()
    {
        var masterKey = TestCrypto.MasterKey(1);

        Assert.Equal(
            "encryption",
            Assert.Throws<ArgumentNullException>(
                () => ArchiveKeys.FromMasterKey(masterKey, null!, new FakeChunkHashStrategy())
            ).ParamName
        );
        Assert.Equal(
            "chunkHash",
            Assert.Throws<ArgumentNullException>(
                () => ArchiveKeys.FromMasterKey(masterKey, new FakeEncryptionStrategy(EncryptionAlgorithm.Aegis256), null!)
            ).ParamName
        );
    }

    [Fact]
    internal void Dispose_WipesEverySubKey()
    {
        var encryption = new FakeEncryptionStrategy(EncryptionAlgorithm.Aegis256);
        var chunkHash = new FakeChunkHashStrategy();
        var keys = ArchiveKeys.FromMasterKey(TestCrypto.MasterKey(1), encryption, chunkHash);

        keys.Dispose();

        Assert.All(encryption.CreatedKeys, static key => Assert.True(key.IsDisposed));
        Assert.True(Assert.Single(chunkHash.CreatedKeys).IsDisposed);
    }

    [Theory]
    [InlineData("cafe\u0301", "caf\u00E9")]
    [InlineData("A\u030A-ring", "\u00C5-ring")]
    [InlineData("already composed \u00F1", "already composed \u00F1")]
    internal void Derive_HandsTheKeyDerivationThePasswordInCompositionFormC(string typed, string derivedFrom)
    {
        var keyDerivation = new RecordingKeyDerivationStrategy(KeyDerivationAlgorithm.Argon2id);

        using var keys = Derive(typed, keyDerivation, Argon2idDefaults);

        Assert.Equal(derivedFrom, Assert.Single(keyDerivation.Derivations).Password, StringComparer.Ordinal);
    }

    [Fact]
    internal void Derive_WithPasswordThatIsNotValidUnicode_DerivesFromThePasswordAsTyped()
    {
        var typed = "lone " + '\uD800' + " surrogate";
        var keyDerivation = new RecordingKeyDerivationStrategy(KeyDerivationAlgorithm.Argon2id);

        using var keys = Derive(typed, keyDerivation, Argon2idDefaults);

        Assert.Equal(typed, Assert.Single(keyDerivation.Derivations).Password, StringComparer.Ordinal);
    }

    [Fact]
    internal void Derive_ExpandsTheSubKeysFromTheMasterKeyDerivedWithTheArchivesSaltAndParameters()
    {
        var keyDerivation = new RecordingKeyDerivationStrategy(KeyDerivationAlgorithm.Scrypt);
        var encryption = new FakeEncryptionStrategy(EncryptionAlgorithm.Aegis256);
        var chunkHash = new FakeChunkHashStrategy();
        var salt = TestCrypto.Bytes(EncryptionConstants.SaltSize, 9);
        var parameters = new KeyDerivationParameters(KeyDerivationPolicy.ScryptMinimumMemorySize, 3);

        using var keys = ArchiveKeys.Derive("password", salt, keyDerivation, parameters, encryption, chunkHash);

        var derivation = Assert.Single(keyDerivation.Derivations);
        Assert.Same(salt, derivation.Salt);
        Assert.Equal(parameters, derivation.Parameters);
        Assert.Equal(EncryptionConstants.KeySize / 8, derivation.Key.Length);
        Assert.All(encryption.Expansions.Concat(chunkHash.Expansions), e => Assert.Equal(derivation.Key, e.MasterKey));
    }

    [Theory]
    [InlineData(KeyDerivationAlgorithm.Argon2id, KeyDerivationPolicy.Argon2idMinimumMemorySize - 1, 4)]
    [InlineData(KeyDerivationAlgorithm.Argon2id, KeyDerivationPolicy.Argon2idMemorySize, 0)]
    [InlineData(KeyDerivationAlgorithm.Scrypt, KeyDerivationPolicy.ScryptMemorySize + 1024, 1)]
    [InlineData((KeyDerivationAlgorithm)9, KeyDerivationPolicy.Argon2idMemorySize, 4)]
    internal void Derive_WithParametersThePolicyRefuses_ThrowsBeforeDerivingAnyKey(
        KeyDerivationAlgorithm algorithm,
        int memorySize,
        int iterations
    )
    {
        var keyDerivation = new RecordingKeyDerivationStrategy(algorithm);
        var encryption = new FakeEncryptionStrategy(EncryptionAlgorithm.Aegis256);

        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => ArchiveKeys.Derive(
                "password",
                new byte[EncryptionConstants.SaltSize],
                keyDerivation,
                new KeyDerivationParameters(memorySize, iterations),
                encryption,
                new FakeChunkHashStrategy()
            )
        );

        Assert.Equal("parameters", exception.ParamName);
        Assert.Empty(keyDerivation.Derivations);
        Assert.Empty(encryption.Expansions);
    }

    [Fact]
    internal void Derive_WhenTheKeyDerivationFails_PropagatesTheFailureWithoutExpandingAnyKey()
    {
        var failure = new CryptographicException("Derivation failed.");
        var keyDerivation = new RecordingKeyDerivationStrategy(KeyDerivationAlgorithm.Argon2id, failure);
        var encryption = new FakeEncryptionStrategy(EncryptionAlgorithm.Aegis256);

        var exception = Assert.Throws<CryptographicException>(
            () => ArchiveKeys.Derive(
                "password",
                new byte[EncryptionConstants.SaltSize],
                keyDerivation,
                Argon2idDefaults,
                encryption,
                new FakeChunkHashStrategy()
            )
        );

        Assert.Same(failure, exception);
        Assert.Empty(encryption.Expansions);
    }

    [Theory]
    [InlineData("password")]
    [InlineData("masterSalt")]
    [InlineData("keyDerivation")]
    [InlineData("encryption")]
    [InlineData("chunkHash")]
    internal void Derive_WithNullArgument_Throws(string nullArgument)
    {
        var exception = Assert.Throws<ArgumentNullException>(
            () => ArchiveKeys.Derive(
                nullArgument is "password" ? null! : "password",
                nullArgument is "masterSalt" ? null! : new byte[EncryptionConstants.SaltSize],
                nullArgument is "keyDerivation" ? null! : new RecordingKeyDerivationStrategy(KeyDerivationAlgorithm.Argon2id),
                Argon2idDefaults,
                nullArgument is "encryption" ? null! : new FakeEncryptionStrategy(EncryptionAlgorithm.Aegis256),
                nullArgument is "chunkHash" ? null! : new FakeChunkHashStrategy()
            )
        );

        Assert.Equal(nullArgument, exception.ParamName);
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305)]
    internal void SubKeys_AreIndependent_SoTheManifestKeyCannotOpenAChunkSealedWithTheChunkKey(
        EncryptionAlgorithm algorithm
    )
    {
        var encryption = TestCrypto.Encryption(algorithm);
        using var keys = ArchiveKeys.FromMasterKey(TestCrypto.MasterKey(5), encryption, TestCrypto.ChunkHash);
        var hash = TestCrypto.Bytes(EncryptionConstants.ChunkHashSize, 1);
        var content = TestCrypto.Bytes(100, 2);
        var stored = new byte[content.Length + ChunkCrypto.GetSealOverhead(algorithm)];
        ChunkCrypto.Seal(content, hash, keys.ChunkEncryptionKey, encryption, stored);

        _ = Assert.Throws<CryptographicException>(
            () => ChunkCrypto.Open(stored, hash, keys.ManifestEncryptionKey, encryption, new byte[content.Length])
        );

        var opened = new byte[content.Length];
        ChunkCrypto.Open(stored, hash, keys.ChunkEncryptionKey, encryption, opened);
        Assert.Equal(content, opened);
    }

    [Fact]
    internal void GenerateMasterSalt_ReturnsAFreshSaltOfTheFormatsSize()
    {
        var first = ArchiveKeys.GenerateMasterSalt();
        var second = ArchiveKeys.GenerateMasterSalt();

        Assert.Equal(EncryptionConstants.SaltSize, first.Length);
        Assert.Equal(EncryptionConstants.SaltSize, second.Length);
        Assert.NotEqual(first, second);
    }

    private static ArchiveKeys Derive(
        string password,
        IKeyDerivationAlgorithmStrategy keyDerivation,
        KeyDerivationParameters parameters
    )
    {
        return ArchiveKeys.Derive(
            password,
            new byte[EncryptionConstants.SaltSize],
            keyDerivation,
            parameters,
            new FakeEncryptionStrategy(EncryptionAlgorithm.Aegis256),
            new FakeChunkHashStrategy()
        );
    }
}
