using System.Security.Cryptography;

using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Test.Common;

namespace BackupZCrypt.Test.Unit.Domain.Archive;

/// <summary>
/// Unit tests for <see cref="ArchiveKeys"/>: every purpose gets its own sub-key expanded from the
/// password-derived master key, the same characters typed in any Unicode composition open the same
/// archive, and no sub-key outlives the set or survives a failed expansion.
/// </summary>
public sealed class ArchiveKeysTests
{
    /// <summary>
    /// A salt of the size archives use.
    /// </summary>
    private static readonly byte[] Salt = new byte[EncryptionConstants.SaltSize];

    [Fact]
    internal void Derive_ExpandsASubKeyForEveryPurposeFromTheMasterKeyOfThePassword()
    {
        RecordingKeyExpansionStrategy encryption = new();

        using var sut = ArchiveKeys.Derive("password", Salt, new RecordingKeyDerivationStrategy(), encryption);

        var masterKey = RecordingKeyDerivationStrategy.KeyFor("password", EncryptionConstants.KeySize / 8);
        Assert.Multiple(
            () => Assert.Equal(
                ["chunk-encryption", "manifest-encryption"],
                encryption.Expansions.Select(static e => e.Context)
            ),
            () => Assert.All(encryption.Expansions, e => Assert.Equal(masterKey, e.MasterKey)),
            () => Assert.Same(encryption.Expansions[0].Key, sut.ChunkEncryptionKey),
            () => Assert.Same(encryption.Expansions[1].Key, sut.ManifestEncryptionKey)
        );
    }

    [Fact]
    internal void KeyCheck_IsTheHkdfExpansionOfTheMasterKeyUnderItsOwnLabel()
    {
        var masterKey = RecordingKeyDerivationStrategy.KeyFor("password", EncryptionConstants.KeySize / 8);
        var expected = new byte[EncryptionConstants.KeyCheckSize];
        HKDF.Expand(HashAlgorithmName.SHA256, masterKey, expected, "key-check"u8);

        using var sut = ArchiveKeys.Derive("password", Salt, new RecordingKeyDerivationStrategy(), new RecordingKeyExpansionStrategy());

        Assert.Equal(expected, sut.KeyCheck.ToArray());
    }

    [Fact]
    internal void Matches_ComparesWithTheKeyCheckOfTheSameMasterKeyOnly()
    {
        using var sut = ArchiveKeys.Derive("password", Salt, new RecordingKeyDerivationStrategy(), new RecordingKeyExpansionStrategy());
        using var other = ArchiveKeys.Derive("other", Salt, new RecordingKeyDerivationStrategy(), new RecordingKeyExpansionStrategy());
        byte[] flipped = [.. sut.KeyCheck];
        flipped[^1] ^= 0x01;

        Assert.Multiple(
            () => Assert.True(sut.Matches(sut.KeyCheck.ToArray())),
            () => Assert.False(sut.Matches(other.KeyCheck.ToArray())),
            () => Assert.False(sut.Matches(flipped)),
            () => Assert.False(sut.Matches(sut.KeyCheck[..^1].ToArray())),
            () => Assert.False(sut.Matches([]))
        );
    }

    [Fact]
    internal void FromMasterKey_MasterKeyTooShortToExpand_ThrowsBeforeExpandingAnySubKey()
    {
        RecordingKeyExpansionStrategy encryption = new();

        _ = Assert.Throws<ArgumentException>(() => ArchiveKeys.FromMasterKey(new byte[16], encryption));

        Assert.Empty(encryption.Expansions);
    }

    [Fact]
    internal void Derive_ComposedAndDecomposedPasswords_DeriveFromTheSameComposedForm()
    {
        RecordingKeyDerivationStrategy keyDerivation = new();
        RecordingKeyExpansionStrategy encryption = new();

        using var composed = ArchiveKeys.Derive("café", Salt, keyDerivation, encryption);
        using var decomposed = ArchiveKeys.Derive("café", Salt, keyDerivation, encryption);

        Assert.Multiple(
            () => Assert.Equal(["café", "café"], keyDerivation.Passwords),
            () => Assert.Equal(encryption.Expansions[0].MasterKey, encryption.Expansions[2].MasterKey)
        );
    }

    [Fact]
    internal void Derive_PasswordThatIsNotValidUnicode_IsUsedAsTyped()
    {
        RecordingKeyDerivationStrategy keyDerivation = new();

        using var sut = ArchiveKeys.Derive("broken\uD800", Salt, keyDerivation, new RecordingKeyExpansionStrategy());

        Assert.Equal(["broken\uD800"], keyDerivation.Passwords);
    }

    [Fact]
    internal void Derive_NullArguments_Throw()
    {
        RecordingKeyDerivationStrategy keyDerivation = new();
        RecordingKeyExpansionStrategy encryption = new();

        Assert.Multiple(
            () => Assert.Throws<ArgumentNullException>(() => ArchiveKeys.Derive(null!, Salt, keyDerivation, encryption)),
            () => Assert.Throws<ArgumentNullException>(() => ArchiveKeys.Derive("p", null!, keyDerivation, encryption)),
            () => Assert.Throws<ArgumentNullException>(() => ArchiveKeys.Derive("p", Salt, null!, encryption)),
            () => Assert.Throws<ArgumentNullException>(() => ArchiveKeys.Derive("p", Salt, keyDerivation, null!)),
            () => Assert.Throws<ArgumentNullException>(static () => ArchiveKeys.FromMasterKey(new byte[32], null!))
        );
    }

    [Fact]
    internal void Dispose_DisposesOfEverySubKey()
    {
        RecordingKeyExpansionStrategy encryption = new();
        var sut = ArchiveKeys.Derive("password", Salt, new RecordingKeyDerivationStrategy(), encryption);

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
