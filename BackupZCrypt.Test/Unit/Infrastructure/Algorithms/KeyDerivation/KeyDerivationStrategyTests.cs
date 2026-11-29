using System.Security.Cryptography;

using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Infrastructure.Algorithms.KeyDerivation;

namespace BackupZCrypt.Test.Unit.Infrastructure.Algorithms.KeyDerivation;

/// <summary>
/// Unit tests for the key-derivation strategies (Argon2id, PBKDF2, and scrypt).
/// </summary>
/// <remarks>
/// Each strategy wraps its provider's failures in a <see cref="CryptographicException"/>, the only
/// exception type the layers above expect from a key derivation: a raw provider exception escaping is
/// mapped to "unexpected error" instead of a password or KDF problem, and the inner exception has to
/// survive because a derivation failure is otherwise undiagnosable from the message alone. A null
/// password is simply the cheapest way to make a derivation fail - it fails on the first statement
/// inside the guarded block, so not a single round of PBKDF2, scrypt or Argon2id is computed.
/// </remarks>
public sealed class KeyDerivationStrategyTests
{
    /// <summary>
    /// The passphrase every derivation starts from; its exact value is irrelevant beyond being fixed.
    /// </summary>
    private const string Password = "correct horse battery staple";

    /// <summary>
    /// The requested key length in bits, taken from the production master-key size.
    /// </summary>
    private const int KeySizeBits = EncryptionConstants.KeySize;

    /// <summary>
    /// A fixed 32-byte salt matching <see cref="EncryptionConstants.SaltSize"/>, hard-coded so
    /// derivations repeat exactly across runs.
    /// </summary>
    private static readonly byte[] Salt =
    [
        0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08,
        0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F, 0x10,
        0x11, 0x12, 0x13, 0x14, 0x15, 0x16, 0x17, 0x18,
        0x19, 0x1A, 0x1B, 0x1C, 0x1D, 0x1E, 0x1F, 0x20,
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
            new Pbkdf2KeyDerivationStrategy(),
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
    internal void DeriveKey_DeterministicCorrectLength_AndSensitiveToSaltAndPassword(
        KeyDerivationAlgorithm algorithm
    )
    {
        var kdf = KdfFor(algorithm);

        var key = kdf.DeriveKey(Password, Salt, KeySizeBits);

        Assert.Equal(KeySizeBits / 8, key.Length);

        var keyAgain = kdf.DeriveKey(Password, Salt, KeySizeBits);
        Assert.Equal(key, keyAgain);

        var otherSalt = (byte[])Salt.Clone();
        otherSalt[0] ^= 0xFF;
        var keyOtherSalt = kdf.DeriveKey(Password, otherSalt, KeySizeBits);
        Assert.NotEqual(key, keyOtherSalt);

        var keyOtherPassword = kdf.DeriveKey(Password + "!", Salt, KeySizeBits);
        Assert.NotEqual(key, keyOtherPassword);
    }

    [Theory]
    [MemberData(nameof(Kdfs))]
    internal void DeriveKey_WhenDerivationFails_ReportsACryptographicExceptionThatKeepsTheCause(
        KeyDerivationAlgorithm algorithm
    )
    {
        var kdf = KdfFor(algorithm);

        var error = Assert.Throws<CryptographicException>(
            () => kdf.DeriveKey(null!, Salt, KeySizeBits)
        );

        Assert.NotNull(error.InnerException);
    }
}
