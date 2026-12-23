using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.UnitTests.Domain.Support;

namespace BackupZCrypt.UnitTests.Domain.Archive;

/// <summary>
/// Tests the manifest file format: its preamble, its padded and compressed payload, its document, and
/// the refusal of every manifest that was tampered with, truncated, or crafted to be malformed.
/// </summary>
public sealed class ManifestCodecTests
{
    private const string PackA = "0123456789abcdef0123456789abcdef";

    private const string PackB = "fedcba9876543210fedcba9876543210";

    private const int SegmentSize = 4 * 1024 * 1024;

    private static readonly DateTime Modified = new(638_500_000_000_000_123, DateTimeKind.Utc);

    private static readonly byte[] CraftedSalt = TestCrypto.Bytes(16, 0x11);

    private static readonly byte[] Bits = [0x01, 0x80];

    /// <summary>
    /// Gets authenticated payloads that are malformed in every way the reader must refuse, each with a
    /// description of what is wrong with it.
    /// </summary>
    public static TheoryData<string, byte[]> MalformedPayloads
    {
        get
        {
            var document = Encoding.UTF8.GetBytes("""{"Compression":0,"Files":[]}""");
            var frame = TestCrypto.Compress(document);

            return new()
            {
                { "declared document length is zero", Payload(0, frame) },
                { "declared document length is negative", Payload(-1, frame) },
                { "declared document length exceeds any array", Payload(int.MaxValue, frame) },
                { "declared frame length is zero", Payload(document.Length, frame, frameLength: 0) },
                { "declared frame length is negative", Payload(document.Length, frame, frameLength: -1) },
                { "declared frame runs past the payload", Payload(document.Length, frame, frameLength: frame.Length + 1) },
                { "frame expands past the declared length", Payload(document.Length - 1, frame) },
                { "frame expands to less than the declared length", Payload(document.Length + 1, frame) },
                { "frame is not compressed data", Payload(document.Length, TestCrypto.Bytes(frame.Length, 3)) },
                { "frame is truncated", Payload(document.Length, frame[..^1]) },
                { "document is the JSON null", Document("null") },
                { "document is not JSON", Document("not json") },
                { "document names an undefined compression mode", Document("""{"Compression":3,"Files":[]}""") },
                { "document names the compression mode as text", Document("""{"Compression":"Full","Files":[]}""") },
                { "document lacks its file list", Document("""{"Compression":0}""") },
                { "document file list is null", Document("""{"Compression":0,"Files":null}""") },
                { "entry path is null", Entry("""{"OriginalPath":null,"LastWriteTimeUtc":"2024-01-01T00:00:00Z","Chunks":[]}""") },
                { "entry lacks its modification time", Entry("""{"OriginalPath":"a.txt","Chunks":[]}""") },
                { "entry chunk list is null", Entry("""{"OriginalPath":"a.txt","LastWriteTimeUtc":"2024-01-01T00:00:00Z","Chunks":null}""") },
                { "entry chunk list holds a null reference", Entry("""{"OriginalPath":"a.txt","LastWriteTimeUtc":"2024-01-01T00:00:00Z","Chunks":[null]}""") },
                {
                    "chunk hash is null",
                    Entry(
                        """{"OriginalPath":"a.txt","LastWriteTimeUtc":"2024-01-01T00:00:00Z","Chunks":[{"Hash":null,"Size":1,"Pack":"p","Offset":0,"Length":65}]}"""
                    )
                },
                { "chunk hash is a number", ChunkEntry("12") },
                { "chunk hash is not Base64", ChunkEntry("\"not base64!\"") },
                { "chunk hash is shorter than a chunk hash", ChunkEntry("\"AQID\"") },
                { "chunk hash spells its bytes in a non-canonical form", ChunkEntry("\"AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQF=\"") },
                { "chunk hash is longer than any escaped chunk hash", ChunkEntry("\"" + new string('A', 300) + "\"") },
            };
        }
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256, KeyDerivationAlgorithm.Argon2id)]
    [InlineData(EncryptionAlgorithm.Aegis256, KeyDerivationAlgorithm.Scrypt)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, KeyDerivationAlgorithm.Argon2id)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, KeyDerivationAlgorithm.Scrypt)]
    internal void EncryptThenDecrypt_RestoresEveryFieldWithFilesAndFoldersInOrdinalOrder(
        EncryptionAlgorithm algorithm,
        KeyDerivationAlgorithm keyDerivation
    )
    {
        using var key = TestCrypto.Key(algorithm);
        var manifest = SampleManifest(algorithm, keyDerivation, ["zeta", "Zeta", "alpha/empty"]);

        var decrypted = Decrypt(Encrypt(manifest, key), key, algorithm);

        Assert.NotNull(decrypted);
        Assert.Equal(manifest.Header, decrypted.Header);
        Assert.Equal(manifest.MasterSalt, decrypted.MasterSalt);
        Assert.Equal(["Zeta", "alpha/empty", "zeta"], decrypted.Directories);
        Assert.Equal(["B.txt", "a/doc.txt", "b.jpg", "empty.bin"], decrypted.Files.Select(static f => f.OriginalPath));

        foreach (var actual in decrypted.Files)
        {
            var expected = manifest.Files.Single(f => f.OriginalPath == actual.OriginalPath);
            Assert.Equal(expected.Chunks, actual.Chunks);
            Assert.Equal(expected.LastWriteTimeUtc, actual.LastWriteTimeUtc);
            Assert.Equal(DateTimeKind.Utc, actual.LastWriteTimeUtc.Kind);
            Assert.Equal(expected.Attributes, actual.Attributes);
            Assert.Equal(expected.UnixMode, actual.UnixMode);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    internal void EncryptThenDecrypt_WithNoEmptyFolders_RecordsNone(bool emptyList)
    {
        using var key = TestCrypto.Key(EncryptionAlgorithm.Aegis256);
        var manifest = SampleManifest(
            EncryptionAlgorithm.Aegis256,
            KeyDerivationAlgorithm.Argon2id,
            emptyList ? [] : null
        );

        var decrypted = Decrypt(Encrypt(manifest, key), key, EncryptionAlgorithm.Aegis256);

        Assert.NotNull(decrypted);
        Assert.Null(decrypted.Directories);
    }

    [Fact]
    internal void Decrypt_ReadsEveryReferenceToAPackWithOneSharedName()
    {
        using var key = TestCrypto.Key(EncryptionAlgorithm.Aegis256);
        var manifest = SampleManifest(EncryptionAlgorithm.Aegis256, KeyDerivationAlgorithm.Argon2id, null);

        var decrypted = Decrypt(Encrypt(manifest, key), key, EncryptionAlgorithm.Aegis256);

        Assert.NotNull(decrypted);
        var packNames = decrypted.Files.SelectMany(static f => f.Chunks).Select(static c => c.Pack).ToList();
        Assert.Equal(3, packNames.Count(static name => name == PackA));
        Assert.Equal(1, packNames.Count(static name => name == PackB));
        Assert.All(packNames, name => Assert.Same(packNames.First(other => other == name), name));
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256, KeyDerivationAlgorithm.Argon2id, 0, 0)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, KeyDerivationAlgorithm.Scrypt, 1, 1)]
    internal void Encrypt_WritesTheDocumentedPreambleAndAPaddedPayloadAuthenticatedUnderIt(
        EncryptionAlgorithm algorithm,
        KeyDerivationAlgorithm keyDerivation,
        byte algorithmByte,
        byte keyDerivationByte
    )
    {
        using var key = TestCrypto.Key(algorithm);
        var manifest = SampleManifest(algorithm, keyDerivation, null);
        var parameters = manifest.Header.KeyDerivationParameters;
        var nonceSize = EncryptionConstants.GetNonceSize(algorithm);

        var file = Encrypt(manifest, key);

        Assert.Equal(14, ManifestCodec.IdentificationSize);
        Assert.Equal(30, ManifestCodec.PreambleHeaderSize);
        Assert.Equal("BZC"u8.ToArray(), file[..3]);
        Assert.Equal(ManifestCodec.FormatVersion, file[3]);
        Assert.Equal(1, ManifestCodec.FormatVersion);
        Assert.Equal(algorithmByte, file[4]);
        Assert.Equal(keyDerivationByte, file[5]);
        Assert.Equal(parameters.MemorySize, BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(6)));
        Assert.Equal(parameters.Iterations, BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(10)));
        Assert.Equal(manifest.MasterSalt, file[14..30]);

        var payload = DecryptPayload(file, key, algorithm);
        var documentLength = BinaryPrimitives.ReadInt32LittleEndian(payload);
        var frameLength = BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(4));

        Assert.Equal(30 + nonceSize + payload.Length + EncryptionConstants.GetTagSize(algorithm), file.Length);
        Assert.Equal(LengthPadding.GetPaddedLength(ManifestCodec.PayloadHeaderSize + frameLength), payload.Length);
        Assert.True(TestCrypto.IsZero(payload.AsSpan(8 + frameLength)));
        var document = new byte[documentLength];
        Assert.Equal(documentLength, TestCrypto.Compression.Decompress(payload.AsSpan(8, frameLength), document));
        Assert.True(frameLength < documentLength);
        using var json = JsonDocument.Parse(document);
        Assert.Equal(JsonValueKind.Object, json.RootElement.ValueKind);
    }

    [Fact]
    internal void Encrypt_WritesTheDocumentWithTheFormatsMemberNamesAndOmitsWhatIsAbsent()
    {
        using var key = TestCrypto.Key(EncryptionAlgorithm.Aegis256);
        var manifest = SampleManifest(EncryptionAlgorithm.Aegis256, KeyDerivationAlgorithm.Argon2id, ["dir"]);
        var withoutFolders = manifest with { Directories = null };

        using var document = ReadDocument(Encrypt(manifest, key), key);
        using var documentWithoutFolders = ReadDocument(Encrypt(withoutFolders, key), key);

        var root = document.RootElement;
        Assert.Equal(["Compression", "Files", "Directories"], Names(root));
        Assert.Equal(["Compression", "Files"], Names(documentWithoutFolders.RootElement));
        Assert.Equal(2, root.GetProperty("Compression").GetInt32());

        var files = root.GetProperty("Files").EnumerateArray().ToArray();
        var withEverything = files.Single(static f => f.GetProperty("OriginalPath").GetString() == "b.jpg");
        var withNothing = files.Single(static f => f.GetProperty("OriginalPath").GetString() == "empty.bin");
        var compressedChunk = files
            .Single(static f => f.GetProperty("OriginalPath").GetString() == "a/doc.txt")
            .GetProperty("Chunks")[0];
        var plainChunk = withEverything.GetProperty("Chunks")[0];

        Assert.Equal(["OriginalPath", "LastWriteTimeUtc", "Chunks", "Attributes", "UnixMode"], Names(withEverything));
        Assert.Equal(3, withEverything.GetProperty("Attributes").GetInt32());
        Assert.Equal(["OriginalPath", "LastWriteTimeUtc", "Chunks"], Names(withNothing));
        Assert.Equal(["Hash", "Size", "Pack", "Offset", "Length", "Compressed"], Names(compressedChunk));
        Assert.Equal(Convert.ToBase64String(TestCrypto.Bytes(EncryptionConstants.ChunkHashSize, 2)), compressedChunk.GetProperty("Hash").GetString());
        Assert.True(compressedChunk.GetProperty("Compressed").GetBoolean());
        Assert.Equal(["Hash", "Size", "Pack", "Offset", "Length"], Names(plainChunk));
    }

    [Fact]
    internal void Decrypt_OfAManifestBuiltByHandFromTheDocumentedLayout_ReadsEveryField()
    {
        using var key = TestCrypto.Key(EncryptionAlgorithm.XChaCha20Poly1305);
        const string Json = """
            {"Compression":1,"Files":[
              {"OriginalPath":"docs/a.txt","LastWriteTimeUtc":"2024-05-06T07:08:09.1234567Z","Attributes":2,"UnixMode":420,
               "Chunks":[{"Hash":"AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQE=","Size":10,"Pack":"0123456789abcdef0123456789abcdef","Offset":64,"Length":50,"Compressed":true},
                         {"Hash":"\u002B/v7\u002B/v7\u002B/v7\u002B/v7\u002B/v7\u002B/v7\u002B/v7\u002B/v7\u002B/v7\u002B/v7\u002B/s=","Size":7,"Pack":"fedcba9876543210fedcba9876543210","Offset":0,"Length":47}]}],
             "Directories":["empty"]}
            """;
        var frame = TestCrypto.Compress(Encoding.UTF8.GetBytes(Json));
        var payload = Payload(Encoding.UTF8.GetByteCount(Json), frame, padding: 37);

        var manifest = Decrypt(Craft(EncryptionAlgorithm.XChaCha20Poly1305, key, payload), key, EncryptionAlgorithm.XChaCha20Poly1305);

        Assert.NotNull(manifest);
        Assert.Equal(
            new ManifestHeader(
                EncryptionAlgorithm.XChaCha20Poly1305,
                KeyDerivationAlgorithm.Argon2id,
                new KeyDerivationParameters(262_144, 4),
                CompressionMode.Full
            ),
            manifest.Header
        );
        Assert.Equal(CraftedSalt, manifest.MasterSalt);
        Assert.Equal(["empty"], manifest.Directories);
        var entry = Assert.Single(manifest.Files);
        Assert.Equal("docs/a.txt", entry.OriginalPath);
        Assert.Equal(new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc).AddTicks(1_234_567), entry.LastWriteTimeUtc);
        Assert.Equal(ManifestFileAttributes.Hidden, entry.Attributes);
        Assert.Equal(420, entry.UnixMode);
        Assert.Equal(
            [new ChunkManifestChunkRef(Repeated(0x01), 10, PackA, 64, 50, Compressed: true), new ChunkManifestChunkRef(Repeated(0xFB), 7, PackB, 0, 47)],
            entry.Chunks
        );
        Assert.Equal(17, entry.TotalSize);
    }

    [Theory]
    [MemberData(nameof(MalformedPayloads))]
    internal void Decrypt_OfAnAuthenticatedButMalformedPayload_ReturnsNull(string malformation, byte[] payload)
    {
        using var key = TestCrypto.Key(EncryptionAlgorithm.Aegis256);

        var manifest = Decrypt(Craft(EncryptionAlgorithm.Aegis256, key, payload), key, EncryptionAlgorithm.Aegis256);

        Assert.True(manifest is null, malformation);
    }

    [Theory]
    [InlineData("master salt")]
    [InlineData("nonce")]
    [InlineData("first ciphertext byte")]
    [InlineData("last tag byte")]
    [InlineData("truncated payload")]
    [InlineData("weaker key derivation cost")]
    [InlineData("other key derivation function")]
    internal void Decrypt_OfATamperedPreamble_ReturnsNull(string tampering)
    {
        using var key = TestCrypto.Key(EncryptionAlgorithm.Aegis256);
        var preamble = ReadPreamble(Encrypt(SampleManifest(EncryptionAlgorithm.Aegis256, KeyDerivationAlgorithm.Argon2id, null), key));

        var tampered = tampering switch
        {
            "master salt" => preamble with { MasterSalt = Flip(preamble.MasterSalt, 0) },
            "nonce" => preamble with { Nonce = Flip(preamble.Nonce, 5) },
            "first ciphertext byte" => preamble with { EncryptedPayload = Flip(preamble.EncryptedPayload, 0) },
            "last tag byte" => preamble with { EncryptedPayload = Flip(preamble.EncryptedPayload, preamble.EncryptedPayload.Length - 1) },
            "truncated payload" => preamble with { EncryptedPayload = preamble.EncryptedPayload[..^1] },
            "weaker key derivation cost" => preamble with { KeyDerivationParameters = new(KeyDerivationPolicy.Argon2idMinimumMemorySize, 1) },
            _ => preamble with { KeyDerivation = KeyDerivationAlgorithm.Scrypt, KeyDerivationParameters = new(262_144, 1) },
        };

        Assert.NotNull(Decrypt(preamble, key, EncryptionAlgorithm.Aegis256));
        Assert.Null(Decrypt(tampered, key, EncryptionAlgorithm.Aegis256));
    }

    [Theory]
    [InlineData("undefined cipher")]
    [InlineData("undefined key derivation function")]
    [InlineData("cost the policy refuses")]
    [InlineData("short master salt")]
    [InlineData("long master salt")]
    [InlineData("short nonce")]
    [InlineData("payload shorter than a tag and the lengths")]
    internal void Decrypt_OfAStructurallyInvalidPreamble_ReturnsNull(string defect)
    {
        using var key = TestCrypto.Key(EncryptionAlgorithm.XChaCha20Poly1305);
        var preamble = ReadPreamble(Encrypt(SampleManifest(EncryptionAlgorithm.XChaCha20Poly1305, KeyDerivationAlgorithm.Scrypt, null), key));

        var invalid = defect switch
        {
            "undefined cipher" => preamble with { Algorithm = (EncryptionAlgorithm)9 },
            "undefined key derivation function" => preamble with { KeyDerivation = (KeyDerivationAlgorithm)9 },
            "cost the policy refuses" => preamble with { KeyDerivationParameters = new(1024, 1) },
            "short master salt" => preamble with { MasterSalt = preamble.MasterSalt[..^1] },
            "long master salt" => preamble with { MasterSalt = [.. preamble.MasterSalt, 0] },
            "short nonce" => preamble with { Nonce = preamble.Nonce[..^1] },
            _ => preamble with { EncryptedPayload = new byte[EncryptionConstants.GetTagSize(EncryptionAlgorithm.XChaCha20Poly1305) + 7] },
        };

        Assert.Null(Decrypt(invalid, key, EncryptionAlgorithm.XChaCha20Poly1305));
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305)]
    internal void Decrypt_UnderAnotherKey_ReturnsNull(EncryptionAlgorithm algorithm)
    {
        using var key = TestCrypto.Key(algorithm, seed: 1);
        using var otherKey = TestCrypto.Key(algorithm, seed: 2);
        var preamble = ReadPreamble(Encrypt(SampleManifest(algorithm, KeyDerivationAlgorithm.Argon2id, null), key));

        Assert.Null(Decrypt(preamble, otherKey, algorithm));
    }

    [Fact]
    internal void Decrypt_WithAKeyOfAnotherCipher_ReturnsNull()
    {
        using var key = TestCrypto.Key(EncryptionAlgorithm.Aegis256);
        using var otherCipherKey = TestCrypto.Key(EncryptionAlgorithm.XChaCha20Poly1305);
        var preamble = ReadPreamble(Encrypt(SampleManifest(EncryptionAlgorithm.Aegis256, KeyDerivationAlgorithm.Argon2id, null), key));

        Assert.Null(Decrypt(preamble, otherCipherKey, EncryptionAlgorithm.Aegis256));
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305)]
    internal void Decrypt_AfterFlippingAnySingleBitOfTheFile_RecoversNothing(EncryptionAlgorithm algorithm)
    {
        var masterKey = TestCrypto.MasterKey(9);
        using var keys = ArchiveKeys.FromMasterKey(masterKey, TestCrypto.Encryption(algorithm), TestCrypto.ChunkHash);
        var manifest = new ChunkManifestData(
            new ManifestHeader(algorithm, KeyDerivationAlgorithm.Argon2id, new(262_144, 4), CompressionMode.None),
            TestCrypto.Bytes(16, 1),
            [new ChunkManifestFileEntry("a", [], Modified)]
        );
        var file = Encrypt(manifest, keys.ManifestEncryptionKey);
        Assert.NotNull(Decrypt(file, keys.ManifestEncryptionKey, algorithm));

        for (var index = 0; index < file.Length; index++)
        {
            foreach (var bit in Bits)
            {
                var tampered = (byte[])file.Clone();
                tampered[index] ^= bit;
                var preamble = ManifestCodec.ReadPreamble(tampered);

                if (preamble is null)
                {
                    continue;
                }

                var encryption = TestCrypto.Encryption(preamble.Algorithm);
                using var tamperedKeys = ArchiveKeys.FromMasterKey(masterKey, encryption, TestCrypto.ChunkHash);
                Assert.Null(ManifestCodec.Decrypt(preamble, tamperedKeys.ManifestEncryptionKey, encryption, TestCrypto.Compression));
            }
        }
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305)]
    internal void Encrypt_TheSameManifestTwice_DrawsAFreshNonceAndBothDecrypt(EncryptionAlgorithm algorithm)
    {
        using var key = TestCrypto.Key(algorithm);
        var manifest = SampleManifest(algorithm, KeyDerivationAlgorithm.Argon2id, null);

        var first = Encrypt(manifest, key);
        var second = Encrypt(manifest, key);

        var nonceRange = new Range(30, 30 + EncryptionConstants.GetNonceSize(algorithm));
        Assert.Equal(first[..30], second[..30]);
        Assert.NotEqual(first[nonceRange], second[nonceRange]);
        Assert.NotNull(Decrypt(first, key, algorithm));
        Assert.NotNull(Decrypt(second, key, algorithm));
    }

    [Theory]
    [InlineData(SegmentSize - 4096)]
    [InlineData(SegmentSize - 1)]
    [InlineData(SegmentSize)]
    [InlineData(SegmentSize + 1)]
    [InlineData(2 * SegmentSize)]
    internal void Encrypt_CompressesADocumentOfAnyLengthInSegmentsThatReadBackAsOne(int documentLength)
    {
        using var key = TestCrypto.Key(EncryptionAlgorithm.Aegis256);
        var manifest = ManifestWithDocumentOf(documentLength);
        var compression = new RecordingCompressionStrategy();

        var file = Encrypt(manifest, key, compression);

        var payload = DecryptPayload(file, key, EncryptionAlgorithm.Aegis256);
        Assert.Equal(documentLength, BinaryPrimitives.ReadInt32LittleEndian(payload));
        Assert.Equal(documentLength, compression.CompressedLengths.Sum());
        Assert.All(compression.CompressedLengths, static length => Assert.InRange(length, 1, SegmentSize));
        var decrypted = Decrypt(file, key, EncryptionAlgorithm.Aegis256);
        Assert.NotNull(decrypted);
        Assert.Empty(decrypted.Files);
        Assert.Equal(manifest.Directories, decrypted.Directories);
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305)]
    internal void EncryptThenDecrypt_OfADocumentOfSeveralSegments_RestoresEveryEntry(EncryptionAlgorithm algorithm)
    {
        using var key = TestCrypto.Key(algorithm);
        var sample = SampleManifest(algorithm, KeyDerivationAlgorithm.Argon2id, ["empty"]);
        var manifest = sample with
        {
            Files =
            [
                .. Enumerable.Range(0, 500).Select(static file => new ChunkManifestFileEntry(
                    $"folder/{file:D3}-".PadRight(8000, 'x'),
                    [.. Enumerable.Range(0, 60).Select(chunk => Chunk((byte)(file + chunk), chunk % 2 == 0 ? PackA : PackB, (file * 60) + chunk, chunk % 3 == 0))],
                    Modified.AddTicks(file),
                    file % 2 == 0 ? ManifestFileAttributes.ReadOnly : null,
                    file % 3 == 0 ? file : null
                )),
            ],
        };
        var compression = new RecordingCompressionStrategy();

        var decrypted = Decrypt(Encrypt(manifest, key, compression), key, algorithm);

        Assert.True(compression.CompressedLengths.Count > 2);
        Assert.NotNull(decrypted);
        Assert.Equal(manifest.Header, decrypted.Header);
        Assert.Equal(manifest.Directories, decrypted.Directories);
        Assert.Equal(manifest.Files.Count, decrypted.Files.Count);

        foreach (var (expected, actual) in manifest.Files.Zip(decrypted.Files))
        {
            Assert.Equal(expected.Chunks, actual.Chunks);
            Assert.Equal(expected, actual with { Chunks = expected.Chunks });
        }
    }

    [Theory]
    [InlineData('a', SegmentSize + 1)]
    [InlineData('\u00F1', SegmentSize / 5)]
    internal void EncryptThenDecrypt_OfANameLongerThanASegment_RestoresIt(char character, int length)
    {
        using var key = TestCrypto.Key(EncryptionAlgorithm.Aegis256);
        var manifest = SampleManifest(EncryptionAlgorithm.Aegis256, KeyDerivationAlgorithm.Argon2id, ["first", "m" + new string(character, length), "zlast"]);
        var compression = new RecordingCompressionStrategy();

        var decrypted = Decrypt(Encrypt(manifest, key, compression), key, EncryptionAlgorithm.Aegis256);

        Assert.Equal(2, compression.CompressedLengths.Count);
        Assert.True(compression.CompressedLengths[1] > SegmentSize);
        Assert.NotNull(decrypted);
        Assert.Equal(manifest.Directories, decrypted.Directories);
        Assert.Equal(manifest.Files.Count, decrypted.Files.Count);
    }

    [Fact]
    internal void Encrypt_OfADocumentLongerThanTheFormatRecords_Throws()
    {
        using var key = TestCrypto.Key(EncryptionAlgorithm.Aegis256);
        const int NameLength = 1024 * 1024;
        var names = Enumerable.Repeat(new string('a', NameLength), (Array.MaxLength / NameLength) + 1).ToArray();
        var manifest = SampleManifest(EncryptionAlgorithm.Aegis256, KeyDerivationAlgorithm.Argon2id, names);

        var exception = Assert.Throws<InvalidOperationException>(() => Encrypt(manifest, key, new DiscardingCompressionStrategy()));

        Assert.Contains("2 GiB", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    internal void Encrypt_WipesTheRentedBuffersTheDocumentPassedThrough(int failOnCompression)
    {
        using var key = TestCrypto.Key(EncryptionAlgorithm.Aegis256);
        var manifest = ManifestWithDocumentOf(2 * SegmentSize);
        var compression = new RecordingCompressionStrategy(failOnCompression);
        byte[][] rented = [ArrayPool<byte>.Shared.Rent(SegmentSize), ArrayPool<byte>.Shared.Rent(2 * SegmentSize)];

        foreach (var array in rented)
        {
            ArrayPool<byte>.Shared.Return(array, clearArray: true);
        }

        var exception = Record.Exception(() => Encrypt(manifest, key, compression));

        Assert.Same(failOnCompression is 0 ? null : compression.CompressionFailure, exception);
        Assert.All(rented, static array => Assert.True(TestCrypto.IsZero(array)));
    }

    [Theory]
    [InlineData(15)]
    [InlineData(17)]
    internal void Encrypt_WithAMasterSaltOfTheWrongLength_Throws(int saltLength)
    {
        using var key = TestCrypto.Key(EncryptionAlgorithm.Aegis256);
        var manifest = SampleManifest(EncryptionAlgorithm.Aegis256, KeyDerivationAlgorithm.Argon2id, null) with
        {
            MasterSalt = new byte[saltLength],
        };

        var exception = Assert.Throws<ArgumentException>(() => Encrypt(manifest, key));

        Assert.Equal("masterSalt", exception.ParamName);
    }

    [Fact]
    internal void Encrypt_WithKeyDerivationCostThePolicyRefuses_Throws()
    {
        using var key = TestCrypto.Key(EncryptionAlgorithm.Aegis256);
        var manifest = SampleManifest(EncryptionAlgorithm.Aegis256, KeyDerivationAlgorithm.Argon2id, null);
        manifest = manifest with { Header = manifest.Header with { KeyDerivationParameters = new(1024, 1) } };

        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => Encrypt(manifest, key));

        Assert.Equal("keyDerivationParameters", exception.ParamName);
    }

    [Fact]
    internal void Encrypt_WithAnUndefinedCipher_Throws()
    {
        using var key = TestCrypto.Key(EncryptionAlgorithm.Aegis256);
        var manifest = SampleManifest(EncryptionAlgorithm.Aegis256, KeyDerivationAlgorithm.Argon2id, null);
        manifest = manifest with { Header = manifest.Header with { EncryptionAlgorithm = (EncryptionAlgorithm)4 } };

        _ = Assert.Throws<ArgumentOutOfRangeException>(
            () => ManifestCodec.Encrypt(manifest, key, TestCrypto.Encryption(EncryptionAlgorithm.Aegis256), TestCrypto.Compression)
        );
    }

    [Fact]
    internal void Encrypt_WithAnUndefinedCompressionMode_Throws()
    {
        using var key = TestCrypto.Key(EncryptionAlgorithm.Aegis256);
        var manifest = SampleManifest(EncryptionAlgorithm.Aegis256, KeyDerivationAlgorithm.Argon2id, null);
        manifest = manifest with { Header = manifest.Header with { Compression = (CompressionMode)9 } };

        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => Encrypt(manifest, key));

        Assert.Equal("manifestData", exception.ParamName);
    }

    [Theory]
    [InlineData("manifestData")]
    [InlineData("encryptionKey")]
    [InlineData("encryption")]
    [InlineData("compression")]
    internal void Encrypt_WithNullArgument_Throws(string nullArgument)
    {
        using var realKey = TestCrypto.Key(EncryptionAlgorithm.Aegis256);

        var exception = Assert.Throws<ArgumentNullException>(
            () => ManifestCodec.Encrypt(
                nullArgument is "manifestData" ? null! : SampleManifest(EncryptionAlgorithm.Aegis256, KeyDerivationAlgorithm.Argon2id, null),
                nullArgument is "encryptionKey" ? null! : realKey,
                nullArgument is "encryption" ? null! : TestCrypto.Encryption(EncryptionAlgorithm.Aegis256),
                nullArgument is "compression" ? null! : TestCrypto.Compression
            )
        );

        Assert.Equal(nullArgument, exception.ParamName);
    }

    [Theory]
    [InlineData("preamble")]
    [InlineData("encryptionKey")]
    [InlineData("encryption")]
    [InlineData("compression")]
    internal void Decrypt_WithNullArgument_Throws(string nullArgument)
    {
        using var realKey = TestCrypto.Key(EncryptionAlgorithm.Aegis256);
        var preamble = ReadPreamble(Encrypt(SampleManifest(EncryptionAlgorithm.Aegis256, KeyDerivationAlgorithm.Argon2id, null), realKey));

        var exception = Assert.Throws<ArgumentNullException>(
            () => ManifestCodec.Decrypt(
                nullArgument is "preamble" ? null! : preamble,
                nullArgument is "encryptionKey" ? null! : realKey,
                nullArgument is "encryption" ? null! : TestCrypto.Encryption(EncryptionAlgorithm.Aegis256),
                nullArgument is "compression" ? null! : TestCrypto.Compression
            )
        );

        Assert.Equal(nullArgument, exception.ParamName);
    }

    [Theory]
    [InlineData("BZC", 1, 0, 0, 262_144, 4, true)]
    [InlineData("BZC", 1, 1, 1, 131_072, 4, true)]
    [InlineData("BZX", 1, 0, 0, 262_144, 4, false)]
    [InlineData("XZC", 1, 0, 0, 262_144, 4, false)]
    [InlineData("bzc", 1, 0, 0, 262_144, 4, false)]
    [InlineData("BZC", 0, 0, 0, 262_144, 4, false)]
    [InlineData("BZC", 2, 0, 0, 262_144, 4, false)]
    [InlineData("BZC", 1, 2, 0, 262_144, 4, false)]
    [InlineData("BZC", 1, 255, 0, 262_144, 4, false)]
    [InlineData("BZC", 1, 0, 2, 262_144, 4, false)]
    [InlineData("BZC", 1, 0, 0, 65_535, 4, false)]
    [InlineData("BZC", 1, 0, 0, 262_144, 0, false)]
    [InlineData("BZC", 1, 0, 0, -1, 4, false)]
    [InlineData("BZC", 1, 0, 0, 262_144, -1, false)]
    [InlineData("BZC", 1, 0, 1, 196_608, 1, false)]
    internal void IsSupported_RecognizesOnlyTheSignatureVersionKnownAlgorithmsAndAcceptedCost(
        string signature,
        byte version,
        byte algorithm,
        byte keyDerivation,
        int memorySize,
        int iterations,
        bool expected
    )
    {
        var identification = Identification(signature, version, algorithm, keyDerivation, memorySize, iterations);

        Assert.Equal(expected, ManifestCodec.IsSupported(identification));
        Assert.Equal(expected, ManifestCodec.TryIdentify(identification, out var identified));
        Assert.Equal(expected ? (EncryptionAlgorithm)algorithm : default, identified);
        Assert.Equal(expected, ManifestCodec.IsSupported([.. identification, .. new byte[100]]));
    }

    [Fact]
    internal void IsSupported_OfFewerBytesThanTheIdentification_IsFalse()
    {
        var identification = Identification("BZC", 1, 0, 0, 262_144, 4);

        Assert.False(ManifestCodec.IsSupported(identification.AsSpan(0, ManifestCodec.IdentificationSize - 1)));
        Assert.False(ManifestCodec.IsSupported([]));
        Assert.False(ManifestCodec.TryIdentify(identification.AsSpan(0, 3), out _));
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256, 102)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, 78)]
    internal void GetMinimumManifestSize_IsThePreambleNonceLengthsAndTag(EncryptionAlgorithm algorithm, int expected)
    {
        Assert.Equal(expected, ManifestCodec.GetMinimumManifestSize(algorithm));
    }

    [Fact]
    internal void GetMinimumManifestSize_OfAnUndefinedCipher_Throws()
    {
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => ManifestCodec.GetMinimumManifestSize((EncryptionAlgorithm)3));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(14)]
    [InlineData(29)]
    internal void ReadPreamble_OfAFileShorterThanThePreamble_Throws(int length)
    {
        var file = Identification("BZC", 1, 0, 0, 262_144, 4);
        Array.Resize(ref file, length);

        _ = Assert.Throws<InvalidDataException>(() => ManifestCodec.ReadPreamble(file));
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305)]
    internal void ReadPreamble_OfAFileWithoutRoomForTheNonce_Throws(EncryptionAlgorithm algorithm)
    {
        var file = new byte[30 + EncryptionConstants.GetNonceSize(algorithm) - 1];
        Header(algorithm).CopyTo(file, 0);

        _ = Assert.Throws<InvalidDataException>(() => ManifestCodec.ReadPreamble(file));
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305)]
    internal void ReadPreamble_SplitsThePreambleNonceAndCiphertext(EncryptionAlgorithm algorithm)
    {
        var nonceSize = EncryptionConstants.GetNonceSize(algorithm);
        var nonce = TestCrypto.Bytes(nonceSize, 0x70);
        var ciphertext = TestCrypto.Bytes(41, 0x90);

        var preamble = ManifestCodec.ReadPreamble([.. Header(algorithm), .. nonce, .. ciphertext]);
        var bare = ManifestCodec.ReadPreamble([.. Header(algorithm), .. nonce]);

        Assert.NotNull(preamble);
        Assert.Equal(algorithm, preamble.Algorithm);
        Assert.Equal(KeyDerivationAlgorithm.Argon2id, preamble.KeyDerivation);
        Assert.Equal(new KeyDerivationParameters(262_144, 4), preamble.KeyDerivationParameters);
        Assert.Equal(CraftedSalt, preamble.MasterSalt);
        Assert.Equal(nonce, preamble.Nonce);
        Assert.Equal(ciphertext, preamble.EncryptedPayload);
        Assert.NotNull(bare);
        Assert.Empty(bare.EncryptedPayload);
    }

    [Fact]
    internal void ReadPreamble_OfAManifestThisVersionCannotRead_ReturnsNull()
    {
        var file = new byte[200];
        Header(EncryptionAlgorithm.Aegis256).CopyTo(file, 0);
        file[3] = 2;

        Assert.Null(ManifestCodec.ReadPreamble(file));
    }

    private static ChunkManifestData SampleManifest(
        EncryptionAlgorithm algorithm,
        KeyDerivationAlgorithm keyDerivation,
        IReadOnlyList<string>? directories
    )
    {
        return new ChunkManifestData(
            new ManifestHeader(
                algorithm,
                keyDerivation,
                KeyDerivationPolicy.GetDefault(keyDerivation),
                CompressionMode.Automatic
            ),
            TestCrypto.Bytes(EncryptionConstants.SaltSize, 0x40),
            [
                new ChunkManifestFileEntry(
                    "b.jpg",
                    [Chunk(1, PackA, 0, compressed: false)],
                    Modified,
                    ManifestFileAttributes.ReadOnly | ManifestFileAttributes.Hidden,
                    Convert.ToInt32("644", 8)
                ),
                new ChunkManifestFileEntry(
                    "a/doc.txt",
                    [Chunk(2, PackA, 1000, compressed: true), Chunk(3, PackB, 0, compressed: false)],
                    Modified.AddDays(-3)
                ),
                new ChunkManifestFileEntry("empty.bin", [], DateTime.UnixEpoch),
                new ChunkManifestFileEntry("B.txt", [Chunk(2, PackA, 1000, compressed: true)], Modified, ManifestFileAttributes.None),
            ],
            directories
        );
    }

    private static ChunkManifestData ManifestWithDocumentOf(int documentLength)
    {
        const string DocumentWithoutNames = """{"Compression":2,"Files":[],"Directories":[]}""";
        const int NameLength = 1000;
        const int EncodedNameLength = NameLength + 3;
        var namesLength = documentLength - DocumentWithoutNames.Length + 1;
        var count = namesLength / EncodedNameLength;
        var lastNameLength = NameLength + (namesLength % EncodedNameLength);

        return SampleManifest(
            EncryptionAlgorithm.Aegis256,
            KeyDerivationAlgorithm.Argon2id,
            [.. Enumerable.Range(1, count).Select(index => $"{index:D6}".PadRight(index == count ? lastNameLength : NameLength, 'a'))]
        ) with
        {
            Files = [],
        };
    }

    private static ChunkManifestChunkRef Chunk(byte seed, string pack, int offset, bool compressed)
    {
        return new ChunkManifestChunkRef(
            ChunkHash.FromBytes(TestCrypto.Bytes(EncryptionConstants.ChunkHashSize, seed)),
            1000 + seed,
            pack,
            offset,
            900 + seed,
            compressed
        );
    }

    private static byte[] Encrypt(ChunkManifestData manifest, IEncryptionKey key, ICompressionStrategy? compression = null)
    {
        return ManifestCodec.Encrypt(
            manifest,
            key,
            TestCrypto.Encryption(manifest.Header.EncryptionAlgorithm),
            compression ?? TestCrypto.Compression
        );
    }

    private static ManifestPreamble ReadPreamble(byte[] file)
    {
        var preamble = ManifestCodec.ReadPreamble(file);
        Assert.NotNull(preamble);
        return preamble;
    }

    private static ChunkManifestData? Decrypt(byte[] file, IEncryptionKey key, EncryptionAlgorithm algorithm)
    {
        return Decrypt(ReadPreamble(file), key, algorithm);
    }

    private static ChunkManifestData? Decrypt(ManifestPreamble preamble, IEncryptionKey key, EncryptionAlgorithm algorithm)
    {
        return ManifestCodec.Decrypt(preamble, key, TestCrypto.Encryption(algorithm), TestCrypto.Compression);
    }

    private static byte[] DecryptPayload(byte[] file, IEncryptionKey key, EncryptionAlgorithm algorithm)
    {
        var nonceSize = EncryptionConstants.GetNonceSize(algorithm);
        var ciphertext = file.AsSpan(30 + nonceSize);
        var payload = new byte[ciphertext.Length - EncryptionConstants.GetTagSize(algorithm)];
        TestCrypto.Encryption(algorithm).DecryptChunk(ciphertext, key, file.AsSpan(30, nonceSize), file.AsSpan(0, 30), payload);
        return payload;
    }

    private static JsonDocument ReadDocument(byte[] file, IEncryptionKey key)
    {
        var payload = DecryptPayload(file, key, EncryptionAlgorithm.Aegis256);
        var document = new byte[BinaryPrimitives.ReadInt32LittleEndian(payload)];
        _ = TestCrypto.Compression.Decompress(payload.AsSpan(8, BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(4))), document);
        return JsonDocument.Parse(document);
    }

    private static string[] Names(JsonElement element)
    {
        return [.. element.EnumerateObject().Select(static property => property.Name)];
    }

    private static byte[] Flip(byte[] bytes, int index)
    {
        var flipped = (byte[])bytes.Clone();
        flipped[index] ^= 0x01;
        return flipped;
    }

    private static byte[] Identification(
        string signature,
        byte version,
        byte algorithm,
        byte keyDerivation,
        int memorySize,
        int iterations
    )
    {
        var identification = new byte[ManifestCodec.IdentificationSize];
        _ = Encoding.ASCII.GetBytes(signature, identification);
        identification[3] = version;
        identification[4] = algorithm;
        identification[5] = keyDerivation;
        BinaryPrimitives.WriteInt32LittleEndian(identification.AsSpan(6), memorySize);
        BinaryPrimitives.WriteInt32LittleEndian(identification.AsSpan(10), iterations);
        return identification;
    }

    private static byte[] Header(EncryptionAlgorithm algorithm)
    {
        return [.. Identification("BZC", 1, (byte)algorithm, (byte)KeyDerivationAlgorithm.Argon2id, 262_144, 4), .. CraftedSalt];
    }

    private static byte[] Craft(EncryptionAlgorithm algorithm, IEncryptionKey key, byte[] payload)
    {
        var header = Header(algorithm);
        var nonceSize = EncryptionConstants.GetNonceSize(algorithm);
        var file = new byte[header.Length + nonceSize + payload.Length + EncryptionConstants.GetTagSize(algorithm)];
        header.CopyTo(file, 0);
        RandomNumberGenerator.Fill(file.AsSpan(header.Length, nonceSize));
        TestCrypto.Encryption(algorithm).EncryptChunk(
            payload,
            key,
            file.AsSpan(header.Length, nonceSize),
            header,
            file.AsSpan(header.Length + nonceSize)
        );
        return file;
    }

    private static byte[] Payload(int documentLength, byte[] frame, int? frameLength = null, int padding = 0)
    {
        var payload = new byte[ManifestCodec.PayloadHeaderSize + frame.Length + padding];
        BinaryPrimitives.WriteInt32LittleEndian(payload, documentLength);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(4), frameLength ?? frame.Length);
        frame.CopyTo(payload, ManifestCodec.PayloadHeaderSize);
        return payload;
    }

    private static byte[] Document(string json)
    {
        var document = Encoding.UTF8.GetBytes(json);
        return Payload(document.Length, TestCrypto.Compress(document));
    }

    private static byte[] Entry(string entryJson)
    {
        return Document("""{"Compression":0,"Files":[""" + entryJson + "]}");
    }

    private static byte[] ChunkEntry(string hashJson)
    {
        return Entry(
            """{"OriginalPath":"a.txt","LastWriteTimeUtc":"2024-01-01T00:00:00Z","Chunks":[{"Hash":"""
                + hashJson
                + ""","Size":1,"Pack":"0123456789abcdef0123456789abcdef","Offset":0,"Length":65}]}"""
        );
    }

    private static ChunkHash Repeated(byte value)
    {
        return ChunkHash.FromBytes(Enumerable.Repeat(value, EncryptionConstants.ChunkHashSize).ToArray());
    }
}
