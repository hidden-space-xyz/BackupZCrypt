using System.Buffers.Binary;
using System.Security.Cryptography;

using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Infrastructure.Algorithms.Encryption;
using BackupZCrypt.Test.Common;

namespace BackupZCrypt.Test.Unit.Domain.Archive;

/// <summary>
/// Unit tests for <see cref="ManifestCodec"/>, the byte layout of the manifest file, exercised
/// without any file access. The committed archives in the format tests pin the layout itself; these
/// tests pin how the codec treats input it must refuse.
/// </summary>
public sealed class ManifestCodecTests
{
    /// <summary>
    /// The AEGIS-256 strategy most manifests in these tests are encrypted with.
    /// </summary>
    private readonly Aegis256EncryptionStrategy aegis = new();

    /// <summary>
    /// Gets every production cipher as a theory case, so the manifest layout holds for each of them.
    /// </summary>
    public static TheoryData<EncryptionAlgorithm> Ciphers =>
        [EncryptionAlgorithm.Aegis256, EncryptionAlgorithm.XChaCha20Poly1305];

    [Theory]
    [MemberData(nameof(Ciphers))]
    internal void Encrypt_ThenReadPreambleAndDecrypt_RoundTripsTheManifest(EncryptionAlgorithm algorithm)
    {
        var salt = SaltOf(7);
        using var key = KeyOf(9, algorithm);
        var manifest = Manifest(salt, algorithm);
        var encryption = StrategyFor(algorithm);

        var file = ManifestCodec.Encrypt(manifest, salt, key, algorithm, encryption);
        var preamble = ManifestCodec.ReadPreamble(file);
        var decrypted = ManifestCodec.Decrypt(preamble!, key, encryption);

        Assert.Multiple(
            () => Assert.Equal("BZC"u8.ToArray(), file[..3]),
            () => Assert.Equal(ManifestCodec.FormatVersion, file[3]),
            () => Assert.Equal((byte)algorithm, file[4]),
            () => Assert.Equal((byte)KeyDerivationAlgorithm.Argon2id, file[5]),
            () => Assert.Equal(Le32(KeyDerivationPolicy.Argon2idMemorySize), file[6..10]),
            () => Assert.Equal(Le32(KeyDerivationPolicy.Argon2idIterations), file[10..14]),
            () => Assert.Equal(Le32(KeyDerivationPolicy.Argon2idParallelism), file[14..18]),
            () => Assert.Equal(salt, file[18..ManifestCodec.PreambleHeaderSize]),
            () => Assert.True(ManifestCodec.IsSupported(file)),
            () => Assert.Equal(algorithm, preamble!.Algorithm),
            () => Assert.Equal(EncryptionConstants.GetNonceSize(algorithm), preamble!.Nonce.Length),
            () => Assert.Equal(
                file.Length - ManifestCodec.PreambleHeaderSize - EncryptionConstants.GetNonceSize(algorithm),
                preamble!.EncryptedPayload.Length
            ),
            () => Assert.Equal(manifest.Header, decrypted!.Header),
            () => Assert.Equal(manifest.MasterSalt, decrypted!.MasterSalt),
            () => Assert.Equal("a.txt", Assert.Single(decrypted!.Files).OriginalPath)
        );
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256, 34 + 32 + 32)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, 34 + 24 + 16)]
    internal void GetMinimumManifestSize_IsThePreambleAndTheNonceAndTagOfTheCipher(
        EncryptionAlgorithm algorithm,
        int expected
    )
    {
        Assert.Equal(expected, ManifestCodec.GetMinimumManifestSize(algorithm));
    }

    [Theory]
    [MemberData(nameof(Ciphers))]
    internal void TryIdentify_SupportedManifest_NamesItsCipher(EncryptionAlgorithm algorithm)
    {
        var file = SignedFile((byte)algorithm, (byte)KeyDerivationAlgorithm.Argon2id);

        var identified = ManifestCodec.TryIdentify(file.AsSpan(0, ManifestCodec.IdentificationSize), out var named);

        Assert.Multiple(
            () => Assert.True(identified),
            () => Assert.Equal(algorithm, named)
        );
    }

    [Fact]
    internal void TryIdentify_UnsupportedManifest_IsFalse()
    {
        var file = SignedFile(99, (byte)KeyDerivationAlgorithm.Argon2id);

        Assert.Multiple(
            () => Assert.False(ManifestCodec.TryIdentify(file, out _)),
            () => Assert.False(ManifestCodec.TryIdentify([], out _))
        );
    }

    [Fact]
    internal void ReadPreamble_FileShorterThanAPreamble_IsRejected()
    {
        var file = new byte[ManifestCodec.PreambleHeaderSize - 1];

        _ = Assert.Throws<InvalidDataException>(() => ManifestCodec.ReadPreamble(file));
    }

    [Theory]
    [MemberData(nameof(Ciphers))]
    internal void ReadPreamble_FileShorterThanThePreambleAndTheNonceOfItsCipher_IsRejected(
        EncryptionAlgorithm algorithm
    )
    {
        var file = SignedFile((byte)algorithm, (byte)KeyDerivationAlgorithm.Argon2id)[
            ..(ManifestCodec.PreambleHeaderSize + EncryptionConstants.GetNonceSize(algorithm) - 1)
        ];

        _ = Assert.Throws<InvalidDataException>(() => ManifestCodec.ReadPreamble(file));
    }

    [Theory]
    [InlineData(99, (byte)KeyDerivationAlgorithm.Argon2id)]
    [InlineData((byte)EncryptionAlgorithm.Aegis256, 99)]
    internal void ReadPreamble_UnknownAlgorithmIdentifier_ReturnsNull(byte algorithm, byte keyDerivation)
    {
        var file = SignedFile(algorithm, keyDerivation);

        Assert.Multiple(
            () => Assert.False(ManifestCodec.IsSupported(file)),
            () => Assert.Null(ManifestCodec.ReadPreamble(file))
        );
    }

    [Theory]
    [InlineData(0, (byte)'X')]
    [InlineData(2, (byte)'X')]
    [InlineData(3, 3)]
    [InlineData(3, 5)]
    internal void ReadPreamble_SignatureOrFormatVersionOfAnotherFormat_ReturnsNull(int offset, byte value)
    {
        var file = SignedFile((byte)EncryptionAlgorithm.Aegis256, (byte)KeyDerivationAlgorithm.Argon2id);
        var intact = ManifestCodec.ReadPreamble(file);
        file[offset] = value;

        Assert.Multiple(
            () => Assert.NotNull(intact),
            () => Assert.False(ManifestCodec.IsSupported(file)),
            () => Assert.Null(ManifestCodec.ReadPreamble(file))
        );
    }

    [Fact]
    internal void ReadPreamble_FileWithoutTheSignature_ReturnsNull()
    {
        var file = new byte[ManifestCodec.GetMinimumManifestSize(EncryptionAlgorithm.Aegis256)];
        file[0] = (byte)EncryptionAlgorithm.Aegis256;
        file[1] = (byte)KeyDerivationAlgorithm.Argon2id;

        Assert.Multiple(
            () => Assert.False(ManifestCodec.IsSupported(file)),
            () => Assert.Null(ManifestCodec.ReadPreamble(file))
        );
    }

    [Fact]
    internal void IsSupported_FewerBytesThanIdentifyAManifest_IsFalse()
    {
        var file = SignedFile((byte)EncryptionAlgorithm.Aegis256, (byte)KeyDerivationAlgorithm.Argon2id);

        Assert.Multiple(
            () => Assert.True(ManifestCodec.IsSupported(file.AsSpan(0, ManifestCodec.IdentificationSize))),
            () => Assert.False(ManifestCodec.IsSupported(file.AsSpan(0, ManifestCodec.IdentificationSize - 1))),
            () => Assert.False(ManifestCodec.IsSupported([]))
        );
    }

    [Fact]
    internal void Decrypt_ManifestWhoseFormatVersionWasRewritten_FailsAuthentication()
    {
        var salt = SaltOf(3);
        using var key = KeyOf(4, EncryptionAlgorithm.Aegis256);
        var file = ManifestCodec.Encrypt(Manifest(salt), salt, key, EncryptionAlgorithm.Aegis256, this.aegis);
        var nonceSize = EncryptionConstants.GetNonceSize(EncryptionAlgorithm.Aegis256);
        var payloadStart = ManifestCodec.PreambleHeaderSize + nonceSize;
        byte[] headerOfAnotherVersion = [.. file[..ManifestCodec.PreambleHeaderSize]];
        headerOfAnotherVersion[3] ^= 0x01;

        var underItsOwnHeader = this.aegis.DecryptChunk(
            file.AsSpan(payloadStart),
            key,
            file.AsSpan(ManifestCodec.PreambleHeaderSize, nonceSize),
            file.AsSpan(0, ManifestCodec.PreambleHeaderSize)
        );

        Assert.NotEmpty(underItsOwnHeader);
        _ = Assert.ThrowsAny<CryptographicException>(
            () => this.aegis.DecryptChunk(
                file.AsSpan(payloadStart),
                key,
                file.AsSpan(ManifestCodec.PreambleHeaderSize, nonceSize),
                headerOfAnotherVersion
            )
        );
    }

    [Fact]
    internal void Decrypt_PreambleNamingAnUnknownAlgorithm_ReturnsNull()
    {
        var salt = SaltOf(3);
        using var key = KeyOf(4, EncryptionAlgorithm.Aegis256);
        var preamble = ManifestCodec.ReadPreamble(
            ManifestCodec.Encrypt(Manifest(salt), salt, key, EncryptionAlgorithm.Aegis256, this.aegis)
        )!;

        Assert.Multiple(
            () => Assert.Null(
                ManifestCodec.Decrypt(preamble with { Algorithm = (EncryptionAlgorithm)99 }, key, this.aegis)
            ),
            () => Assert.Null(
                ManifestCodec.Decrypt(preamble with { KeyDerivation = (KeyDerivationAlgorithm)99 }, key, this.aegis)
            )
        );
    }

    [Fact]
    internal void Decrypt_PreambleWhoseNonceIsNotTheSizeOfItsCipher_ReturnsNull()
    {
        var salt = SaltOf(3);
        using var key = KeyOf(4, EncryptionAlgorithm.Aegis256);
        var preamble = ManifestCodec.ReadPreamble(
            ManifestCodec.Encrypt(Manifest(salt), salt, key, EncryptionAlgorithm.Aegis256, this.aegis)
        )!;

        Assert.Multiple(
            () => Assert.NotNull(ManifestCodec.Decrypt(preamble, key, this.aegis)),
            () => Assert.Null(
                ManifestCodec.Decrypt(preamble with { Nonce = preamble.Nonce[..^1] }, key, this.aegis)
            ),
            () => Assert.Null(
                ManifestCodec.Decrypt(
                    preamble with { Algorithm = EncryptionAlgorithm.XChaCha20Poly1305 },
                    key,
                    new XChaCha20Poly1305EncryptionStrategy()
                )
            )
        );
    }

    [Fact]
    internal void Encrypt_MasterSaltOfTheWrongLength_IsRejected()
    {
        var salt = SaltOf(5);
        using var key = KeyOf(6, EncryptionAlgorithm.Aegis256);

        _ = Assert.Throws<ArgumentException>(
            () => ManifestCodec.Encrypt(
                Manifest(salt),
                salt[..^1],
                key,
                EncryptionAlgorithm.Aegis256,
                this.aegis
            )
        );
    }

    [Fact]
    internal void Encrypt_UndefinedAlgorithm_IsRejected()
    {
        var salt = SaltOf(5);
        using var key = KeyOf(6, EncryptionAlgorithm.Aegis256);

        _ = Assert.Throws<ArgumentOutOfRangeException>(
            () => ManifestCodec.Encrypt(
                Manifest(salt),
                salt,
                key,
                (EncryptionAlgorithm)99,
                this.aegis
            )
        );
    }

    [Fact]
    internal void Encrypt_ThenReadPreambleAndDecrypt_KeepsParametersOtherThanTheDefaults()
    {
        var salt = SaltOf(7);
        using var key = KeyOf(9, EncryptionAlgorithm.Aegis256);
        KeyDerivationParameters costlier = new(KeyDerivationPolicy.Argon2idMaximumMemorySize, 2, 1);
        var manifest = Manifest(salt);
        manifest = manifest with { Header = manifest.Header with { KeyDerivationParameters = costlier } };

        var file = ManifestCodec.Encrypt(manifest, salt, key, EncryptionAlgorithm.Aegis256, this.aegis);
        var preamble = ManifestCodec.ReadPreamble(file);
        var decrypted = ManifestCodec.Decrypt(preamble!, key, this.aegis);

        Assert.Multiple(
            () => Assert.Equal(Le32(KeyDerivationPolicy.Argon2idMaximumMemorySize), file[6..10]),
            () => Assert.Equal(costlier, preamble!.KeyDerivationParameters),
            () => Assert.Equal(costlier, decrypted!.Header.KeyDerivationParameters)
        );
    }

    [Theory]
    [InlineData(KeyDerivationPolicy.Argon2idMinimumMemorySize - 1, 4, 1)]
    [InlineData(KeyDerivationPolicy.Argon2idMaximumMemorySize + 1, 4, 1)]
    [InlineData(262144, 0, 1)]
    [InlineData(262144, KeyDerivationPolicy.Argon2idMaximumIterations + 1, 1)]
    [InlineData(262144, 4, 0)]
    [InlineData(262144, 4, 2)]
    [InlineData(-1, 4, 1)]
    internal void ReadPreamble_KeyDerivationParametersOutsideTheAcceptedRange_ReturnsNull(
        int memorySize,
        int iterations,
        int parallelism
    )
    {
        var file = SignedFile((byte)EncryptionAlgorithm.Aegis256, (byte)KeyDerivationAlgorithm.Argon2id);
        WriteParameters(file, new KeyDerivationParameters(memorySize, iterations, parallelism));

        Assert.Multiple(
            () => Assert.False(ManifestCodec.IsSupported(file)),
            () => Assert.False(ManifestCodec.TryIdentify(file, out _)),
            () => Assert.Null(ManifestCodec.ReadPreamble(file))
        );
    }

    [Fact]
    internal void Decrypt_ManifestWhoseKeyDerivationParametersWereRewrittenWithinTheRange_FailsAuthentication()
    {
        var salt = SaltOf(3);
        using var key = KeyOf(4, EncryptionAlgorithm.Aegis256);
        var file = ManifestCodec.Encrypt(Manifest(salt), salt, key, EncryptionAlgorithm.Aegis256, this.aegis);
        WriteParameters(file, new KeyDerivationParameters(KeyDerivationPolicy.Argon2idMinimumMemorySize, 1, 1));

        var preamble = ManifestCodec.ReadPreamble(file);

        Assert.Multiple(
            () => Assert.NotNull(preamble),
            () => Assert.Null(ManifestCodec.Decrypt(preamble!, key, this.aegis))
        );
    }

    [Fact]
    internal void Decrypt_PreambleWithKeyDerivationParametersOutsideTheAcceptedRange_ReturnsNull()
    {
        var salt = SaltOf(3);
        using var key = KeyOf(4, EncryptionAlgorithm.Aegis256);
        var preamble = ManifestCodec.ReadPreamble(
            ManifestCodec.Encrypt(Manifest(salt), salt, key, EncryptionAlgorithm.Aegis256, this.aegis)
        )!;

        Assert.Null(
            ManifestCodec.Decrypt(
                preamble with { KeyDerivationParameters = preamble.KeyDerivationParameters with { Parallelism = 2 } },
                key,
                this.aegis
            )
        );
    }

    [Fact]
    internal void Encrypt_KeyDerivationParametersOutsideTheAcceptedRange_IsRejected()
    {
        var salt = SaltOf(5);
        using var key = KeyOf(6, EncryptionAlgorithm.Aegis256);
        var manifest = Manifest(salt);
        manifest = manifest with
        {
            Header = manifest.Header with { KeyDerivationParameters = new KeyDerivationParameters(1024, 4, 1) },
        };

        _ = Assert.Throws<ArgumentOutOfRangeException>(
            () => ManifestCodec.Encrypt(manifest, salt, key, EncryptionAlgorithm.Aegis256, this.aegis)
        );
    }

    /// <summary>
    /// Creates the production strategy that implements a cipher.
    /// </summary>
    /// <param name="algorithm">The cipher.</param>
    /// <returns>The strategy.</returns>
    private static IEncryptionAlgorithmStrategy StrategyFor(EncryptionAlgorithm algorithm)
    {
        return algorithm switch
        {
            EncryptionAlgorithm.Aegis256 => new Aegis256EncryptionStrategy(),
            EncryptionAlgorithm.XChaCha20Poly1305 => new XChaCha20Poly1305EncryptionStrategy(),
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm)),
        };
    }

    /// <summary>
    /// Builds a file of the shortest length any supported manifest can have whatever its cipher, that
    /// opens with the signature and the current format version and names the given algorithm
    /// identifiers and the default Argon2id cost parameters.
    /// </summary>
    /// <param name="algorithm">The cipher identifier.</param>
    /// <param name="keyDerivation">The key derivation identifier.</param>
    /// <returns>The file.</returns>
    private static byte[] SignedFile(byte algorithm, byte keyDerivation)
    {
        var file = new byte[
            Enum.GetValues<EncryptionAlgorithm>().Max(ManifestCodec.GetMinimumManifestSize)
        ];
        "BZC"u8.CopyTo(file);
        file[3] = ManifestCodec.FormatVersion;
        file[4] = algorithm;
        file[5] = keyDerivation;
        WriteParameters(file, KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Argon2id));
        return file;
    }

    /// <summary>
    /// Writes key derivation cost parameters into the preamble of a manifest file, as the codec
    /// stores them: three little-endian 32-bit integers right behind the key derivation byte.
    /// </summary>
    /// <param name="file">The manifest file.</param>
    /// <param name="parameters">The parameters to write.</param>
    private static void WriteParameters(byte[] file, KeyDerivationParameters parameters)
    {
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(6), parameters.MemorySize);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(10), parameters.Iterations);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(14), parameters.Parallelism);
    }

    /// <summary>
    /// Encodes a value as a little-endian 32-bit integer.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The four bytes.</returns>
    private static byte[] Le32(int value)
    {
        var bytes = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        return bytes;
    }

    /// <summary>
    /// Builds a one-file manifest recorded under the given master salt.
    /// </summary>
    /// <param name="salt">The master salt the manifest records.</param>
    /// <param name="algorithm">The cipher the manifest header records.</param>
    /// <returns>The manifest.</returns>
    private static ChunkManifestData Manifest(
        byte[] salt,
        EncryptionAlgorithm algorithm = EncryptionAlgorithm.Aegis256
    )
    {
        var hash = Convert.ToBase64String(SHA256.HashData("a"u8));

        return new ChunkManifestData(
            new ManifestHeader(
                algorithm,
                KeyDerivationAlgorithm.Argon2id,
                KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Argon2id),
                CompressionMode.None
            ),
            Convert.ToBase64String(salt),
            [
                new ChunkManifestFileEntry(
                    "a.txt",
                    1,
                    [new ChunkManifestChunkRef(hash, 1, BackupLayout.NewPackName(), 0, 65)],
                    new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                ),
            ]
        );
    }

    /// <summary>
    /// Builds a deterministic master salt.
    /// </summary>
    /// <param name="seed">The byte every position of the salt holds.</param>
    /// <returns>A salt of <see cref="EncryptionConstants.SaltSize"/> bytes.</returns>
    private static byte[] SaltOf(byte seed)
    {
        return Enumerable.Repeat(seed, EncryptionConstants.SaltSize).ToArray();
    }

    /// <summary>
    /// Builds a deterministic 256-bit key of a cipher.
    /// </summary>
    /// <param name="seed">The byte every position of the key holds.</param>
    /// <param name="algorithm">The cipher the key is for.</param>
    /// <returns>A key of <see cref="EncryptionConstants.KeySize"/> bits, owned and disposed of by the caller.</returns>
    private static IEncryptionKey KeyOf(byte seed, EncryptionAlgorithm algorithm)
    {
        return TestKeys.Import(algorithm, Enumerable.Repeat(seed, EncryptionConstants.KeySize / 8).ToArray());
    }
}
