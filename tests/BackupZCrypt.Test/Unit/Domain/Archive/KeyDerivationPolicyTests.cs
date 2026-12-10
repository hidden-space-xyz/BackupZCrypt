using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Test.Unit.Domain.Archive;

/// <summary>
/// Unit tests for <see cref="KeyDerivationPolicy"/>: new archives derive their master key at the
/// default cost, and only parameters inside the floor and the ceiling of the function are accepted.
/// </summary>
public sealed class KeyDerivationPolicyTests
{
    [Fact]
    internal void GetDefault_Argon2id_IsAcceptedAndUsesTheConstantsItNames()
    {
        var parameters = KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Argon2id);

        Assert.Multiple(
            () => Assert.Equal(KeyDerivationPolicy.Argon2idMemorySize, parameters.MemorySize),
            () => Assert.Equal(KeyDerivationPolicy.Argon2idIterations, parameters.Iterations),
            () => Assert.True(KeyDerivationPolicy.IsAccepted(KeyDerivationAlgorithm.Argon2id, parameters))
        );
    }

    [Fact]
    internal void GetDefault_Scrypt_IsAcceptedAndUsesTheConstantsItNames()
    {
        var parameters = KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Scrypt);

        Assert.Multiple(
            () => Assert.Equal(KeyDerivationPolicy.ScryptMemorySize, parameters.MemorySize),
            () => Assert.Equal(KeyDerivationPolicy.ScryptIterations, parameters.Iterations),
            () => Assert.True(KeyDerivationPolicy.IsAccepted(KeyDerivationAlgorithm.Scrypt, parameters))
        );
    }

    [Fact]
    internal void GetDefault_UndefinedAlgorithm_Throws()
    {
        _ = Assert.Throws<ArgumentOutOfRangeException>(
            static () => KeyDerivationPolicy.GetDefault((KeyDerivationAlgorithm)99)
        );
    }

    [Theory]
    [InlineData(KeyDerivationPolicy.Argon2idMinimumMemorySize, KeyDerivationPolicy.Argon2idMinimumIterations)]
    [InlineData(KeyDerivationPolicy.Argon2idMaximumMemorySize, KeyDerivationPolicy.Argon2idMaximumIterations)]
    [InlineData(KeyDerivationPolicy.Argon2idMaximumMemorySize, KeyDerivationPolicy.Argon2idMinimumIterations)]
    internal void IsAccepted_Argon2idAtTheBoundsOfTheRange_IsTrue(int memorySize, int iterations)
    {
        Assert.True(
            KeyDerivationPolicy.IsAccepted(
                KeyDerivationAlgorithm.Argon2id,
                new KeyDerivationParameters(memorySize, iterations)
            )
        );
    }

    [Theory]
    [InlineData(KeyDerivationPolicy.Argon2idMinimumMemorySize - 1, 4)]
    [InlineData(KeyDerivationPolicy.Argon2idMaximumMemorySize + 1, 4)]
    [InlineData(-1, 4)]
    [InlineData(262144, KeyDerivationPolicy.Argon2idMinimumIterations - 1)]
    [InlineData(262144, KeyDerivationPolicy.Argon2idMaximumIterations + 1)]
    internal void IsAccepted_Argon2idOutsideTheRange_IsFalse(int memorySize, int iterations)
    {
        Assert.False(
            KeyDerivationPolicy.IsAccepted(
                KeyDerivationAlgorithm.Argon2id,
                new KeyDerivationParameters(memorySize, iterations)
            )
        );
    }

    [Theory]
    [InlineData(KeyDerivationPolicy.ScryptMinimumMemorySize, KeyDerivationPolicy.ScryptMinimumIterations)]
    [InlineData(KeyDerivationPolicy.ScryptMaximumMemorySize, KeyDerivationPolicy.ScryptMaximumIterations)]
    [InlineData(KeyDerivationPolicy.ScryptMaximumMemorySize, KeyDerivationPolicy.ScryptMinimumIterations)]
    [InlineData(512 * 1024, 2)]
    internal void IsAccepted_ScryptPowerOfTwoMemoryWithinTheRange_IsTrue(int memorySize, int iterations)
    {
        Assert.True(
            KeyDerivationPolicy.IsAccepted(
                KeyDerivationAlgorithm.Scrypt,
                new KeyDerivationParameters(memorySize, iterations)
            )
        );
    }

    [Theory]
    [InlineData(KeyDerivationPolicy.ScryptMinimumMemorySize / 2, 1)]
    [InlineData(KeyDerivationPolicy.ScryptMaximumMemorySize * 2, 1)]
    [InlineData(KeyDerivationPolicy.ScryptMinimumMemorySize + 1, 1)]
    [InlineData(3 * 64 * 1024, 1)]
    [InlineData(-1, 1)]
    [InlineData(262144, KeyDerivationPolicy.ScryptMinimumIterations - 1)]
    [InlineData(262144, KeyDerivationPolicy.ScryptMaximumIterations + 1)]
    internal void IsAccepted_ScryptOutsideTheRangeOrNotAPowerOfTwo_IsFalse(int memorySize, int iterations)
    {
        Assert.False(
            KeyDerivationPolicy.IsAccepted(
                KeyDerivationAlgorithm.Scrypt,
                new KeyDerivationParameters(memorySize, iterations)
            )
        );
    }

    [Fact]
    internal void IsAccepted_UndefinedAlgorithm_IsFalse()
    {
        Assert.False(
            KeyDerivationPolicy.IsAccepted(
                (KeyDerivationAlgorithm)99,
                KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Argon2id)
            )
        );
    }
}
