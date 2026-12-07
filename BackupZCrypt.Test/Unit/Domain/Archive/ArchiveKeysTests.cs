using System.Security.Cryptography;

using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Test.Common;

namespace BackupZCrypt.Test.Unit.Domain.Archive;

/// <summary>
/// Unit tests for <see cref="ArchiveKeys"/>: every purpose of every cipher gets its own sub-key
/// expanded from the password-derived master key, the master key is derived at the cost the archive
/// records, the same characters typed in any Unicode composition open the same archive, and no
/// sub-key outlives the set or survives a failed expansion.
/// </summary>
public sealed class ArchiveKeysTests
{
    /// <summary>
    /// A salt of the size archives use.
    /// </summary>
    private static readonly byte[] Salt = new byte[EncryptionConstants.SaltSize];

    /// <summary>
    /// The cost parameters new Argon2id archives record.
    /// </summary>
    private static readonly KeyDerivationParameters Parameters =
        KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Argon2id);

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256, "aegis-256")]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, "xchacha20-poly1305")]
    internal void Derive_ExpandsASubKeyForEveryPurposeOfTheCipherFromTheMasterKeyOfThePassword(
        EncryptionAlgorithm algorithm,
        string cipherLabel
    )
    {
        RecordingKeyExpansionStrategy encryption = new(id: algorithm);

        using var sut = ArchiveKeys.Derive("password", Salt, new RecordingKeyDerivationStrategy(), Parameters, encryption);

        var masterKey = RecordingKeyDerivationStrategy.KeyFor("password", EncryptionConstants.KeySize / 8);
        Assert.Multiple(
            () => Assert.Equal(
                [$"BackupZCrypt/v3/{cipherLabel}/chunk-encryption", $"BackupZCrypt/v3/{cipherLabel}/manifest-encryption"],
                encryption.Expansions.Select(static e => e.Context)
            ),
            () => Assert.All(encryption.Expansions, e => Assert.Equal(masterKey, e.MasterKey)),
            () => Assert.Same(encryption.Expansions[0].Key, sut.ChunkEncryptionKey),
            () => Assert.Same(encryption.Expansions[1].Key, sut.ManifestEncryptionKey)
        );
    }

    [Fact]
    internal void Derive_DerivesTheMasterKeyAtTheGivenCost()
    {
        RecordingKeyDerivationStrategy keyDerivation = new();
        KeyDerivationParameters costlier = new(KeyDerivationPolicy.Argon2idMaximumMemorySize, 8, 1);

        using var sut = ArchiveKeys.Derive("password", Salt, keyDerivation, costlier, new RecordingKeyExpansionStrategy());

        Assert.Equal([costlier], keyDerivation.Parameters);
    }

    [Theory]
    [InlineData(KeyDerivationPolicy.Argon2idMinimumMemorySize - 1, 4, 1)]
    [InlineData(262144, KeyDerivationPolicy.Argon2idMaximumIterations + 1, 1)]
    [InlineData(262144, 4, 2)]
    internal void Derive_ParametersOutsideTheAcceptedRange_ThrowsBeforeDeriving(
        int memorySize,
        int iterations,
        int parallelism
    )
    {
        RecordingKeyDerivationStrategy keyDerivation = new();
        RecordingKeyExpansionStrategy encryption = new();

        _ = Assert.Throws<ArgumentOutOfRangeException>(
            () => ArchiveKeys.Derive(
                "password",
                Salt,
                keyDerivation,
                new KeyDerivationParameters(memorySize, iterations, parallelism),
                encryption
            )
        );

        Assert.Multiple(
            () => Assert.Empty(keyDerivation.Passwords),
            () => Assert.Empty(encryption.Expansions)
        );
    }

    [Fact]
    internal void FromMasterKey_CipherWithoutALabel_Throws()
    {
        RecordingKeyExpansionStrategy encryption = new(id: (EncryptionAlgorithm)99);

        _ = Assert.Throws<ArgumentOutOfRangeException>(() => ArchiveKeys.FromMasterKey(new byte[32], encryption));

        Assert.Empty(encryption.Expansions);
    }

    [Fact]
    internal void Derive_ComposedAndDecomposedPasswords_DeriveFromTheSameComposedForm()
    {
        RecordingKeyDerivationStrategy keyDerivation = new();
        RecordingKeyExpansionStrategy encryption = new();

        using var composed = ArchiveKeys.Derive("café", Salt, keyDerivation, Parameters, encryption);
        using var decomposed = ArchiveKeys.Derive("café", Salt, keyDerivation, Parameters, encryption);

        Assert.Multiple(
            () => Assert.Equal(["café", "café"], keyDerivation.Passwords),
            () => Assert.Equal(encryption.Expansions[0].MasterKey, encryption.Expansions[2].MasterKey)
        );
    }

    [Fact]
    internal void Derive_PasswordThatIsNotValidUnicode_IsUsedAsTyped()
    {
        RecordingKeyDerivationStrategy keyDerivation = new();

        using var sut = ArchiveKeys.Derive(
            "broken\uD800",
            Salt,
            keyDerivation,
            Parameters,
            new RecordingKeyExpansionStrategy()
        );

        Assert.Equal(["broken\uD800"], keyDerivation.Passwords);
    }

    [Fact]
    internal void Derive_NullArguments_Throw()
    {
        RecordingKeyDerivationStrategy keyDerivation = new();
        RecordingKeyExpansionStrategy encryption = new();

        Assert.Multiple(
            () => Assert.Throws<ArgumentNullException>(() => ArchiveKeys.Derive(null!, Salt, keyDerivation, Parameters, encryption)),
            () => Assert.Throws<ArgumentNullException>(() => ArchiveKeys.Derive("p", null!, keyDerivation, Parameters, encryption)),
            () => Assert.Throws<ArgumentNullException>(() => ArchiveKeys.Derive("p", Salt, null!, Parameters, encryption)),
            () => Assert.Throws<ArgumentNullException>(() => ArchiveKeys.Derive("p", Salt, keyDerivation, Parameters, null!)),
            () => Assert.Throws<ArgumentNullException>(static () => ArchiveKeys.FromMasterKey(new byte[32], null!))
        );
    }

    [Fact]
    internal void Dispose_DisposesOfEverySubKey()
    {
        RecordingKeyExpansionStrategy encryption = new();
        var sut = ArchiveKeys.Derive("password", Salt, new RecordingKeyDerivationStrategy(), Parameters, encryption);

        sut.Dispose();

        Assert.All(encryption.Expansions, static e => Assert.True(e.Key.IsDisposed));
    }

    [Fact]
    internal void FromMasterKey_LaterExpansionFails_ThrowsAndDisposesOfTheSubKeyAlreadyExpanded()
    {
        RecordingKeyExpansionStrategy encryption = new(failingExpansion: 1);

        _ = Assert.Throws<CryptographicException>(() => ArchiveKeys.FromMasterKey(new byte[32], encryption));

        Assert.Multiple(
            () => Assert.Single(encryption.Expansions),
            () => Assert.True(encryption.Expansions[0].Key.IsDisposed)
        );
    }

    [Fact]
    internal void GenerateMasterSalt_IsFreshAndOfTheArchiveSaltSize()
    {
        var first = ArchiveKeys.GenerateMasterSalt();
        var second = ArchiveKeys.GenerateMasterSalt();

        Assert.Multiple(
            () => Assert.Equal(EncryptionConstants.SaltSize, first.Length),
            () => Assert.NotEqual(first, second)
        );
    }
}
