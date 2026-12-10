using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.UnitTests.Domain.Archive;

/// <summary>
/// Tests the cryptographic sizes the archive format records each chunk and manifest with.
/// </summary>
public sealed class EncryptionConstantsTests
{
    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256, 32, 32)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, 24, 16)]
    internal void NonceAndTagSizes_AreThoseTheCipherDefines(EncryptionAlgorithm algorithm, int nonceSize, int tagSize)
    {
        Assert.Equal(nonceSize, EncryptionConstants.GetNonceSize(algorithm));
        Assert.Equal(tagSize, EncryptionConstants.GetTagSize(algorithm));
    }

    [Fact]
    internal void NonceAndTagSizes_OfAnUndefinedCipher_Throw()
    {
        var undefined = (EncryptionAlgorithm)2;

        Assert.Equal(
            "algorithm",
            Assert.Throws<ArgumentOutOfRangeException>(() => EncryptionConstants.GetNonceSize(undefined)).ParamName
        );
        Assert.Equal(
            "algorithm",
            Assert.Throws<ArgumentOutOfRangeException>(() => EncryptionConstants.GetTagSize(undefined)).ParamName
        );
    }

    [Fact]
    internal void KeySaltAndHashSizes_AreTheOnesEveryArchiveShares()
    {
        Assert.Equal(256, EncryptionConstants.KeySize);
        Assert.Equal(16, EncryptionConstants.SaltSize);
        Assert.Equal(32, EncryptionConstants.ChunkHashSize);
    }
}
