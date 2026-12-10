using System.Security.Cryptography;

using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Infrastructure.Algorithms.KeyDerivation;

namespace BackupZCrypt.UnitTests.Infrastructure.Algorithms.KeyDerivation;

/// <summary>
/// Tests the Argon2id master key derivation: that it reproduces the keys archives were derived with,
/// depends on every input, and leaves no partial key behind when it fails.
/// </summary>
public sealed class Argon2IdKeyDerivationStrategyTests
{
    private static readonly byte[] Salt = [.. Enumerable.Range(0x10, 16).Select(static i => (byte)i)];

    private readonly Argon2IdKeyDerivationStrategy strategy = new();

    [Theory]
    [InlineData("p\u00E4ssword", 1024, 1, "b20734b3e3e4b395ec3ab0235cea4e971ed091b968c247b844f5a10949eca8cb")]
    [InlineData("correct horse battery staple", 2048, 3, "5440bb57e70e26db1ad008e1c22797644aeed84237cc298f8ec8c07883a8c413")]
    internal void DeriveKey_ReproducesTheKeyOfASingleLaneArgon2idOverTheUtf8Password(
        string password,
        int memorySize,
        int iterations,
        string expectedKey
    )
    {
        Assert.Equal(expectedKey, Convert.ToHexStringLower(this.Derive(password, Salt, memorySize, iterations)));
    }

    [Theory]
    [InlineData("password")]
    [InlineData("salt")]
    [InlineData("memory")]
    [InlineData("iterations")]
    internal void DeriveKey_DependsOnEveryInput(string changed)
    {
        var key = this.Derive("password", Salt, 1024, 1);

        var otherKey = changed switch
        {
            "password" => this.Derive("Password", Salt, 1024, 1),
            "salt" => this.Derive("password", [.. Salt[..^1], 0], 1024, 1),
            "memory" => this.Derive("password", Salt, 1025, 1),
            _ => this.Derive("password", Salt, 1024, 2),
        };

        Assert.NotEqual(key, otherKey);
        Assert.Equal(key, this.Derive("password", Salt, 1024, 1));
    }

    [Fact]
    internal void DeriveKey_ReadsAnUnpairedSurrogateAsTheReplacementCharacter()
    {
        var withSurrogate = this.Derive("pass" + '\uDC00' + "word", Salt, 1024, 1);

        Assert.Equal(this.Derive("pass\uFFFDword", Salt, 1024, 1), withSurrogate);
        Assert.NotEqual(this.Derive("password", Salt, 1024, 1), withSurrogate);
    }

    [Theory]
    [InlineData(16, 0, 1)]
    [InlineData(16, 1024, 0)]
    [InlineData(8, 1024, 1)]
    [InlineData(0, 1024, 1)]
    internal void DeriveKey_WithInputsArgon2idRejects_FailsWithoutLeavingAKey(int saltLength, int memorySize, int iterations)
    {
        var key = new byte[32];
        key.AsSpan().Fill(0xAA);

        var exception = Assert.Throws<CryptographicException>(
            () => this.strategy.DeriveKey("password", new byte[saltLength], new KeyDerivationParameters(memorySize, iterations), key)
        );

        Assert.NotNull(exception.InnerException);
        Assert.DoesNotContain(key, static b => b != 0);
    }

    private byte[] Derive(string password, byte[] salt, int memorySize, int iterations)
    {
        var key = new byte[32];
        this.strategy.DeriveKey(password, salt, new KeyDerivationParameters(memorySize, iterations), key);
        return key;
    }
}
