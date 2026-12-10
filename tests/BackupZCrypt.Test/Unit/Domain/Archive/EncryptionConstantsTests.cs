using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Test.Unit.Domain.Archive;

/// <summary>
/// Unit tests for the per-cipher sizes of <see cref="EncryptionConstants"/>: every defined cipher has
/// a nonce and a tag size, and a value outside the enum is refused rather than given a size that
/// would lay out bytes no cipher reads.
/// </summary>
public sealed class EncryptionConstantsTests
{
    [Fact]
    internal void GetNonceSizeAndGetTagSize_EveryDefinedCipher_HasPositiveSizes()
    {
        Assert.All(
            Enum.GetValues<EncryptionAlgorithm>(),
            static algorithm =>
            {
                Assert.True(EncryptionConstants.GetNonceSize(algorithm) > 0);
                Assert.True(EncryptionConstants.GetTagSize(algorithm) > 0);
            }
        );
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    [InlineData(99)]
    internal void GetNonceSizeAndGetTagSize_UndefinedCipher_AreRefused(int value)
    {
        var algorithm = (EncryptionAlgorithm)value;

        Assert.Multiple(
            () => Assert.Throws<ArgumentOutOfRangeException>(() => EncryptionConstants.GetNonceSize(algorithm)),
            () => Assert.Throws<ArgumentOutOfRangeException>(() => EncryptionConstants.GetTagSize(algorithm))
        );
    }
}
