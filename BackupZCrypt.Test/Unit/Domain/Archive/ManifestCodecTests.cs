using System.Security.Cryptography;

using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Infrastructure.Algorithms.Encryption;

namespace BackupZCrypt.Test.Unit.Domain.Archive;

/// <summary>
/// Unit tests for <see cref="ManifestCodec"/>, the byte layout of the manifest file, exercised
/// without any file access. The committed archives in the format tests pin the layout itself; these
/// tests pin how the codec treats input it must refuse.
/// </summary>
public sealed class ManifestCodecTests
{
    /// <summary>
    /// The AES strategy every manifest in these tests is encrypted with.
    /// </summary>
    private readonly AesEncryptionStrategy aes = new();

    [Fact]
    internal void Encrypt_ThenReadPreambleAndDecrypt_RoundTripsTheManifest()
    {
        var salt = SaltOf(7);
        var key = KeyOf(9);
        var manifest = Manifest(salt);

        var file = ManifestCodec.Encrypt(manifest, salt, key, EncryptionAlgorithm.Aes, this.aes);
        var preamble = ManifestCodec.ReadPreamble(file);
        var decrypted = ManifestCodec.Decrypt(preamble!, key, this.aes);

        Assert.Multiple(
            () => Assert.Equal("BZC"u8.ToArray(), file[..3]),
            () => Assert.Equal(ManifestCodec.FormatVersion, file[3]),
            () => Assert.Equal((byte)EncryptionAlgorithm.Aes, file[4]),
            () => Assert.Equal((byte)KeyDerivationAlgorithm.Argon2id, file[5]),
            () => Assert.Equal(salt, file[6..ManifestCodec.PreambleHeaderSize]),
            () => Assert.True(ManifestCodec.IsSupported(file)),
            () => Assert.Equal(manifest.Header, decrypted!.Header),
            () => Assert.Equal(manifest.MasterSalt, decrypted!.MasterSalt),
            () => Assert.Equal("a.txt", Assert.Single(decrypted!.Files).OriginalPath)
        );
    }

    [Fact]
    internal void ReadPreamble_FileShorterThanAPreambleAndNonce_IsRejected()
    {
        var file = new byte[ManifestCodec.PreambleHeaderSize + EncryptionConstants.NonceSize - 1];

        _ = Assert.Throws<InvalidDataException>(() => ManifestCodec.ReadPreamble(file));
    }

    [Theory]
    [InlineData(99, (byte)KeyDerivationAlgorithm.Argon2id)]
    [InlineData((byte)EncryptionAlgorithm.Aes, 99)]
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
    [InlineData(3, 0)]
    [InlineData(3, 2)]
    internal void ReadPreamble_SignatureOrFormatVersionOfAnotherFormat_ReturnsNull(int offset, byte value)
    {
        var file = SignedFile((byte)EncryptionAlgorithm.Aes, (byte)KeyDerivationAlgorithm.Argon2id);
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
        var file = new byte[ManifestCodec.MinimumManifestSize];
        file[0] = (byte)EncryptionAlgorithm.Aes;
        file[1] = (byte)KeyDerivationAlgorithm.Argon2id;

        Assert.Multiple(
            () => Assert.False(ManifestCodec.IsSupported(file)),
            () => Assert.Null(ManifestCodec.ReadPreamble(file))
        );
    }

    [Fact]
    internal void IsSupported_FewerBytesThanIdentifyAManifest_IsFalse()
    {
        var file = SignedFile((byte)EncryptionAlgorithm.Aes, (byte)KeyDerivationAlgorithm.Argon2id);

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
        var key = KeyOf(4);
        var file = ManifestCodec.Encrypt(Manifest(salt), salt, key, EncryptionAlgorithm.Aes, this.aes);
        var payloadStart = ManifestCodec.PreambleHeaderSize + EncryptionConstants.NonceSize;
        byte[] headerOfAnotherVersion = [.. file[..ManifestCodec.PreambleHeaderSize]];
        headerOfAnotherVersion[3] ^= 0x01;

        var underItsOwnHeader = this.aes.DecryptChunk(
            file.AsSpan(payloadStart),
            key,
            file.AsSpan(ManifestCodec.PreambleHeaderSize, EncryptionConstants.NonceSize),
            file.AsSpan(0, ManifestCodec.PreambleHeaderSize)
        );

        Assert.NotEmpty(underItsOwnHeader);
        _ = Assert.ThrowsAny<CryptographicException>(
            () => this.aes.DecryptChunk(
                file.AsSpan(payloadStart),
                key,
                file.AsSpan(ManifestCodec.PreambleHeaderSize, EncryptionConstants.NonceSize),
                headerOfAnotherVersion
            )
        );
    }

    [Fact]
    internal void Decrypt_PreambleNamingAnUnknownAlgorithm_ReturnsNull()
    {
        var salt = SaltOf(3);
        var key = KeyOf(4);
        var preamble = ManifestCodec.ReadPreamble(
            ManifestCodec.Encrypt(Manifest(salt), salt, key, EncryptionAlgorithm.Aes, this.aes)
        )!;

        Assert.Multiple(
            () => Assert.Null(
                ManifestCodec.Decrypt(preamble with { Algorithm = (EncryptionAlgorithm)99 }, key, this.aes)
            ),
            () => Assert.Null(
                ManifestCodec.Decrypt(preamble with { KeyDerivation = (KeyDerivationAlgorithm)99 }, key, this.aes)
            )
        );
    }

    [Fact]
    internal void Encrypt_MasterSaltOfTheWrongLength_IsRejected()
    {
        var salt = SaltOf(5);

        _ = Assert.Throws<ArgumentException>(
            () => ManifestCodec.Encrypt(
                Manifest(salt),
                salt[..^1],
                KeyOf(6),
                EncryptionAlgorithm.Aes,
                this.aes
            )
        );
    }

    /// <summary>
    /// Builds a file of the shortest manifest length that opens with the signature and the current
    /// format version and names the given algorithm identifiers.
    /// </summary>
    /// <param name="algorithm">The cipher identifier.</param>
    /// <param name="keyDerivation">The key derivation identifier.</param>
    /// <returns>The file.</returns>
    private static byte[] SignedFile(byte algorithm, byte keyDerivation)
    {
        var file = new byte[ManifestCodec.MinimumManifestSize];
        "BZC"u8.CopyTo(file);
        file[3] = ManifestCodec.FormatVersion;
        file[4] = algorithm;
        file[5] = keyDerivation;
        return file;
    }

    /// <summary>
    /// Builds a one-file manifest recorded under the given master salt.
    /// </summary>
    /// <param name="salt">The master salt the manifest records.</param>
    /// <returns>The manifest.</returns>
    private static ChunkManifestData Manifest(byte[] salt)
    {
        var hash = Convert.ToBase64String(SHA256.HashData("a"u8));

        return new ChunkManifestData(
            new ManifestHeader(EncryptionAlgorithm.Aes, KeyDerivationAlgorithm.Argon2id, CompressionMode.None),
            Convert.ToBase64String(salt),
            [
                new ChunkManifestFileEntry(
                    "a.txt",
                    hash,
                    1,
                    [new ChunkManifestChunkRef(hash, 1)],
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
    /// Builds a deterministic 256-bit key.
    /// </summary>
    /// <param name="seed">The byte every position of the key holds.</param>
    /// <returns>A key of <see cref="EncryptionConstants.KeySize"/> bits.</returns>
    private static byte[] KeyOf(byte seed)
    {
        return Enumerable.Repeat(seed, EncryptionConstants.KeySize / 8).ToArray();
    }
}
