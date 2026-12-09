using System.Security.Cryptography;

using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Infrastructure.Algorithms.KeyDerivation;

namespace BackupZCrypt.Test.Unit.Infrastructure.Algorithms.KeyDerivation;

/// <summary>
/// Unit tests for the key-derivation strategies (Argon2id and scrypt).
/// </summary>
/// <remarks>
/// Each strategy wraps its provider's failures in a <see cref="CryptographicException"/>, the only
/// exception type the layers above expect from a key derivation: a raw provider exception escaping is
/// mapped to "unexpected error" instead of a password or KDF problem, and the inner exception has to
/// survive because a derivation failure is otherwise undiagnosable from the message alone. A null
/// password is simply the cheapest way to make a derivation fail - it fails before the derivation
/// starts, so not a single round of the function is computed.
/// </remarks>
public sealed class KeyDerivationStrategyTests
{
    /// <summary>
    /// The passphrase every derivation starts from; its exact value is irrelevant beyond being fixed.
    /// </summary>
    private const string Password = "correct horse battery staple";

    /// <summary>
    /// The requested key length in bytes, taken from the production master-key size.
    /// </summary>
    private const int KeySizeBytes = EncryptionConstants.KeySize / 8;

    /// <summary>
    /// A fixed 16-byte salt matching <see cref="EncryptionConstants.SaltSize"/>, hard-coded so
    /// derivations repeat exactly across runs.
    /// </summary>
    private static readonly byte[] Salt =
    [
        0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08,
        0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F, 0x10,
    ];

    /// <summary>
    /// Supplies the algorithm of every production key-derivation function as a test case so all of
    /// them satisfy the same contract. Exposed publicly because <c>[MemberData]</c> sources must be
    /// public and static, and declared as a property so it is not mistaken for an untagged test
    /// method; each case carries the algorithm rather than the strategy so the runner can serialize it.
    /// </summary>
    /// <value>One algorithm per supported key-derivation function.</value>
    public static TheoryData<KeyDerivationAlgorithm> Kdfs =>
        [.. CreateKdfs().Select(static kdf => kdf.Id)];

    /// <summary>
    /// Builds one instance of every production key-derivation function.
    /// </summary>
    /// <returns>One strategy instance per supported key-derivation algorithm.</returns>
    private static IKeyDerivationAlgorithmStrategy[] CreateKdfs()
    {
        return
        [
            new Argon2IdKeyDerivationStrategy(),
            new ScryptKeyDerivationStrategy(),
        ];
    }

    /// <summary>
    /// Creates the production key-derivation function that implements an algorithm.
    /// </summary>
    /// <param name="algorithm">The algorithm a theory case names.</param>
    /// <returns>A fresh instance of the strategy.</returns>
    private static IKeyDerivationAlgorithmStrategy KdfFor(KeyDerivationAlgorithm algorithm)
    {
        return CreateKdfs().Single(kdf => kdf.Id == algorithm);
    }

    [Theory]
    [MemberData(nameof(Kdfs))]
    internal void DeriveKey_FillsTheKeyDeterministically_AndIsSensitiveToSaltAndPassword(
        KeyDerivationAlgorithm algorithm
    )
    {
        var kdf = KdfFor(algorithm);

        var key = Derive(kdf, Password, Salt);

        Assert.Contains(key, static b => b != 0);

        var keyAgain = Derive(kdf, Password, Salt);
        Assert.Equal(key, keyAgain);

        var otherSalt = (byte[])Salt.Clone();
        otherSalt[0] ^= 0xFF;
        var keyOtherSalt = Derive(kdf, Password, otherSalt);
        Assert.NotEqual(key, keyOtherSalt);

        var keyOtherPassword = Derive(kdf, Password + "!", Salt);
        Assert.NotEqual(key, keyOtherPassword);
    }

    [Theory]
    [MemberData(nameof(Kdfs))]
    internal void DeriveKey_WhenDerivationFails_ReportsACryptographicExceptionThatKeepsTheCauseAndZeroesTheKey(
        KeyDerivationAlgorithm algorithm
    )
    {
        var kdf = KdfFor(algorithm);
        var key = Enumerable.Repeat((byte)0xAB, KeySizeBytes).ToArray();

        var error = Assert.Throws<CryptographicException>(
            () => kdf.DeriveKey(null!, Salt, KeyDerivationPolicy.GetDefault(algorithm), key)
        );

        Assert.Multiple(
            () => Assert.NotNull(error.InnerException),
            () => Assert.All(key, static b => Assert.Equal(0, b))
        );
    }

    [Fact]
    internal void DeriveKey_Argon2id_DependsOnTheMemoryAndIterationCosts()
    {
        var kdf = KdfFor(KeyDerivationAlgorithm.Argon2id);
        KeyDerivationParameters cheapest = new(
            KeyDerivationPolicy.Argon2idMinimumMemorySize,
            KeyDerivationPolicy.Argon2idMinimumIterations
        );

        var key = Derive(kdf, Password, Salt, cheapest);
        var keyMoreMemory = Derive(kdf, Password, Salt, cheapest with { MemorySize = cheapest.MemorySize * 2 });
        var keyMoreIterations = Derive(kdf, Password, Salt, cheapest with { Iterations = cheapest.Iterations + 1 });

        Assert.Multiple(
            () => Assert.NotEqual(key, keyMoreMemory),
            () => Assert.NotEqual(key, keyMoreIterations),
            () => Assert.NotEqual(keyMoreMemory, keyMoreIterations)
        );
    }

    [Theory]
    [MemberData(nameof(Kdfs))]
    internal void DeriveKey_WithASaltOtherThan16Bytes_ReportsACryptographicExceptionAndZeroesTheKey(
        KeyDerivationAlgorithm algorithm
    )
    {
        var kdf = KdfFor(algorithm);
        int[] saltLengths =
        [
            0,
            EncryptionConstants.SaltSize - 1,
            EncryptionConstants.SaltSize + 1,
            KeyDerivationPolicy.ScryptSaltSize,
        ];

        Assert.All(
            saltLengths,
            length =>
            {
                var key = Enumerable.Repeat((byte)0xAB, KeySizeBytes).ToArray();

                _ = Assert.Throws<CryptographicException>(
                    () => kdf.DeriveKey(Password, new byte[length], KeyDerivationPolicy.GetDefault(algorithm), key)
                );
                Assert.All(key, static b => Assert.Equal(0, b));
            }
        );
    }

    [Fact]
    internal void DeriveKey_Scrypt_DependsOnTheMemoryAndIterationCosts()
    {
        var kdf = KdfFor(KeyDerivationAlgorithm.Scrypt);
        KeyDerivationParameters cheapest = new(
            KeyDerivationPolicy.ScryptMinimumMemorySize,
            KeyDerivationPolicy.ScryptMinimumIterations
        );

        var key = Derive(kdf, Password, Salt, cheapest);
        var keyMoreMemory = Derive(kdf, Password, Salt, cheapest with { MemorySize = cheapest.MemorySize * 2 });
        var keyMoreIterations = Derive(kdf, Password, Salt, cheapest with { Iterations = cheapest.Iterations + 1 });

        Assert.Multiple(
            () => Assert.NotEqual(key, keyMoreMemory),
            () => Assert.NotEqual(key, keyMoreIterations),
            () => Assert.NotEqual(keyMoreMemory, keyMoreIterations)
        );
    }

    /// <summary>
    /// Pins the scrypt strategy to the scrypt of RFC 7914 with the memory cost as N, a block size r of
    /// 8, the iteration cost as p, and the salt padded with zero bytes to 32. The expected keys were
    /// computed with an implementation independent of libsodium (OpenSSL, through Node.js), so they
    /// show that any scrypt implementation reproduces the keys these archives are written with.
    /// </summary>
    /// <param name="iterations">The iteration cost, which is the scrypt parallelization p.</param>
    /// <param name="expectedHex">The key the independent implementation derives.</param>
    [Theory]
    [InlineData(1, "7f2d2bebf125971c2ba107aeed292addc98d54151956df62d9401b3987679371")]
    [InlineData(2, "2783994d6cddbb25dd6198441ca12eaf4cbbabbcb61f438ae0f90470362bee84")]
    internal void DeriveKey_Scrypt_MatchesAnIndependentScryptOverTheZeroPaddedSalt(int iterations, string expectedHex)
    {
        var kdf = KdfFor(KeyDerivationAlgorithm.Scrypt);

        var key = Derive(kdf, Password, Salt, new(KeyDerivationPolicy.ScryptMinimumMemorySize, iterations));

        Assert.Equal(expectedHex, Convert.ToHexStringLower(key));
    }

    /// <summary>
    /// Derives a key of the production master-key size into a new array.
    /// </summary>
    /// <param name="kdf">The strategy to derive with.</param>
    /// <param name="password">The password.</param>
    /// <param name="salt">The salt.</param>
    /// <param name="parameters">The cost parameters, or the defaults of the function when <see langword="null"/>.</param>
    /// <returns>The derived key.</returns>
    private static byte[] Derive(
        IKeyDerivationAlgorithmStrategy kdf,
        string password,
        byte[] salt,
        KeyDerivationParameters? parameters = null
    )
    {
        var key = new byte[KeySizeBytes];
        kdf.DeriveKey(password, salt, parameters ?? KeyDerivationPolicy.GetDefault(kdf.Id), key);
        return key;
    }
}
