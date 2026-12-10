using System.Security.Cryptography;
using System.Text;

using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Infrastructure.Algorithms.KeyDerivation;
using BackupZCrypt.UnitTests.Infrastructure.Support;

namespace BackupZCrypt.UnitTests.Infrastructure.Algorithms.KeyDerivation;

/// <summary>
/// Tests the scrypt master key derivation: that it is the scrypt of RFC 7914 over the zero-padded
/// master salt, which any implementation reproduces, and that it leaves no partial key behind when it
/// fails.
/// </summary>
public sealed class ScryptKeyDerivationStrategyTests
{
    private static readonly byte[] Salt = [.. Enumerable.Range(0xA0, 16).Select(static i => (byte)i)];

    private readonly ScryptKeyDerivationStrategy strategy = new();

    [Theory]
    [InlineData("p\u00E4ssword", 1024, 1)]
    [InlineData("correct horse battery staple", 1024, 2)]
    [InlineData("", 2048, 1)]
    internal void DeriveKey_IsRfc7914ScryptWithBlockSize8OverTheMasterSaltPaddedWithZeros(
        string password,
        int memorySize,
        int iterations
    )
    {
        Assert.Equal(
            Convert.FromHexString(
                "77d6576238657b203b19ca42c18a0497f16b4844e3074ae8dfdffa3fede21442"
                    + "fcd0069ded0948f8326a753a0fc81f17e8d3e0fb2e0d3628cf35e20c38d18906"
            ),
            ScryptReference.Derive([], [], 16, 1, 1, 64)
        );

        var key = this.Derive(password, Salt, memorySize, iterations);

        Assert.Equal(
            ScryptReference.Derive(Encoding.UTF8.GetBytes(password), [.. Salt, .. new byte[16]], memorySize, 8, iterations, 32),
            key
        );
    }

    [Fact]
    internal void DeriveKey_ReadsAnUnpairedSurrogateAsTheReplacementCharacter()
    {
        var withSurrogate = this.Derive("pass" + '\uD800' + "word", Salt, 1024, 1);

        Assert.Equal(this.Derive("pass\uFFFDword", Salt, 1024, 1), withSurrogate);
        Assert.NotEqual(this.Derive("password", Salt, 1024, 1), withSurrogate);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    [InlineData(17)]
    [InlineData(32)]
    internal void DeriveKey_WithASaltThatIsNot16Bytes_FailsWithoutLeavingAKey(int saltLength)
    {
        var key = Filled(32);

        var exception = Assert.Throws<CryptographicException>(
            () => this.strategy.DeriveKey("password", new byte[saltLength], new KeyDerivationParameters(1024, 1), key)
        );

        Assert.Equal("salt", Assert.IsType<ArgumentException>(exception.InnerException).ParamName);
        Assert.DoesNotContain(key, static b => b != 0);
    }

    [Theory]
    [InlineData(1000, 1)]
    [InlineData(0, 1)]
    [InlineData(1024, 0)]
    internal void DeriveKey_WithParametersScryptRejects_FailsWithoutLeavingAKey(int memorySize, int iterations)
    {
        var key = Filled(32);

        var exception = Assert.Throws<CryptographicException>(
            () => this.strategy.DeriveKey("password", Salt, new KeyDerivationParameters(memorySize, iterations), key)
        );

        Assert.NotNull(exception.InnerException);
        Assert.DoesNotContain(key, static b => b != 0);
    }

    private static byte[] Filled(int length)
    {
        var bytes = new byte[length];
        bytes.AsSpan().Fill(0xAA);
        return bytes;
    }

    private byte[] Derive(string password, byte[] salt, int memorySize, int iterations)
    {
        var key = new byte[32];
        this.strategy.DeriveKey(password, salt, new KeyDerivationParameters(memorySize, iterations), key);
        return key;
    }
}
