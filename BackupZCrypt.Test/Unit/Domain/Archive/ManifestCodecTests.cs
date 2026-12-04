using System.Globalization;
using System.Security.Cryptography;
using System.Text;

using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Infrastructure.Algorithms.Encryption;
using BackupZCrypt.Test.Common;

namespace BackupZCrypt.Test.Unit.Domain.Archive;

/// <summary>
/// Unit tests for <see cref="ManifestCodec"/>, the byte layout of the manifest file, and for the
/// document it encrypts, exercised without any file access. The committed archives in the format
/// tests pin the layout itself; these tests pin how the codec lays out and pads the document and how
/// it treats input it must refuse.
/// </summary>
public sealed class ManifestCodecTests
{
    /// <summary>
    /// The pack every sample chunk is recorded in.
    /// </summary>
    private const string PackName = "00112233445566778899aabbccddeeff";

    /// <summary>
    /// The second pack a sample chunk is recorded in.
    /// </summary>
    private const string OtherPackName = "ffeeddccbbaa99887766554433221100";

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
        var encryption = StrategyFor(algorithm);
        using var keys = KeysOf(9, encryption);
        var manifest = Manifest(salt, algorithm);

        var file = ManifestCodec.Encrypt(manifest, salt, keys, algorithm, encryption);
        var preamble = ManifestCodec.ReadPreamble(file);
        var decrypted = ManifestCodec.Decrypt(preamble!, keys.ManifestEncryptionKey, encryption);

        Assert.Multiple(
            () => Assert.Equal("BZC"u8.ToArray(), file[..3]),
            () => Assert.Equal(3, file[3]),
            () => Assert.Equal((byte)algorithm, file[4]),
            () => Assert.Equal((byte)KeyDerivationAlgorithm.Argon2id, file[5]),
            () => Assert.Equal(salt, file[6..22]),
            () => Assert.Equal(keys.KeyCheck.ToArray(), file[22..ManifestCodec.PreambleHeaderSize]),
            () => Assert.True(ManifestCodec.IsSupported(file)),
            () => Assert.Equal(algorithm, preamble!.Algorithm),
            () => Assert.Equal(salt, preamble!.MasterSalt),
            () => Assert.True(keys.Matches(preamble!.KeyCheck)),
            () => Assert.Equal(EncryptionConstants.GetNonceSize(algorithm), preamble!.Nonce.Length),
            () => Assert.Equal(
                file.Length - ManifestCodec.PreambleHeaderSize - EncryptionConstants.GetNonceSize(algorithm),
                preamble!.EncryptedPayload.Length
            ),
            () => Assert.Equal(manifest.Header, decrypted!.Header),
            () => Assert.Equal(manifest.MasterSalt, decrypted!.MasterSalt),
            () => Assert.Null(decrypted!.Directories),
            () => Assert.Equivalent(manifest.Files, decrypted!.Files, strict: true)
        );
    }

    [Fact]
    internal void Encrypt_SameManifestTwice_YieldsTwoFilesThatBothDecrypt()
    {
        var salt = SaltOf(7);
        using var keys = KeysOf(9, this.aegis);
        var manifest = Manifest(salt);

        var first = ManifestCodec.Encrypt(manifest, salt, keys, EncryptionAlgorithm.Aegis256, this.aegis);
        var second = ManifestCodec.Encrypt(manifest, salt, keys, EncryptionAlgorithm.Aegis256, this.aegis);

        Assert.Multiple(
            () => Assert.Equal(first[..ManifestCodec.PreambleHeaderSize], second[..ManifestCodec.PreambleHeaderSize]),
            () => Assert.NotEqual(first, second),
            () => Assert.NotNull(this.DecryptFile(first, keys)),
            () => Assert.NotNull(this.DecryptFile(second, keys))
        );
    }

    [Fact]
    internal void Encrypt_Document_RecordsEachPackAndChunkOnceAndPadsWithZeros()
    {
        var salt = SaltOf(1);
        using var keys = KeysOf(2, this.aegis);
        var shared = Chunk("shared", PackName, 0);
        var only = Chunk("only", OtherPackName, 200);
        var modified = new DateTime(2026, 5, 17, 8, 30, 15, DateTimeKind.Utc).AddTicks(1234567);
        ChunkManifestData manifest = new(
            new ManifestHeader(EncryptionAlgorithm.Aegis256, KeyDerivationAlgorithm.Argon2id, CompressionMode.Zstd),
            Convert.ToBase64String(salt),
            [
                new ChunkManifestFileEntry("b.txt", 2 * shared.Size, [shared, shared], modified),
                new ChunkManifestFileEntry(
                    "a.txt",
                    shared.Size + only.Size,
                    [only, shared],
                    modified,
                    ManifestFileAttributes.ReadOnly,
                    420
                ),
            ],
            ["z", "empty/folder"]
        );

        var plaintext = this.DecryptPlaintext(
            ManifestCodec.Encrypt(manifest, salt, keys, EncryptionAlgorithm.Aegis256, this.aegis),
            keys
        );

        CanonicalCborReader reader = new(plaintext);
        Assert.Equal(5, reader.ReadStartArray());
        var compression = reader.ReadInt32();
        Assert.Equal(2, reader.ReadStartArray());
        var packs = new[] { reader.ReadByteString().ToArray(), reader.ReadByteString().ToArray() };
        Assert.Equal(2, reader.ReadStartArray());
        var chunks = new[] { ReadChunk(ref reader), ReadChunk(ref reader) };
        Assert.Equal(2, reader.ReadStartArray());
        var files = new[] { ReadFile(ref reader), ReadFile(ref reader) };
        Assert.Equal(2, reader.ReadStartArray());
        var directories = new[] { reader.ReadTextString(), reader.ReadTextString() };
        var documentLength = reader.BytesConsumed;

        Assert.Multiple(
            () => Assert.Equal((int)CompressionMode.Zstd, compression),
            () => Assert.Equal([Convert.FromHexString(OtherPackName), Convert.FromHexString(PackName)], packs),
            () => Assert.Equal(
                [Convert.FromBase64String(only.Hash), Convert.FromBase64String(shared.Hash)],
                chunks.Select(static chunk => chunk.Hash)
            ),
            () => Assert.Equal(
                [
                    ((long)only.Size, 0L, (long)only.Offset, (long)only.Length),
                    (shared.Size, 1L, shared.Offset, shared.Length),
                ],
                chunks.Select(static chunk => (chunk.Size, chunk.Pack, chunk.Offset, chunk.Length))
            ),
            () => Assert.Equal(
                [
                    ("a.txt", (long)(shared.Size + only.Size), (long?)(int)ManifestFileAttributes.ReadOnly, (long?)420),
                    ("b.txt", 2L * shared.Size, null, null),
                ],
                files.Select(static file => (file.Path, file.TotalSize, file.Attributes, file.UnixMode))
            ),
            () => Assert.Equal([[0L, 1L], [1L, 1L]], files.Select(static file => file.Chunks)),
            () => Assert.All(
                files,
                file => Assert.Equal(modified.Ticks - DateTime.UnixEpoch.Ticks, file.Ticks)
            ),
            () => Assert.Equal(["empty/folder", "z"], directories),
            () => Assert.Equal(PackPadding.GetPaddedLength(documentLength), plaintext.Length),
            () => Assert.False(plaintext.AsSpan(documentLength).ContainsAnyExcept((byte)0))
        );
    }

    [Fact]
    internal void Decrypt_ChunkReferencedTwice_IsReadBackAsOneInstance()
    {
        var salt = SaltOf(1);
        using var keys = KeysOf(2, this.aegis);
        var shared = Chunk("shared", PackName, 0);
        ChunkManifestData manifest = new(
            new ManifestHeader(EncryptionAlgorithm.Aegis256, KeyDerivationAlgorithm.Argon2id, CompressionMode.None),
            Convert.ToBase64String(salt),
            [
                new ChunkManifestFileEntry("a.txt", shared.Size, [shared], DateTime.UnixEpoch),
                new ChunkManifestFileEntry("b.txt", shared.Size, [shared with { }], DateTime.UnixEpoch),
            ]
        );

        var decrypted = this.DecryptFile(
            ManifestCodec.Encrypt(manifest, salt, keys, EncryptionAlgorithm.Aegis256, this.aegis),
            keys
        );

        Assert.Same(decrypted!.Files[0].Chunks[0], decrypted.Files[1].Chunks[0]);
    }

    [Fact]
    internal void Decrypt_ModificationTimes_AreReadBackInUtcToTheTick()
    {
        var salt = SaltOf(1);
        using var keys = KeysOf(2, this.aegis);
        DateTime[] times =
        [
            DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc),
            new DateTime(1969, 12, 31, 23, 59, 59, DateTimeKind.Utc).AddTicks(9999999),
            new DateTime(2026, 5, 17, 8, 30, 15, DateTimeKind.Utc).AddTicks(1234567),
            DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc),
        ];
        ChunkManifestData manifest = new(
            new ManifestHeader(EncryptionAlgorithm.Aegis256, KeyDerivationAlgorithm.Argon2id, CompressionMode.None),
            Convert.ToBase64String(salt),
            [
                .. times.Select(
                    static (time, index) => new ChunkManifestFileEntry(
                        string.Create(CultureInfo.InvariantCulture, $"{index}.txt"),
                        0,
                        [],
                        time
                    )
                ),
            ]
        );

        var decrypted = this.DecryptFile(
            ManifestCodec.Encrypt(manifest, salt, keys, EncryptionAlgorithm.Aegis256, this.aegis),
            keys
        );

        Assert.Multiple(
            () => Assert.Equal(times.Select(static time => time.Ticks), decrypted!.Files.Select(static file => file.LastWriteTimeUtc.Ticks)),
            () => Assert.All(decrypted!.Files, static file => Assert.Equal(DateTimeKind.Utc, file.LastWriteTimeUtc.Kind))
        );
    }

    [Fact]
    internal void Encrypt_ChunkRecordedAtTwoLocations_IsRejected()
    {
        var salt = SaltOf(1);
        using var keys = KeysOf(2, this.aegis);
        var chunk = Chunk("shared", PackName, 0);
        ChunkManifestData manifest = new(
            new ManifestHeader(EncryptionAlgorithm.Aegis256, KeyDerivationAlgorithm.Argon2id, CompressionMode.None),
            Convert.ToBase64String(salt),
            [
                new ChunkManifestFileEntry("a.txt", chunk.Size, [chunk], DateTime.UnixEpoch),
                new ChunkManifestFileEntry("b.txt", chunk.Size, [chunk with { Offset = 128 }], DateTime.UnixEpoch),
            ]
        );

        _ = Assert.Throws<ArgumentException>(
            () => ManifestCodec.Encrypt(manifest, salt, keys, EncryptionAlgorithm.Aegis256, this.aegis)
        );
    }

    [Theory]
    [InlineData("AAAA", PackName)]
    [InlineData("not base64 at all", PackName)]
    [InlineData(" 47DEQpj8HBSa+/TImW+5JCeuQeRkm5NMpJWZG3hSuFU=", PackName)]
    [InlineData("47DEQpj8HBSa+/TImW+5JCeuQeRkm5NMpJWZG3hSuFV=", PackName)]
    [InlineData("47DEQpj8HBSa+/TImW+5JCeuQeRkm5NMpJWZG3hSuFU=", "../../445566778899aabbccddeeff")]
    [InlineData("47DEQpj8HBSa+/TImW+5JCeuQeRkm5NMpJWZG3hSuFU=", "00112233445566778899AABBCCDDEEFF")]
    internal void Encrypt_HashOrPackNameTheFormatCannotHold_IsRejected(string hash, string pack)
    {
        var salt = SaltOf(1);
        using var keys = KeysOf(2, this.aegis);
        ChunkManifestData manifest = new(
            new ManifestHeader(EncryptionAlgorithm.Aegis256, KeyDerivationAlgorithm.Argon2id, CompressionMode.None),
            Convert.ToBase64String(salt),
            [new ChunkManifestFileEntry("a.txt", 1, [new ChunkManifestChunkRef(hash, 1, pack, 0, 65)], DateTime.UnixEpoch)]
        );

        _ = Assert.Throws<ArgumentException>(
            () => ManifestCodec.Encrypt(manifest, salt, keys, EncryptionAlgorithm.Aegis256, this.aegis)
        );
    }

    [Fact]
    internal void Decrypt_DocumentOfAnotherShapeOrPadding_ReturnsNull()
    {
        using var keys = KeysOf(2, this.aegis);
        var valid = Padded(static writer => WriteDocument(writer));
        var documentLength = Padded(static writer => WriteDocument(writer), pad: false).Length;
        byte[] nonZeroPadding = [.. valid];
        nonZeroPadding[^1] = 1;

        (string Name, byte[] Plaintext)[] cases =
        [
            ("four items in the document", Padded(static writer => WriteDocument(writer, documentItems: 4))),
            ("undefined compression mode", Padded(static writer => WriteDocument(writer, compression: 99))),
            ("pack name of 15 bytes", Padded(static writer => WriteDocument(writer, packs: [new byte[15]]))),
            ("pack listed twice", Padded(static writer => WriteDocument(writer, packs: [new byte[16], new byte[16]]))),
            ("chunk hash of 31 bytes", Padded(static writer => WriteDocument(writer, hashLength: 31))),
            ("chunk listed twice", Padded(static writer => WriteDocument(writer, chunkCount: 2))),
            ("four items in a chunk", Padded(static writer => WriteDocument(writer, chunkItems: 4))),
            ("pack index naming no pack", Padded(static writer => WriteDocument(writer, packIndex: 1))),
            ("five items in a file entry", Padded(static writer => WriteDocument(writer, fileItems: 5))),
            ("chunk index naming no chunk", Padded(static writer => WriteDocument(writer, chunkIndex: 1))),
            ("modification time past the range of a date", Padded(static writer => WriteDocument(writer, ticks: long.MaxValue))),
            ("document without its padding", Padded(static writer => WriteDocument(writer), pad: false)),
            ("padding one byte short", valid[..^1]),
            ("padding one byte long", [.. valid, 0]),
            ("padding that is not zero", nonZeroPadding),
            ("nothing at all", []),
        ];

        Assert.Multiple(
            () => Assert.True(valid.Length > documentLength, "The sample document needs padding to test it."),
            () => Assert.NotNull(ManifestCodec.Decrypt(this.Seal(valid, keys), keys.ManifestEncryptionKey, this.aegis)),
            () => Assert.All(
                cases,
                item => Assert.True(
                    ManifestCodec.Decrypt(this.Seal(item.Plaintext, keys), keys.ManifestEncryptionKey, this.aegis) is null,
                    $"A document with {item.Name} was accepted."
                )
            )
        );
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256, 54 + 32 + 32)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, 54 + 24 + 16)]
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
    [InlineData(3, 2)]
    [InlineData(3, 4)]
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

    [Theory]
    [InlineData(3)]
    [InlineData(9)]
    [InlineData(30)]
    internal void Decrypt_ManifestWhosePreambleWasRewritten_FailsAuthentication(int offset)
    {
        var salt = SaltOf(3);
        using var keys = KeysOf(4, this.aegis);
        var file = ManifestCodec.Encrypt(Manifest(salt), salt, keys, EncryptionAlgorithm.Aegis256, this.aegis);
        var nonceSize = EncryptionConstants.GetNonceSize(EncryptionAlgorithm.Aegis256);
        var payloadStart = ManifestCodec.PreambleHeaderSize + nonceSize;
        byte[] rewrittenHeader = [.. file[..ManifestCodec.PreambleHeaderSize]];
        rewrittenHeader[offset] ^= 0x01;

        var underItsOwnHeader = this.aegis.DecryptChunk(
            file.AsSpan(payloadStart),
            keys.ManifestEncryptionKey,
            file.AsSpan(ManifestCodec.PreambleHeaderSize, nonceSize),
            file.AsSpan(0, ManifestCodec.PreambleHeaderSize)
        );

        Assert.NotEmpty(underItsOwnHeader);
        _ = Assert.ThrowsAny<CryptographicException>(
            () => this.aegis.DecryptChunk(
                file.AsSpan(payloadStart),
                keys.ManifestEncryptionKey,
                file.AsSpan(ManifestCodec.PreambleHeaderSize, nonceSize),
                rewrittenHeader
            )
        );
    }

    [Fact]
    internal void Decrypt_PreambleNamingAnUnknownAlgorithm_ReturnsNull()
    {
        var salt = SaltOf(3);
        using var keys = KeysOf(4, this.aegis);
        var preamble = ManifestCodec.ReadPreamble(
            ManifestCodec.Encrypt(Manifest(salt), salt, keys, EncryptionAlgorithm.Aegis256, this.aegis)
        )!;

        Assert.Multiple(
            () => Assert.Null(
                ManifestCodec.Decrypt(preamble with { Algorithm = (EncryptionAlgorithm)99 }, keys.ManifestEncryptionKey, this.aegis)
            ),
            () => Assert.Null(
                ManifestCodec.Decrypt(
                    preamble with { KeyDerivation = (KeyDerivationAlgorithm)99 },
                    keys.ManifestEncryptionKey,
                    this.aegis
                )
            )
        );
    }

    [Fact]
    internal void Decrypt_PreambleFieldOfTheWrongSize_ReturnsNull()
    {
        var salt = SaltOf(3);
        using var keys = KeysOf(4, this.aegis);
        var preamble = ManifestCodec.ReadPreamble(
            ManifestCodec.Encrypt(Manifest(salt), salt, keys, EncryptionAlgorithm.Aegis256, this.aegis)
        )!;

        Assert.Multiple(
            () => Assert.NotNull(ManifestCodec.Decrypt(preamble, keys.ManifestEncryptionKey, this.aegis)),
            () => Assert.Null(
                ManifestCodec.Decrypt(preamble with { MasterSalt = preamble.MasterSalt[..^1] }, keys.ManifestEncryptionKey, this.aegis)
            ),
            () => Assert.Null(
                ManifestCodec.Decrypt(preamble with { KeyCheck = preamble.KeyCheck[..^1] }, keys.ManifestEncryptionKey, this.aegis)
            ),
            () => Assert.Null(
                ManifestCodec.Decrypt(preamble with { Nonce = preamble.Nonce[..^1] }, keys.ManifestEncryptionKey, this.aegis)
            ),
            () => Assert.Null(
                ManifestCodec.Decrypt(preamble with { EncryptedPayload = [] }, keys.ManifestEncryptionKey, this.aegis)
            ),
            () => Assert.Null(
                ManifestCodec.Decrypt(
                    preamble with { Algorithm = EncryptionAlgorithm.XChaCha20Poly1305 },
                    keys.ManifestEncryptionKey,
                    new XChaCha20Poly1305EncryptionStrategy()
                )
            )
        );
    }

    [Fact]
    internal void Encrypt_MasterSaltOfTheWrongLength_IsRejected()
    {
        var salt = SaltOf(5);
        using var keys = KeysOf(6, this.aegis);

        _ = Assert.Throws<ArgumentException>(
            () => ManifestCodec.Encrypt(
                Manifest(salt),
                salt[..^1],
                keys,
                EncryptionAlgorithm.Aegis256,
                this.aegis
            )
        );
    }

    [Fact]
    internal void Encrypt_UndefinedAlgorithm_IsRejected()
    {
        var salt = SaltOf(5);
        using var keys = KeysOf(6, this.aegis);

        _ = Assert.Throws<ArgumentOutOfRangeException>(
            () => ManifestCodec.Encrypt(
                Manifest(salt),
                salt,
                keys,
                (EncryptionAlgorithm)99,
                this.aegis
            )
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
    /// identifiers.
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
        return file;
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
        return new ChunkManifestData(
            new ManifestHeader(algorithm, KeyDerivationAlgorithm.Argon2id, CompressionMode.None),
            Convert.ToBase64String(salt),
            [
                new ChunkManifestFileEntry(
                    "a.txt",
                    1,
                    [Chunk("a", BackupLayout.NewPackName(), 0)],
                    new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                ),
            ]
        );
    }

    /// <summary>
    /// Builds a chunk reference whose hash is the SHA-256 digest of the given text.
    /// </summary>
    /// <param name="content">The text the hash is computed over.</param>
    /// <param name="pack">The pack the chunk is recorded in.</param>
    /// <param name="offset">The chunk's offset in the pack.</param>
    /// <returns>The chunk reference.</returns>
    private static ChunkManifestChunkRef Chunk(string content, string pack, int offset)
    {
        return new ChunkManifestChunkRef(
            Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(content))),
            content.Length,
            pack,
            offset,
            content.Length + 64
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
    /// Expands an archive's keys from a deterministic master key.
    /// </summary>
    /// <param name="seed">The byte every position of the master key holds.</param>
    /// <param name="encryption">The cipher whose sub-keys are expanded.</param>
    /// <returns>The keys, owned and disposed of by the caller.</returns>
    private static ArchiveKeys KeysOf(byte seed, IEncryptionAlgorithmStrategy encryption)
    {
        return ArchiveKeys.FromMasterKey(
            Enumerable.Repeat(seed, EncryptionConstants.KeySize / 8).ToArray(),
            encryption
        );
    }

    /// <summary>
    /// Writes a document and, unless told otherwise, pads it with zeros as the codec does.
    /// </summary>
    /// <param name="write">Writes the document.</param>
    /// <param name="pad"><see langword="false"/> to leave the document unpadded.</param>
    /// <returns>The plaintext.</returns>
    private static byte[] Padded(Action<CanonicalCborWriter> write, bool pad = true)
    {
        using CanonicalCborWriter writer = new();
        write(writer);

        if (pad)
        {
            writer.PadWithZerosTo(PackPadding.GetPaddedLength(writer.Length));
        }

        return writer.WrittenSpan.ToArray();
    }

    /// <summary>
    /// Writes a one-file, one-chunk document by hand, with one part of it changed as a case requires.
    /// </summary>
    /// <param name="writer">The writer.</param>
    /// <param name="documentItems">The item count the document array announces.</param>
    /// <param name="compression">The compression mode recorded.</param>
    /// <param name="packs">The pack names recorded, or <see langword="null"/> for one valid name.</param>
    /// <param name="chunkCount">How many times the chunk is listed.</param>
    /// <param name="chunkItems">The item count each chunk array announces.</param>
    /// <param name="hashLength">The length of the chunk hash.</param>
    /// <param name="packIndex">The pack index the chunk records.</param>
    /// <param name="fileItems">The item count the file entry array announces.</param>
    /// <param name="chunkIndex">The chunk index the file entry records.</param>
    /// <param name="ticks">The modification time the file entry records.</param>
    private static void WriteDocument(
        CanonicalCborWriter writer,
        int documentItems = 5,
        long compression = 0,
        byte[][]? packs = null,
        int chunkCount = 1,
        int chunkItems = 5,
        int hashLength = 32,
        ulong packIndex = 0,
        int fileItems = 6,
        ulong chunkIndex = 0,
        long ticks = 0
    )
    {
        packs ??= [Convert.FromHexString(PackName)];

        writer.WriteStartArray(documentItems);
        writer.WriteInt64(compression);

        writer.WriteStartArray(packs.Length);
        foreach (var pack in packs)
        {
            writer.WriteByteString(pack);
        }

        writer.WriteStartArray(chunkCount);
        for (var chunk = 0; chunk < chunkCount; chunk++)
        {
            writer.WriteStartArray(chunkItems);
            writer.WriteByteString(new byte[hashLength]);
            writer.WriteInt64(5);
            writer.WriteUInt64(packIndex);
            writer.WriteInt64(0);
            writer.WriteInt64(69);
        }

        writer.WriteStartArray(1);
        writer.WriteStartArray(fileItems);
        writer.WriteTextString("a.txt");
        writer.WriteInt64(5);
        writer.WriteInt64(ticks);
        writer.WriteNull();
        writer.WriteNull();
        writer.WriteStartArray(1);
        writer.WriteUInt64(chunkIndex);

        writer.WriteStartArray(0);
    }

    /// <summary>
    /// Reads one chunk of a document.
    /// </summary>
    /// <param name="reader">The reader positioned at the chunk.</param>
    /// <returns>The hash, size, pack index, offset, and length recorded.</returns>
    private static (byte[] Hash, long Size, long Pack, long Offset, long Length) ReadChunk(ref CanonicalCborReader reader)
    {
        Assert.Equal(5, reader.ReadStartArray());
        return (reader.ReadByteString().ToArray(), reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt64());
    }

    /// <summary>
    /// Reads one file entry of a document.
    /// </summary>
    /// <param name="reader">The reader positioned at the file entry.</param>
    /// <returns>The fields recorded.</returns>
    private static (string Path, long TotalSize, long Ticks, long? Attributes, long? UnixMode, long[] Chunks) ReadFile(
        ref CanonicalCborReader reader
    )
    {
        Assert.Equal(6, reader.ReadStartArray());
        var path = reader.ReadTextString();
        var totalSize = reader.ReadInt64();
        var ticks = reader.ReadInt64();
        long? attributes = reader.TryReadNull() ? null : reader.ReadInt64();
        long? unixMode = reader.TryReadNull() ? null : reader.ReadInt64();
        var chunks = new long[reader.ReadStartArray()];
        for (var index = 0; index < chunks.Length; index++)
        {
            chunks[index] = reader.ReadInt64();
        }

        return (path, totalSize, ticks, attributes, unixMode, chunks);
    }

    /// <summary>
    /// Encrypts a plaintext under a valid AEGIS-256 plus Argon2id preamble carrying the key check value
    /// of the given keys, so the tag verifies and decryption reaches the document.
    /// </summary>
    /// <param name="plaintext">The plaintext to encrypt.</param>
    /// <param name="keys">The keys the manifest is written with.</param>
    /// <returns>The preamble carrying the encrypted plaintext.</returns>
    private ManifestPreamble Seal(byte[] plaintext, ArchiveKeys keys)
    {
        var salt = SaltOf(3);
        var header = new byte[ManifestCodec.PreambleHeaderSize];
        "BZC"u8.CopyTo(header);
        header[3] = ManifestCodec.FormatVersion;
        header[4] = (byte)EncryptionAlgorithm.Aegis256;
        header[5] = (byte)KeyDerivationAlgorithm.Argon2id;
        salt.CopyTo(header, 6);
        keys.KeyCheck.CopyTo(header.AsSpan(22));
        var nonce = RandomNumberGenerator.GetBytes(EncryptionConstants.GetNonceSize(EncryptionAlgorithm.Aegis256));

        return new ManifestPreamble(
            EncryptionAlgorithm.Aegis256,
            KeyDerivationAlgorithm.Argon2id,
            salt,
            keys.KeyCheck.ToArray(),
            nonce,
            this.aegis.EncryptToArray(plaintext, keys.ManifestEncryptionKey, nonce, header)
        );
    }

    /// <summary>
    /// Reads the preamble of an AEGIS-256 manifest file and decrypts it.
    /// </summary>
    /// <param name="file">The manifest file.</param>
    /// <param name="keys">The keys it was written with.</param>
    /// <returns>The manifest, or <see langword="null"/> when it does not decrypt.</returns>
    private ChunkManifestData? DecryptFile(byte[] file, ArchiveKeys keys)
    {
        return ManifestCodec.Decrypt(ManifestCodec.ReadPreamble(file)!, keys.ManifestEncryptionKey, this.aegis);
    }

    /// <summary>
    /// Decrypts the payload of an AEGIS-256 manifest file into its raw plaintext.
    /// </summary>
    /// <param name="file">The manifest file.</param>
    /// <param name="keys">The keys it was written with.</param>
    /// <returns>The plaintext: the document and its padding.</returns>
    private byte[] DecryptPlaintext(byte[] file, ArchiveKeys keys)
    {
        var nonceSize = EncryptionConstants.GetNonceSize(EncryptionAlgorithm.Aegis256);

        return this.aegis.DecryptChunk(
            file.AsSpan(ManifestCodec.PreambleHeaderSize + nonceSize),
            keys.ManifestEncryptionKey,
            file.AsSpan(ManifestCodec.PreambleHeaderSize, nonceSize),
            file.AsSpan(0, ManifestCodec.PreambleHeaderSize)
        );
    }
}
