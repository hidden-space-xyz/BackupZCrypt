using System.Security.Cryptography;
using System.Text;

using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Infrastructure.Algorithms.Encryption;
using BackupZCrypt.Test.Common;

namespace BackupZCrypt.Test.Unit.Infrastructure.Algorithms.Encryption;

/// <summary>
/// Unit tests for the authenticated encryption strategies.
/// </summary>
/// <remarks>
/// Nearly every case runs against both production ciphers, so each of them satisfies the tampering and
/// length-guard contracts they share. Every nonce and tag is sized by the archive format's
/// <see cref="EncryptionConstants.GetNonceSize"/> and <see cref="EncryptionConstants.GetTagSize"/>,
/// so a cipher whose sizes drift from the format fails here rather than on a user's archive.
/// </remarks>
public sealed class EncryptionStrategyTests
{
    /// <summary>
    /// The bytes of a fixed 32-byte key matching the production key size of
    /// <see cref="EncryptionConstants.KeySize"/> bits, imported as a key of every cipher under test.
    /// </summary>
    private static readonly byte[] RawKey =
    [
        0x00, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77,
        0x88, 0x99, 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF,
        0x0F, 0x1E, 0x2D, 0x3C, 0x4B, 0x5A, 0x69, 0x78,
        0x87, 0x96, 0xA5, 0xB4, 0xC3, 0xD2, 0xE1, 0xF0,
    ];

    /// <summary>
    /// Arbitrary associated data bound into the authentication tag but left out of the ciphertext.
    /// </summary>
    private static readonly byte[] AssociatedData = [0xDE, 0xAD, 0xBE, 0xEF];

    /// <summary>
    /// Gets the algorithm of every production AEAD cipher as a one-parameter theory case, so all of
    /// them satisfy the same contract.
    /// </summary>
    /// <remarks>
    /// A member data source has to be public and static for xUnit to reach it; it only lists the
    /// algorithms of <see cref="RealCiphers"/>, which stays private for the one test that walks the
    /// ciphers itself. Each case carries the algorithm rather than the strategy, so the runner can
    /// serialize it and report every cipher as its own row.
    /// </remarks>
    public static TheoryData<EncryptionAlgorithm> RealCipherCases =>
        [.. RealCiphers().Select(static cipher => cipher.Id)];

    /// <summary>
    /// Gets a published test vector for every production cipher: the key, nonce, associated data,
    /// and plaintext as hex, and the expected ciphertext with its tag appended.
    /// </summary>
    /// <remarks>
    /// The AEGIS-256 case is test vector 1 of the IRTF AEGIS draft with its 256-bit tag; the
    /// XChaCha20-Poly1305 case is the AEAD test vector of the IRTF XChaCha draft. Matching them proves
    /// each strategy runs exactly the standard cipher its identifier names.
    /// </remarks>
    public static TheoryData<EncryptionAlgorithm, string, string, string, string, string> KnownAnswerCases =>
        new()
        {
            {
                EncryptionAlgorithm.Aegis256,
                "1001000000000000000000000000000000000000000000000000000000000000",
                "1000020000000000000000000000000000000000000000000000000000000000",
                string.Empty,
                "00000000000000000000000000000000",
                "754fc3d8c973246dcc6d741412a4b236"
                    + "1181a1d18091082bf0266f66297d167d2e68b845f61a3b0527d31fc7b7b89f13"
            },
            {
                EncryptionAlgorithm.XChaCha20Poly1305,
                "808182838485868788898a8b8c8d8e8f909192939495969798999a9b9c9d9e9f",
                "404142434445464748494a4b4c4d4e4f5051525354555657",
                "50515253c0c1c2c3c4c5c6c7",
                Convert.ToHexStringLower(
                    Encoding.ASCII.GetBytes(
                        "Ladies and Gentlemen of the class of '99: If I could offer you only one tip for "
                            + "the future, sunscreen would be it."
                    )
                ),
                "bd6d179d3e83d43b9576579493c0e939572a1700252bfaccbed2902c21396cbb731c7f1b0b4aa6440bf3a82f"
                    + "4eda7e39ae64c6708c54c216cb96b72e1213b4522f8c9ba40db5d945b11b69b982c1bb9e3f3fac2bc369488f"
                    + "76b2383565d3fff921f9664c97637da9768812f615c68b13b52e"
                    + "c0875924c1c7987947deafd8780acf49"
            },
        };

    /// <summary>
    /// Creates the production cipher that implements an algorithm.
    /// </summary>
    /// <param name="algorithm">The algorithm a theory case names.</param>
    /// <returns>A fresh instance of the cipher.</returns>
    private static IEncryptionAlgorithmStrategy CipherFor(EncryptionAlgorithm algorithm)
    {
        return RealCiphers().Single(cipher => cipher.Id == algorithm);
    }

    /// <summary>
    /// Imports <see cref="RawKey"/> as a key of a cipher.
    /// </summary>
    /// <param name="algorithm">The cipher the key is for.</param>
    /// <returns>The key, owned and disposed of by the caller.</returns>
    private static IEncryptionKey KeyFor(EncryptionAlgorithm algorithm)
    {
        return TestKeys.Import(algorithm, RawKey);
    }

    /// <summary>
    /// Supplies every production AEAD cipher as a test case so all of them satisfy the same contract.
    /// </summary>
    /// <returns>One strategy instance per supported encryption algorithm.</returns>
    private static IEnumerable<IEncryptionAlgorithmStrategy> RealCiphers()
    {
        return
        [
            new Aegis256EncryptionStrategy(),
            new XChaCha20Poly1305EncryptionStrategy(),
        ];
    }

    /// <summary>
    /// Builds a fixed nonce of the size the archive format gives the cipher. Tests deliberately reuse
    /// it for reproducibility; production draws a fresh random nonce for every encryption.
    /// </summary>
    /// <param name="algorithm">The cipher the nonce is for.</param>
    /// <returns>A nonce of <see cref="EncryptionConstants.GetNonceSize"/> bytes.</returns>
    private static byte[] NonceFor(EncryptionAlgorithm algorithm)
    {
        return [.. Enumerable.Range(0x10, EncryptionConstants.GetNonceSize(algorithm)).Select(static i => (byte)i)];
    }

    /// <summary>
    /// Produces plaintext from a fixed seed so a failing case reproduces byte for byte.
    /// </summary>
    /// <param name="length">The number of bytes to produce.</param>
    /// <param name="seed">The seed that makes the sequence deterministic.</param>
    /// <returns>A buffer of pseudo-random bytes.</returns>
    private static byte[] RandomBytes(int length, int seed)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    [Theory]
    [MemberData(nameof(KnownAnswerCases))]
    internal void EncryptAndDecrypt_PublishedTestVector_MatchTheStandardCipher(
        EncryptionAlgorithm algorithm,
        string keyHex,
        string nonceHex,
        string associatedDataHex,
        string plaintextHex,
        string expectedHex
    )
    {
        var cipher = CipherFor(algorithm);
        using var key = TestKeys.Import(algorithm, Convert.FromHexString(keyHex));
        var nonce = Convert.FromHexString(nonceHex);
        var associatedData = Convert.FromHexString(associatedDataHex);
        var plaintext = Convert.FromHexString(plaintextHex);

        var ciphertext = cipher.EncryptToArray(plaintext, key, nonce, associatedData);

        Assert.Multiple(
            () => Assert.Equal(expectedHex, Convert.ToHexStringLower(ciphertext)),
            () => Assert.Equal(plaintext, cipher.DecryptToArray(Convert.FromHexString(expectedHex), key, nonce, associatedData))
        );
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256, 32, 32)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, 24, 16)]
    internal void Sizes_AreTheOnesTheArchiveFormatGivesTheCipher(
        EncryptionAlgorithm algorithm,
        int nonceSize,
        int tagSize
    )
    {
        var cipher = CipherFor(algorithm);
        using var key = KeyFor(algorithm);
        var plaintext = RandomBytes(100, seed: 3);

        var ciphertext = cipher.EncryptToArray(plaintext, key, NonceFor(algorithm), AssociatedData);

        Assert.Multiple(
            () => Assert.Equal(nonceSize, EncryptionConstants.GetNonceSize(algorithm)),
            () => Assert.Equal(tagSize, EncryptionConstants.GetTagSize(algorithm)),
            () => Assert.Equal(plaintext.Length + tagSize, ciphertext.Length)
        );
    }

    [Theory]
    [MemberData(nameof(RealCipherCases))]
    internal void EncryptAndDecrypt_NonceOfAnyOtherSize_IsRefused(EncryptionAlgorithm algorithm)
    {
        var cipher = CipherFor(algorithm);
        using var key = KeyFor(algorithm);
        var nonce = NonceFor(algorithm);
        var plaintext = RandomBytes(64, seed: 4);
        var ciphertext = cipher.EncryptToArray(plaintext, key, nonce, AssociatedData);
        byte[][] wrongNonces =
        [
            nonce[..^1],
            [.. nonce, 0x00],
            NonceFor(RealCiphers().First(other => other.Id != algorithm).Id),
        ];

        Assert.All(
            wrongNonces,
            wrongNonce =>
            {
                _ = Assert.ThrowsAny<ArgumentException>(
                    () => cipher.EncryptToArray(plaintext, key, wrongNonce, AssociatedData)
                );
                _ = Assert.ThrowsAny<ArgumentException>(
                    () => cipher.DecryptToArray(ciphertext, key, wrongNonce, AssociatedData)
                );
            }
        );
    }

    [Theory]
    [MemberData(nameof(RealCipherCases))]
    internal void Decrypt_DestinationOfAnyOtherLength_IsRefused(EncryptionAlgorithm algorithm)
    {
        var cipher = CipherFor(algorithm);
        using var key = KeyFor(algorithm);
        var nonce = NonceFor(algorithm);
        var ciphertext = cipher.EncryptToArray(RandomBytes(64, seed: 6), key, nonce, AssociatedData);

        Assert.Multiple(
            () => Assert.Throws<ArgumentException>(() => cipher.DecryptChunk(ciphertext, key, nonce, AssociatedData, new byte[63])),
            () => Assert.Throws<ArgumentException>(() => cipher.DecryptChunk(ciphertext, key, nonce, AssociatedData, new byte[65]))
        );
    }

    [Theory]
    [MemberData(nameof(RealCipherCases))]
    internal void Decrypt_TamperedCiphertext_LeavesNothingUnauthenticatedInTheDestination(EncryptionAlgorithm algorithm)
    {
        var cipher = CipherFor(algorithm);
        using var key = KeyFor(algorithm);
        var nonce = NonceFor(algorithm);
        var ciphertext = cipher.EncryptToArray(RandomBytes(64, seed: 7), key, nonce, AssociatedData);
        ciphertext[3] ^= 0x01;
        var destination = new byte[64];
        Array.Fill(destination, (byte)0xEE);

        _ = Assert.Throws<CryptographicException>(() => cipher.DecryptChunk(ciphertext, key, nonce, AssociatedData, destination));

        Assert.All(destination, static b => Assert.Equal(0, b));
    }

    [Theory]
    [MemberData(nameof(RealCipherCases))]
    internal void Roundtrip_RecoversPlaintext_AcrossSizes(EncryptionAlgorithm algorithm)
    {
        var cipher = CipherFor(algorithm);
        using var key = KeyFor(algorithm);
        var nonce = NonceFor(algorithm);

        int[] sizes = [0, 1, 1024, 64 * 1024];

        foreach (var plaintext in sizes.Select(size => RandomBytes(size, seed: 1000 + size)))
        {
            var ciphertext = cipher.EncryptToArray(plaintext, key, nonce, AssociatedData);
            var decrypted = cipher.DecryptToArray(ciphertext, key, nonce, AssociatedData);

            Assert.Equal(plaintext, decrypted);
        }
    }

    [Theory]
    [MemberData(nameof(RealCipherCases))]
    internal void Ciphertext_AppendsTag_AndDiffersFromPlaintext(EncryptionAlgorithm algorithm)
    {
        var cipher = CipherFor(algorithm);
        using var key = KeyFor(algorithm);

        var plaintext = RandomBytes(1024, seed: 7);

        var ciphertext = cipher.EncryptToArray(plaintext, key, NonceFor(algorithm), AssociatedData);

        Assert.Equal(plaintext.Length + EncryptionConstants.GetTagSize(algorithm), ciphertext.Length);

        var ciphertextBody = ciphertext[..plaintext.Length];
        Assert.NotEqual(plaintext, ciphertextBody);
    }

    [Theory]
    [MemberData(nameof(RealCipherCases))]
    internal void Encrypt_WritesTheCiphertextAndTagStraightIntoTheDestination(EncryptionAlgorithm algorithm)
    {
        var cipher = CipherFor(algorithm);
        using var key = KeyFor(algorithm);
        var nonce = NonceFor(algorithm);

        var plaintext = RandomBytes(1024, seed: 8);
        var buffer = new byte[4 + plaintext.Length + EncryptionConstants.GetTagSize(algorithm) + 4];
        Array.Fill(buffer, (byte)0x5A);

        cipher.EncryptChunk(plaintext, key, nonce, AssociatedData, buffer.AsSpan(4, buffer.Length - 8));

        Assert.Multiple(
            () => Assert.Equal(cipher.EncryptToArray(plaintext, key, nonce, AssociatedData), buffer[4..^4]),
            () => Assert.All(buffer[..4], static b => Assert.Equal(0x5A, b)),
            () => Assert.All(buffer[^4..], static b => Assert.Equal(0x5A, b))
        );
    }

    [Theory]
    [MemberData(nameof(RealCipherCases))]
    internal void Encrypt_DestinationNotExactlyTheCiphertextAndTag_IsRefusedAndLeftUntouched(
        EncryptionAlgorithm algorithm
    )
    {
        var cipher = CipherFor(algorithm);
        using var key = KeyFor(algorithm);
        var nonce = NonceFor(algorithm);

        var plaintext = RandomBytes(64, seed: 9);
        var exact = plaintext.Length + EncryptionConstants.GetTagSize(algorithm);
        var tooShort = new byte[exact - 1];
        var tooLong = new byte[exact + 1];
        Array.Fill(tooShort, (byte)0x5A);
        Array.Fill(tooLong, (byte)0x5A);

        Assert.Multiple(
            () => Assert.Throws<ArgumentException>(
                () => cipher.EncryptChunk(plaintext, key, nonce, AssociatedData, tooShort)
            ),
            () => Assert.Throws<ArgumentException>(
                () => cipher.EncryptChunk(plaintext, key, nonce, AssociatedData, tooLong)
            ),
            () => Assert.Throws<ArgumentException>(
                () => cipher.EncryptChunk(plaintext, key, nonce, AssociatedData, [])
            ),
            () => Assert.All(tooShort, static b => Assert.Equal(0x5A, b)),
            () => Assert.All(tooLong, static b => Assert.Equal(0x5A, b))
        );
    }

    [Theory]
    [MemberData(nameof(RealCipherCases))]
    internal void Encrypt_Failing_ZeroesTheDestination(EncryptionAlgorithm algorithm)
    {
        var cipher = CipherFor(algorithm);
        using var key = KeyFor(algorithm);

        var plaintext = RandomBytes(64, seed: 10);
        var destination = new byte[plaintext.Length + EncryptionConstants.GetTagSize(algorithm)];
        Array.Fill(destination, (byte)0x5A);

        _ = Assert.ThrowsAny<ArgumentException>(
            () => cipher.EncryptChunk(plaintext, key, [], AssociatedData, destination)
        );

        Assert.All(destination, static b => Assert.Equal(0, b));
    }

    [Theory]
    [MemberData(nameof(RealCipherCases))]
    internal void Decrypt_WithWrongKey_Throws(EncryptionAlgorithm algorithm)
    {
        var cipher = CipherFor(algorithm);
        using var key = KeyFor(algorithm);
        var nonce = NonceFor(algorithm);

        var plaintext = RandomBytes(512, seed: 11);
        var ciphertext = cipher.EncryptToArray(plaintext, key, nonce, AssociatedData);

        var wrongKeyBytes = (byte[])RawKey.Clone();
        wrongKeyBytes[0] ^= 0xFF;
        using var wrongKey = TestKeys.Import(algorithm, wrongKeyBytes);

        _ = Assert.ThrowsAny<CryptographicException>(
            () => cipher.DecryptToArray(ciphertext, wrongKey, nonce, AssociatedData)
        );
    }

    [Theory]
    [MemberData(nameof(RealCipherCases))]
    internal void EncryptAndDecrypt_WithAKeyThisCipherDidNotCreate_AreRefused(EncryptionAlgorithm algorithm)
    {
        var cipher = CipherFor(algorithm);
        using var key = KeyFor(algorithm);
        var nonce = NonceFor(algorithm);

        var plaintext = RandomBytes(64, seed: 13);
        var ciphertext = cipher.EncryptToArray(plaintext, key, nonce, AssociatedData);
        using var otherCipherKey = KeyFor(RealCiphers().First(other => other.Id != algorithm).Id);
        IEncryptionKey[] wrongKeys = [otherCipherKey, new RecordingEncryptionKey(algorithm)];

        Assert.All(
            wrongKeys,
            wrongKey =>
            {
                _ = Assert.Throws<ArgumentException>(
                    () => cipher.EncryptToArray(plaintext, wrongKey, nonce, AssociatedData)
                );
                _ = Assert.Throws<ArgumentException>(
                    () => cipher.DecryptToArray(ciphertext, wrongKey, nonce, AssociatedData)
                );
            }
        );
    }

    [Theory]
    [MemberData(nameof(RealCipherCases))]
    internal void EncryptAndDecrypt_WithADisposedKey_AreRefusedAndLeaveNothingBehind(EncryptionAlgorithm algorithm)
    {
        var cipher = CipherFor(algorithm);
        var nonce = NonceFor(algorithm);
        var plaintext = RandomBytes(64, seed: 16);
        var key = KeyFor(algorithm);
        byte[] ciphertext;

        using (key)
        {
            ciphertext = cipher.EncryptToArray(plaintext, key, nonce, AssociatedData);
        }

        var destination = new byte[ciphertext.Length];
        Array.Fill(destination, (byte)0x5A);

        Assert.Multiple(
            () => Assert.Throws<ObjectDisposedException>(
                () => cipher.EncryptChunk(plaintext, key, nonce, AssociatedData, destination)
            ),
            () => Assert.Throws<ObjectDisposedException>(
                () => cipher.DecryptToArray(ciphertext, key, nonce, AssociatedData)
            ),
            () => Assert.All(destination, static b => Assert.Equal(0, b))
        );
    }

    [Theory]
    [MemberData(nameof(RealCipherCases))]
    internal void ExpandKey_IsHkdfSha256ExpandOfTheMasterKeyUnderTheContext(EncryptionAlgorithm algorithm)
    {
        var cipher = CipherFor(algorithm);
        var masterKey = RandomBytes(EncryptionConstants.KeySize / 8, seed: 91);
        var expected = new byte[EncryptionConstants.KeySize / 8];
        HKDF.Expand(HashAlgorithmName.SHA256, masterKey, expected, "context"u8);
        var nonce = NonceFor(algorithm);
        var plaintext = RandomBytes(64, seed: 92);

        using var expanded = cipher.ExpandKey(masterKey, "context"u8);
        using var reference = TestKeys.Import(algorithm, expected);

        Assert.Multiple(
            () => Assert.Equal(algorithm, expanded.Algorithm),
            () => Assert.Equal(
                cipher.EncryptToArray(plaintext, reference, nonce, AssociatedData),
                cipher.EncryptToArray(plaintext, expanded, nonce, AssociatedData)
            )
        );
    }

    [Theory]
    [MemberData(nameof(RealCipherCases))]
    internal void ExpandKey_OtherContextOrMasterKey_ExpandsAnotherKey(EncryptionAlgorithm algorithm)
    {
        var cipher = CipherFor(algorithm);
        var masterKey = RandomBytes(EncryptionConstants.KeySize / 8, seed: 93);
        var otherMasterKey = (byte[])masterKey.Clone();
        otherMasterKey[0] ^= 0xFF;
        var nonce = NonceFor(algorithm);
        var plaintext = RandomBytes(64, seed: 94);

        using var key = cipher.ExpandKey(masterKey, "chunk-encryption"u8);
        using var otherContextKey = cipher.ExpandKey(masterKey, "manifest-encryption"u8);
        using var otherMasterKeyKey = cipher.ExpandKey(otherMasterKey, "chunk-encryption"u8);

        Assert.Distinct(
            new[] { key, otherContextKey, otherMasterKeyKey }.Select(k =>
                Convert.ToHexString(cipher.EncryptToArray(plaintext, k, nonce, AssociatedData))
            )
        );
    }

    [Theory]
    [MemberData(nameof(RealCipherCases))]
    internal void ExpandKey_MasterKeyShorterThanTheHash_IsRefused(EncryptionAlgorithm algorithm)
    {
        var cipher = CipherFor(algorithm);

        _ = Assert.Throws<ArgumentException>(
            () => cipher.ExpandKey(new byte[(EncryptionConstants.KeySize / 8) - 1], "context"u8)
        );
    }

    [Theory]
    [MemberData(nameof(RealCipherCases))]
    internal void EncryptAndDecrypt_WithANullKey_ThrowArgumentNullException(EncryptionAlgorithm algorithm)
    {
        var cipher = CipherFor(algorithm);
        using var key = KeyFor(algorithm);
        var nonce = NonceFor(algorithm);

        var plaintext = RandomBytes(64, seed: 14);
        var ciphertext = cipher.EncryptToArray(plaintext, key, nonce, AssociatedData);

        Assert.Multiple(
            () => Assert.Throws<ArgumentNullException>(
                () => cipher.EncryptToArray(plaintext, null!, nonce, AssociatedData)
            ),
            () => Assert.Throws<ArgumentNullException>(
                () => cipher.DecryptToArray(ciphertext, null!, nonce, AssociatedData)
            )
        );
    }

    [Theory]
    [MemberData(nameof(RealCipherCases))]
    internal void Decrypt_WithWrongNonce_Throws(EncryptionAlgorithm algorithm)
    {
        var cipher = CipherFor(algorithm);
        using var key = KeyFor(algorithm);
        var nonce = NonceFor(algorithm);

        var plaintext = RandomBytes(512, seed: 12);
        var ciphertext = cipher.EncryptToArray(plaintext, key, nonce, AssociatedData);

        var wrongNonce = (byte[])nonce.Clone();
        wrongNonce[^1] ^= 0xFF;

        _ = Assert.ThrowsAny<CryptographicException>(
            () => cipher.DecryptToArray(ciphertext, key, wrongNonce, AssociatedData)
        );
    }

    [Theory]
    [MemberData(nameof(RealCipherCases))]
    internal void Decrypt_WithWrongAssociatedData_Throws(EncryptionAlgorithm algorithm)
    {
        var cipher = CipherFor(algorithm);
        using var key = KeyFor(algorithm);
        var nonce = NonceFor(algorithm);

        var plaintext = RandomBytes(512, seed: 13);
        var ciphertext = cipher.EncryptToArray(plaintext, key, nonce, AssociatedData);

        var wrongAad = (byte[])AssociatedData.Clone();
        wrongAad[0] ^= 0xFF;

        _ = Assert.ThrowsAny<CryptographicException>(
            () => cipher.DecryptToArray(ciphertext, key, nonce, wrongAad)
        );
    }

    [Theory]
    [MemberData(nameof(RealCipherCases))]
    internal void Decrypt_WithTamperedCiphertext_Throws(EncryptionAlgorithm algorithm)
    {
        var cipher = CipherFor(algorithm);
        using var key = KeyFor(algorithm);
        var nonce = NonceFor(algorithm);

        var plaintext = RandomBytes(512, seed: 14);
        var ciphertext = cipher.EncryptToArray(plaintext, key, nonce, AssociatedData);

        ciphertext[0] ^= 0x01;

        _ = Assert.ThrowsAny<CryptographicException>(
            () => cipher.DecryptToArray(ciphertext, key, nonce, AssociatedData)
        );
    }

    [Theory]
    [MemberData(nameof(RealCipherCases))]
    internal void Encrypt_WithDifferentNonce_ProducesDifferentCiphertext(
        EncryptionAlgorithm algorithm
    )
    {
        var cipher = CipherFor(algorithm);
        using var key = KeyFor(algorithm);
        var nonce = NonceFor(algorithm);

        var plaintext = RandomBytes(1024, seed: 15);

        var first = cipher.EncryptToArray(plaintext, key, nonce, AssociatedData);

        var otherNonce = (byte[])nonce.Clone();
        otherNonce[^1] ^= 0xFF;
        var second = cipher.EncryptToArray(plaintext, key, otherNonce, AssociatedData);

        Assert.NotEqual(first, second);
    }

    [Theory]
    [MemberData(nameof(RealCipherCases))]
    internal void Decrypt_CiphertextShorterThanTag_ThrowsAtTheLengthBoundary(
        EncryptionAlgorithm algorithm
    )
    {
        var cipher = CipherFor(algorithm);
        using var key = KeyFor(algorithm);
        var nonce = NonceFor(algorithm);
        var tagSize = EncryptionConstants.GetTagSize(algorithm);
        int[] undersizedLengths = [0, 1, 8, tagSize - 1];

        var tagOnly = cipher.EncryptToArray([], key, nonce, AssociatedData);

        Assert.Multiple(
            () => Assert.All(
                undersizedLengths,
                length => Assert.ThrowsAny<CryptographicException>(
                    () => cipher.DecryptToArray(new byte[length], key, nonce, AssociatedData)
                )
            ),
            () => Assert.Equal(tagSize, tagOnly.Length),
            () => Assert.Empty(cipher.DecryptToArray(tagOnly, key, nonce, AssociatedData))
        );
    }

    [Theory]
    [MemberData(nameof(RealCipherCases))]
    internal void Decrypt_TamperedTagOrTruncatedBody_ThrowsForEveryMutation(
        EncryptionAlgorithm algorithm
    )
    {
        var cipher = CipherFor(algorithm);
        using var key = KeyFor(algorithm);
        var nonce = NonceFor(algorithm);
        var tagSize = EncryptionConstants.GetTagSize(algorithm);

        var plaintext = RandomBytes(512, seed: 31);
        var ciphertext = cipher.EncryptToArray(plaintext, key, nonce, AssociatedData);

        var lastTagByteFlipped = (byte[])ciphertext.Clone();
        lastTagByteFlipped[^1] ^= 0x01;

        var firstTagByteFlipped = (byte[])ciphertext.Clone();
        firstTagByteFlipped[^tagSize] ^= 0x01;

        var bodyLength = ciphertext.Length - tagSize;
        var truncatedBody = new byte[ciphertext.Length - 1];
        ciphertext.AsSpan(0, bodyLength - 1).CopyTo(truncatedBody);
        ciphertext.AsSpan(bodyLength).CopyTo(truncatedBody.AsSpan(bodyLength - 1));

        Assert.Multiple(
            () => Assert.ThrowsAny<CryptographicException>(
                () => cipher.DecryptToArray(lastTagByteFlipped, key, nonce, AssociatedData)
            ),
            () => Assert.ThrowsAny<CryptographicException>(
                () => cipher.DecryptToArray(firstTagByteFlipped, key, nonce, AssociatedData)
            ),
            () => Assert.ThrowsAny<CryptographicException>(
                () => cipher.DecryptToArray(truncatedBody, key, nonce, AssociatedData)
            )
        );
    }

    [Theory]
    [MemberData(nameof(RealCipherCases))]
    internal void Encrypt_EmptyNonce_ThrowsArgumentException(EncryptionAlgorithm algorithm)
    {
        var cipher = CipherFor(algorithm);
        using var key = KeyFor(algorithm);

        _ = Assert.ThrowsAny<ArgumentException>(
            () => cipher.EncryptToArray(RandomBytes(64, seed: 51), key, [], AssociatedData)
        );
    }

    [Theory]
    [MemberData(nameof(RealCipherCases))]
    internal void Encrypt_SameKeyNonceAndPlaintext_ProducesIdenticalCiphertext(
        EncryptionAlgorithm algorithm
    )
    {
        var cipher = CipherFor(algorithm);
        using var key = KeyFor(algorithm);
        var nonce = NonceFor(algorithm);

        var plaintext = RandomBytes(1024, seed: 71);

        var first = cipher.EncryptToArray(plaintext, key, nonce, AssociatedData);
        var second = cipher.EncryptToArray(plaintext, key, nonce, AssociatedData);

        Assert.Equal(first, second);
    }

    [Fact]
    internal void Encrypt_SameInputsThroughEveryCipher_ProducesADistinctCiphertextPerAlgorithm()
    {
        var plaintext = RandomBytes(64, seed: 81);

        var ciphertexts = RealCiphers()
            .Select(cipher =>
            {
                using var key = KeyFor(cipher.Id);
                return Convert.ToHexString(cipher.EncryptToArray(plaintext, key, NonceFor(cipher.Id), AssociatedData));
            })
            .ToArray();

        Assert.Distinct(ciphertexts);
    }
}
