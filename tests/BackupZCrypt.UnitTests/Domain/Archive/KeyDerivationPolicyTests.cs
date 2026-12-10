using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.UnitTests.Domain.Archive;

/// <summary>
/// Tests the cost parameters new archives use and the floor and ceiling an archive's recorded
/// parameters must lie within.
/// </summary>
public sealed class KeyDerivationPolicyTests
{
    private const int KiBPerMiB = 1024;

    [Theory]
    [InlineData(KeyDerivationAlgorithm.Argon2id, 256 * KiBPerMiB, 4)]
    [InlineData(KeyDerivationAlgorithm.Scrypt, 256 * KiBPerMiB, 1)]
    internal void GetDefault_ReturnsTheCostNewArchivesAreWrittenWith_WhichThePolicyAccepts(
        KeyDerivationAlgorithm algorithm,
        int memorySize,
        int iterations
    )
    {
        var parameters = KeyDerivationPolicy.GetDefault(algorithm);

        Assert.Equal(new KeyDerivationParameters(memorySize, iterations), parameters);
        Assert.True(KeyDerivationPolicy.IsAccepted(algorithm, parameters));
    }

    [Fact]
    internal void GetDefault_WithUndefinedAlgorithm_Throws()
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => KeyDerivationPolicy.GetDefault((KeyDerivationAlgorithm)2)
        );

        Assert.Equal("algorithm", exception.ParamName);
    }

    [Theory]
    [InlineData(64 * KiBPerMiB, 1, true)]
    [InlineData(64 * KiBPerMiB - 1, 1, false)]
    [InlineData(2048 * KiBPerMiB, 16, true)]
    [InlineData(2048 * KiBPerMiB + 1, 16, false)]
    [InlineData(100_000, 3, true)]
    [InlineData(256 * KiBPerMiB, 0, false)]
    [InlineData(256 * KiBPerMiB, 17, false)]
    [InlineData(-1, 4, false)]
    [InlineData(256 * KiBPerMiB, -1, false)]
    internal void IsAccepted_ForArgon2id_AcceptsExactlyTheRangeFromFloorToCeiling(
        int memorySize,
        int iterations,
        bool expected
    )
    {
        Assert.Equal(
            expected,
            KeyDerivationPolicy.IsAccepted(KeyDerivationAlgorithm.Argon2id, new(memorySize, iterations))
        );
    }

    [Theory]
    [InlineData(128 * KiBPerMiB, 1, true)]
    [InlineData(64 * KiBPerMiB, 1, false)]
    [InlineData(128 * KiBPerMiB - 1, 1, false)]
    [InlineData(2048 * KiBPerMiB, 4, true)]
    [InlineData(4096 * KiBPerMiB, 1, false)]
    [InlineData(192 * KiBPerMiB, 1, false)]
    [InlineData(128 * KiBPerMiB + 1, 1, false)]
    [InlineData(256 * KiBPerMiB, 0, false)]
    [InlineData(256 * KiBPerMiB, 5, false)]
    [InlineData(int.MinValue, 1, false)]
    internal void IsAccepted_ForScrypt_AcceptsOnlyPowersOfTwoFromFloorToCeiling(
        int memorySize,
        int iterations,
        bool expected
    )
    {
        Assert.Equal(
            expected,
            KeyDerivationPolicy.IsAccepted(KeyDerivationAlgorithm.Scrypt, new(memorySize, iterations))
        );
    }

    [Fact]
    internal void IsAccepted_ForUndefinedAlgorithm_RefusesEvenSoundParameters()
    {
        Assert.False(KeyDerivationPolicy.IsAccepted((KeyDerivationAlgorithm)2, new(256 * KiBPerMiB, 4)));
    }

    [Fact]
    internal void FormatFixedParameters_AreTheOnesExistingArchivesWereDerivedWith()
    {
        Assert.Equal(1, KeyDerivationPolicy.Argon2idParallelism);
        Assert.Equal(8, KeyDerivationPolicy.ScryptBlockSize);
        Assert.Equal(2 * EncryptionConstants.SaltSize, KeyDerivationPolicy.ScryptSaltSize);
    }
}
