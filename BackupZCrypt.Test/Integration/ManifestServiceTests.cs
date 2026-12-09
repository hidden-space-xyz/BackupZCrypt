using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Application.Manifest;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Test.Common;

using Microsoft.Extensions.DependencyInjection;

using NSubstitute;

namespace BackupZCrypt.Test.Integration;

/// <summary>
/// Integration tests for the manifest service: backup detection, the encrypted on-disk round trip,
/// the anti-tamper checks that bind the unencrypted preamble to the encrypted document, and the
/// temp-file-plus-rename write that must never leave a half-written manifest in place of a valid one.
/// </summary>
/// <remarks>
/// <para>
/// Every test here supplies the manifest key directly instead of deriving one from a password, so the
/// whole fixture runs without a single key derivation and stays cheap on a slow CI runner.
/// </para>
/// <para>
/// Cancellation of a real file read is asserted with <c>Assert.ThrowsAnyAsync&lt;T&gt;</c> rather than
/// <c>Assert.ThrowsAsync&lt;T&gt;</c>, because the I/O stack raises <see cref="TaskCanceledException"/>, which
/// derives from <see cref="OperationCanceledException"/>. Which of the two surfaces is an implementation
/// detail of the underlying read, so tightening the assertion back to the exact type makes the test fail
/// on an unrelated change.
/// </para>
/// </remarks>
public sealed class ManifestServiceTests
{
    /// <summary>
    /// The pack every sample chunk is recorded in.
    /// </summary>
    private const string PackName = "0123456789abcdef0123456789abcdef";

    /// <summary>
    /// The number of leading unencrypted bytes a chunked manifest reserves for its preamble header:
    /// the three-byte signature, the format version, the algorithm byte, the key derivation byte,
    /// the three 32-bit key derivation cost parameters, and the master salt.
    /// </summary>
    private const int PreambleHeaderLength = 18 + EncryptionConstants.SaltSize;

    /// <summary>
    /// The length of a file that could hold a manifest of any supported cipher, with a few bytes of
    /// payload to spare: the longest preamble, nonce, and tag any cipher needs, plus eight.
    /// </summary>
    private static readonly int PlausibleManifestLength =
        Enum.GetValues<EncryptionAlgorithm>().Max(ManifestCodec.GetMinimumManifestSize) + 8;

    /// <summary>
    /// A well-formed Base64 master salt of exactly <see cref="EncryptionConstants.SaltSize"/> bytes, used
    /// by the rejection cases that need every field except the one under test to be valid.
    /// </summary>
    private static readonly string ValidMasterSalt = Convert.ToBase64String(new byte[EncryptionConstants.SaltSize]);

    /// <summary>
    /// The only two codes a rejected manifest may report, held in a static field because a constant array
    /// built inline at the assertion site is what <c>CA1861</c> exists to stop.
    /// </summary>
    private static readonly MessageCode[] RejectionCodes =
    [
        MessageCode.ManifestInvalidMasterSalt,
        MessageCode.ManifestUnsupportedAlgorithm,
    ];

    /// <summary>
    /// Supplies manifests that must be rejected before anything is written, varying one field per case:
    /// a master salt of the wrong length, a master salt that is not Base64 at all, and each of the three
    /// algorithm identifiers set to a value outside its enum.
    /// </summary>
    /// <returns>One case per rejected combination of master salt and algorithm identifiers.</returns>
    public static TheoryData<string, EncryptionAlgorithm, KeyDerivationAlgorithm, CompressionMode> RejectedManifests()
    {
        return new()
        {
            {
                Convert.ToBase64String(new byte[EncryptionConstants.SaltSize / 2]),
                EncryptionAlgorithm.Aegis256,
                KeyDerivationAlgorithm.Argon2id,
                CompressionMode.None
            },
            {
                "not base64 !!",
                EncryptionAlgorithm.Aegis256,
                KeyDerivationAlgorithm.Argon2id,
                CompressionMode.None
            },
            {
                ValidMasterSalt,
                (EncryptionAlgorithm)99,
                KeyDerivationAlgorithm.Argon2id,
                CompressionMode.None
            },
            {
                ValidMasterSalt,
                EncryptionAlgorithm.Aegis256,
                (KeyDerivationAlgorithm)99,
                CompressionMode.None
            },
            {
                ValidMasterSalt,
                EncryptionAlgorithm.Aegis256,
                KeyDerivationAlgorithm.Argon2id,
                (CompressionMode)99
            },
        };
    }

    /// <summary>
    /// Builds a manifest with the requested number of entries, each carrying a distinct opaque hash so
    /// two manifests written into the same directory are trivially distinguishable once decrypted.
    /// </summary>
    /// <param name="fileCount">The number of file entries the manifest lists.</param>
    /// <returns>A manifest whose master salt is a fresh 16-byte value.</returns>
    private static ChunkManifestData NewManifest(int fileCount)
    {
        List<ChunkManifestFileEntry> files = [];

        for (var index = 0; index < fileCount; index++)
        {
            var raw = new byte[EncryptionConstants.SaltSize];
            Array.Fill(raw, (byte)index);
            var hash = Convert.ToBase64String(raw);

            files.Add(
                new ChunkManifestFileEntry(
                    string.Create(CultureInfo.InvariantCulture, $"file{index}.txt"),
                    index + 1,
                    [Ref(hash, index + 1)],
                    new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(index)
                )
            );
        }

        return new ChunkManifestData(
            new ManifestHeader(
                EncryptionAlgorithm.Aegis256,
                KeyDerivationAlgorithm.Argon2id,
                KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Argon2id),
                CompressionMode.None
            ),
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(EncryptionConstants.SaltSize)),
            files
        );
    }

    /// <summary>
    /// Builds a chunk reference stored uncompressed under AEGIS-256 in <see cref="PackName"/>.
    /// </summary>
    /// <param name="hash">The recorded chunk hash.</param>
    /// <param name="size">The recorded plaintext size.</param>
    /// <param name="offset">The chunk's offset in the pack.</param>
    /// <returns>The chunk reference.</returns>
    private static ChunkManifestChunkRef Ref(string hash, int size, int offset = 0)
    {
        return new ChunkManifestChunkRef(hash, size, PackName, offset, size + 64);
    }

    /// <summary>
    /// Encrypts a hand-written manifest document under a valid AEGIS-256 plus Argon2id preamble, so the AEAD
    /// tag verifies and decryption reaches the parsing and validation of the document itself.
    /// </summary>
    /// <param name="encryptionStrategies">The registered encryption strategies, looked up by algorithm.</param>
    /// <param name="key">The manifest encryption key.</param>
    /// <param name="preambleSalt">The 16-byte master salt recorded in the preamble and bound as associated data.</param>
    /// <param name="json">The document to encrypt.</param>
    /// <returns>A preamble that declares AEGIS-256 plus Argon2id and carries the encrypted document.</returns>
    private static ManifestPreamble EncryptDocument(
        IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy> encryptionStrategies,
        IEncryptionKey key,
        byte[] preambleSalt,
        string json
    )
    {
        var associatedData = SignedManifest(PreambleHeaderLength);
        associatedData[4] = (byte)EncryptionAlgorithm.Aegis256;
        associatedData[5] = (byte)KeyDerivationAlgorithm.Argon2id;
        preambleSalt.CopyTo(associatedData, 18);

        var nonce = RandomNumberGenerator.GetBytes(EncryptionConstants.GetNonceSize(EncryptionAlgorithm.Aegis256));
        var ciphertext = encryptionStrategies
            .Resolve(EncryptionAlgorithm.Aegis256)
            .EncryptToArray(Encoding.UTF8.GetBytes(json), key, nonce, associatedData);

        return new ManifestPreamble(
            EncryptionAlgorithm.Aegis256,
            KeyDerivationAlgorithm.Argon2id,
            KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Argon2id),
            preambleSalt,
            nonce,
            ciphertext
        );
    }

    /// <summary>
    /// Decrypts the manifest a backup folder holds and returns its JSON document, so a test can check
    /// what the file records rather than what the service rebuilds from it.
    /// </summary>
    /// <param name="encryptionStrategies">The registered encryption strategies, looked up by algorithm.</param>
    /// <param name="backupRoot">The backup folder holding the manifest.</param>
    /// <param name="key">The manifest encryption key.</param>
    /// <returns>The root element of the decrypted document.</returns>
    private static async Task<JsonElement> ReadDocumentAsync(
        IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy> encryptionStrategies,
        string backupRoot,
        IEncryptionKey key
    )
    {
        var manifest = await File.ReadAllBytesAsync(
            Path.Join(backupRoot, BackupConstants.ManifestFileName),
            TestContext.Current.CancellationToken
        );
        var nonceLength = EncryptionConstants.GetNonceSize((EncryptionAlgorithm)manifest[4]);

        var json = encryptionStrategies
            .Resolve((EncryptionAlgorithm)manifest[4])
            .DecryptChunk(
                manifest.AsSpan(PreambleHeaderLength + nonceLength),
                key,
                manifest.AsSpan(PreambleHeaderLength, nonceLength),
                manifest.AsSpan(0, PreambleHeaderLength)
            );

        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    /// <summary>
    /// Builds the bytes of a file long enough to hold a manifest preamble, a nonce, and a tag, whose
    /// preamble names the given cipher and Argon2id, without being a decryptable manifest.
    /// </summary>
    /// <param name="algorithm">The cipher identifier written into the preamble.</param>
    /// <returns>The file content.</returns>
    private static byte[] PlausibleManifest(byte algorithm)
    {
        var content = SignedManifest(PlausibleManifestLength);
        content[4] = algorithm;
        content[5] = (byte)KeyDerivationAlgorithm.Argon2id;
        return content;
    }

    /// <summary>
    /// Builds the bytes of a file as long as a manifest that does not open with the signature and the
    /// format version, although the algorithm identifiers it starts with are valid ones.
    /// </summary>
    /// <returns>The file content.</returns>
    private static byte[] UnsignedManifest()
    {
        var content = new byte[PlausibleManifestLength];
        content[0] = (byte)EncryptionAlgorithm.Aegis256;
        content[1] = (byte)KeyDerivationAlgorithm.Argon2id;
        return content;
    }

    /// <summary>
    /// Builds a zeroed buffer that opens with the manifest signature and the current format version,
    /// followed, where the buffer has room for them, by the default Argon2id cost parameters.
    /// </summary>
    /// <param name="length">The length of the buffer.</param>
    /// <returns>The buffer.</returns>
    private static byte[] SignedManifest(int length)
    {
        var content = new byte[length];
        "BZC"u8.CopyTo(content);
        content[3] = ManifestCodec.FormatVersion;

        if (length >= ManifestCodec.IdentificationSize)
        {
            var parameters = KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Argon2id);
            BinaryPrimitives.WriteInt32LittleEndian(content.AsSpan(6), parameters.MemorySize);
            BinaryPrimitives.WriteInt32LittleEndian(content.AsSpan(10), parameters.Iterations);
            BinaryPrimitives.WriteInt32LittleEndian(content.AsSpan(14), parameters.Parallelism);
        }

        return content;
    }

    /// <summary>
    /// Builds a manifest service whose manifest reads always fail, so the error handling of
    /// <c>DetectManifestKindAsync</c> can be reached without depending on platform-specific
    /// file-system permissions, which differ between the Windows dev box and the Linux CI runner.
    /// </summary>
    /// <param name="readFailure">The exception every attempt to open the manifest throws.</param>
    /// <returns>A service that reports a manifest as present but cannot read it.</returns>
    private static ManifestService CreateServiceWithFailingManifestRead(Exception readFailure)
    {
        var fileOperations = Substitute.For<IFileOperationsService>();
        _ = fileOperations.DirectoryExists(Arg.Any<string>()).Returns(true);
        _ = fileOperations.FileExists(Arg.Any<string>()).Returns(true);
        fileOperations
            .When(operations => operations.OpenReadStream(Arg.Any<string>(), Arg.Any<int>()))
            .Do(_ => throw readFailure);

        return new ManifestService(
            fileOperations,
            Substitute.For<IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>>()
        );
    }

    [Fact]
    internal async Task DetectManifestKindAsync_ManifestPresenceVaries_ReturnsExpectedKind()
    {
        await using var provider = TestHost.CreateProvider();
        var manifestService = provider.GetRequiredService<IManifestService>();

        using var empty = new TempDir();
        using var truncated = new TempDir();
        using var backup = new TempDir();

        _ = truncated.WriteFile(BackupConstants.ManifestFileName, []);
        _ = backup.WriteFile(BackupConstants.ManifestFileName, PlausibleManifest((byte)EncryptionAlgorithm.Aegis256));
        using var unsupported = new TempDir();
        _ = unsupported.WriteFile(BackupConstants.ManifestFileName, PlausibleManifest(0xEE));
        using var unsigned = new TempDir();
        _ = unsigned.WriteFile(BackupConstants.ManifestFileName, UnsignedManifest());
        var sibling = backup.WriteText("readme.txt", "not the manifest");

        var emptyKind = await manifestService.DetectManifestKindAsync(empty.Path, CancellationToken.None);
        var truncatedKind = await manifestService.DetectManifestKindAsync(truncated.Path, CancellationToken.None);
        var backupKind = await manifestService.DetectManifestKindAsync(backup.Path, CancellationToken.None);
        var unsupportedKind = await manifestService.DetectManifestKindAsync(unsupported.Path, CancellationToken.None);
        var unsignedKind = await manifestService.DetectManifestKindAsync(unsigned.Path, CancellationToken.None);
        var siblingKind = await manifestService.DetectManifestKindAsync(sibling, CancellationToken.None);
        var absentSiblingKind = await manifestService.DetectManifestKindAsync(
            Path.Join(backup.Path, "never-created.txt"),
            CancellationToken.None
        );
        var rootlessKind = await manifestService.DetectManifestKindAsync("bare-name-with-no-directory.txt", CancellationToken.None);

        Assert.Multiple(
            () => Assert.Equal(ManifestKind.Missing, emptyKind),
            () => Assert.Equal(ManifestKind.Damaged, truncatedKind),
            () => Assert.Equal(ManifestKind.Encrypted, backupKind),
            () => Assert.Equal(ManifestKind.Unsupported, unsupportedKind),
            () => Assert.Equal(ManifestKind.Unsupported, unsignedKind),
            () => Assert.Equal(ManifestKind.NotADirectory, siblingKind),
            () => Assert.Equal(ManifestKind.PathNotFound, absentSiblingKind),
            () => Assert.Equal(ManifestKind.PathNotFound, rootlessKind)
        );
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305)]
    internal async Task DetectManifestKindAsync_ManifestShorterThanItsCipherNeeds_IsDamaged(EncryptionAlgorithm algorithm)
    {
        await using var provider = TestHost.CreateProvider();
        var manifestService = provider.GetRequiredService<IManifestService>();
        var minimum = ManifestCodec.GetMinimumManifestSize(algorithm);

        using var shortManifest = new TempDir();
        using var shortest = new TempDir();
        using var identificationOnly = new TempDir();
        _ = shortManifest.WriteFile(BackupConstants.ManifestFileName, Signed(minimum - 1));
        _ = shortest.WriteFile(BackupConstants.ManifestFileName, Signed(minimum));
        _ = identificationOnly.WriteFile(BackupConstants.ManifestFileName, Signed(ManifestCodec.IdentificationSize - 1));

        var shortKind = await manifestService.DetectManifestKindAsync(shortManifest.Path, CancellationToken.None);
        var shortestKind = await manifestService.DetectManifestKindAsync(shortest.Path, CancellationToken.None);
        var identificationOnlyKind = await manifestService.DetectManifestKindAsync(
            identificationOnly.Path,
            CancellationToken.None
        );

        Assert.Multiple(
            () => Assert.Equal(ManifestKind.Damaged, shortKind),
            () => Assert.Equal(ManifestKind.Encrypted, shortestKind),
            () => Assert.Equal(ManifestKind.Damaged, identificationOnlyKind)
        );

        byte[] Signed(int length)
        {
            var content = SignedManifest(Math.Max(length, ManifestCodec.IdentificationSize));
            content[4] = (byte)algorithm;
            content[5] = (byte)KeyDerivationAlgorithm.Argon2id;
            return content[..length];
        }
    }

    [Fact]
    internal async Task DetectManifestKindAsync_ManifestCannotBeRead_ReportsDamagedInsteadOfThrowing()
    {
        var manifestService = CreateServiceWithFailingManifestRead(new UnauthorizedAccessException("injected read failure"));

        var kind = await manifestService.DetectManifestKindAsync(
            Path.Join(Path.GetTempPath(), "bzc-unreadable"),
            CancellationToken.None
        );

        Assert.Equal(ManifestKind.Damaged, kind);
    }

    [Fact]
    internal async Task DetectManifestKindAsync_ManifestReadCancelled_RethrowsCancellation()
    {
        var manifestService = CreateServiceWithFailingManifestRead(new OperationCanceledException());

        _ = await Assert.ThrowsAsync<OperationCanceledException>(
            () => manifestService.DetectManifestKindAsync(
                Path.Join(Path.GetTempPath(), "bzc-cancelled"),
                CancellationToken.None
            )
        );
    }

    [Fact]
    internal async Task SaveChunkManifestAsync_RoundTripsThroughDisk_PreservesEveryFieldAndOrdersEntriesOrdinally()
    {
        await using var provider = TestHost.CreateProvider();
        var manifestService = provider.GetRequiredService<IManifestService>();

        using var backup = new TempDir();
        using var key = TestKeys.Random(EncryptionAlgorithm.Aegis256);
        var masterSalt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(EncryptionConstants.SaltSize));
        var modified = new DateTime(2026, 5, 17, 8, 30, 15, DateTimeKind.Utc).AddTicks(1234567);

        ChunkManifestData original = new(
            new ManifestHeader(
                EncryptionAlgorithm.Aegis256,
                KeyDerivationAlgorithm.Argon2id,
                KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Argon2id),
                CompressionMode.Selective
            ),
            masterSalt,
            [
                new ChunkManifestFileEntry("z.txt", 0, [], modified),
                new ChunkManifestFileEntry(
                    "docs/notes.md",
                    9001L,
                    [
                        Ref("chunkhashone", 4096),
                        Ref("chunkhashtwo", 4905, 4096 + 64) with { Length = 1200, Compressed = true },
                    ],
                    modified.AddDays(-3),
                    ManifestFileAttributes.ReadOnly | ManifestFileAttributes.Hidden,
                    420
                ),
                new ChunkManifestFileEntry("b.txt", 7, [Ref("otherhash", 7, 9001 + 128)], modified),
                new ChunkManifestFileEntry("a.txt", 12, [Ref("afilehash", 12, 9001 + 128 + 7 + 64)], modified),
            ],
            ["empty/folder"]
        );

        var errors = await manifestService.SaveChunkManifestAsync(
            original,
            backup.Path,
            key,
            EncryptionAlgorithm.Aegis256,
            CancellationToken.None
        );

        var preamble = await manifestService.ReadChunkManifestPreambleAsync(backup.Path, CancellationToken.None);
        Assert.Multiple(
            () => Assert.Empty(errors),
            () => Assert.NotNull(preamble)
        );

        var decrypted = manifestService.DecryptChunkManifest(preamble!, key);
        Assert.NotNull(decrypted);

        string[] expectedPathOrder = ["a.txt", "b.txt", "docs/notes.md", "z.txt"];

        Assert.Multiple(
            () => Assert.Equal(EncryptionAlgorithm.Aegis256, preamble!.Algorithm),
            () => Assert.Equal(KeyDerivationAlgorithm.Argon2id, preamble!.KeyDerivation),
            () => Assert.Equal(masterSalt, Convert.ToBase64String(preamble!.MasterSalt)),
            () => Assert.Equal(EncryptionConstants.GetNonceSize(EncryptionAlgorithm.Aegis256), preamble!.Nonce.Length),
            () => Assert.Equal(original.Header, decrypted!.Header),
            () => Assert.Equal(masterSalt, decrypted!.MasterSalt),
            () => Assert.Equal(original.Directories, decrypted!.Directories),
            () => Assert.Equal(expectedPathOrder, decrypted!.Files.Select(static file => file.OriginalPath).ToArray()),
            () =>
            {
                foreach (var expected in original.Files)
                {
                    var actual = decrypted!.Files.Single(file => StringComparer.Ordinal.Equals(file.OriginalPath, expected.OriginalPath));
                    Assert.Equal(expected.TotalSize, actual.TotalSize);
                    Assert.Equal(expected.Chunks, actual.Chunks);
                    Assert.Equal(expected.LastWriteTimeUtc, actual.LastWriteTimeUtc);
                    Assert.Equal(expected.Attributes, actual.Attributes);
                    Assert.Equal(expected.UnixMode, actual.UnixMode);
                }
            }
        );
    }

    [Fact]
    internal async Task SaveChunkManifestAsync_WritesNothingTheManifestAlreadyRecordsElsewhere()
    {
        await using var provider = TestHost.CreateProvider();
        var manifestService = provider.GetRequiredService<IManifestService>();
        var encryptionStrategies = provider.GetRequiredService<IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>>();

        using var backup = new TempDir();
        using var key = TestKeys.Random(EncryptionAlgorithm.Aegis256);
        var modified = new DateTime(2026, 5, 17, 8, 30, 15, DateTimeKind.Utc);

        ChunkManifestData manifest = new(
            new ManifestHeader(
                EncryptionAlgorithm.Aegis256,
                KeyDerivationAlgorithm.Argon2id,
                KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Argon2id),
                CompressionMode.None
            ),
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(EncryptionConstants.SaltSize)),
            [
                new ChunkManifestFileEntry("empty.txt", 0, [], modified),
                new ChunkManifestFileEntry("small.txt", 12, [Ref("smallhash", 12)], modified),
                new ChunkManifestFileEntry(
                    "large.bin",
                    9001,
                    [Ref("one", 4096, 76), Ref("two", 4905, 76 + 4096 + 64)],
                    modified
                ),
            ]
        );

        var errors = await manifestService.SaveChunkManifestAsync(
            manifest,
            backup.Path,
            key,
            EncryptionAlgorithm.Aegis256,
            CancellationToken.None
        );
        Assert.Empty(errors);

        var document = await ReadDocumentAsync(encryptionStrategies, backup.Path, key);
        var files = document
            .GetProperty("Files")
            .EnumerateArray()
            .ToDictionary(static file => file.GetProperty("OriginalPath").GetString()!, StringComparer.Ordinal);
        string[] expectedDocumentMembers = ["Compression", "Files"];
        string[] expectedFileMembers = ["OriginalPath", "TotalSize", "LastWriteTimeUtc", "Chunks"];
        string[] expectedChunkMembers = ["Hash", "Size", "Pack", "Offset", "Length"];

        Assert.Multiple(
            () => Assert.Equal(expectedDocumentMembers, document.EnumerateObject().Select(static m => m.Name).ToArray()),
            () => Assert.All(
                files.Values,
                file => Assert.Equal(expectedFileMembers, file.EnumerateObject().Select(static m => m.Name).ToArray())
            ),
            () => Assert.Equal(0, files["empty.txt"].GetProperty("Chunks").GetArrayLength()),
            () => Assert.Equal(1, files["small.txt"].GetProperty("Chunks").GetArrayLength()),
            () => Assert.Equal(2, files["large.bin"].GetProperty("Chunks").GetArrayLength()),
            () => Assert.All(
                files["large.bin"].GetProperty("Chunks").EnumerateArray(),
                chunk => Assert.Equal(expectedChunkMembers, chunk.EnumerateObject().Select(static m => m.Name).ToArray())
            )
        );
    }

    [Fact]
    internal async Task SaveChunkManifestAsync_OverExistingManifest_ReplacesItAndLeavesNoTempFileBehind()
    {
        await using var provider = TestHost.CreateProvider();
        var manifestService = provider.GetRequiredService<IManifestService>();

        using var backup = new TempDir();
        using var firstKey = TestKeys.Random(EncryptionAlgorithm.Aegis256);
        using var secondKey = TestKeys.Random(EncryptionAlgorithm.Aegis256);

        _ = await manifestService.SaveChunkManifestAsync(
            NewManifest(1),
            backup.Path,
            firstKey,
            EncryptionAlgorithm.Aegis256,
            CancellationToken.None
        );

        var errors = await manifestService.SaveChunkManifestAsync(
            NewManifest(3),
            backup.Path,
            secondKey,
            EncryptionAlgorithm.Aegis256,
            CancellationToken.None
        );

        var preamble = await manifestService.ReadChunkManifestPreambleAsync(backup.Path, CancellationToken.None);
        Assert.NotNull(preamble);

        var reread = manifestService.DecryptChunkManifest(preamble!, secondKey);
        Assert.NotNull(reread);

        Assert.Multiple(
            () => Assert.Empty(errors),
            () => Assert.Single(Directory.GetFiles(backup.Path)),
            () => Assert.False(
                File.Exists(Path.Join(backup.Path, BackupConstants.ManifestFileName + ".tmp")),
                "the atomic write left its temp manifest behind for the next run to trip over"
            ),
            () => Assert.Equal(3, reread!.Files.Count)
        );
    }

    [Fact]
    internal async Task DecryptChunkManifest_KeyOrPreambleTampered_ReturnsNull()
    {
        await using var provider = TestHost.CreateProvider();
        var manifestService = provider.GetRequiredService<IManifestService>();

        using var backup = new TempDir();
        using var key = TestKeys.Random(EncryptionAlgorithm.Aegis256);

        _ = await manifestService.SaveChunkManifestAsync(
            NewManifest(2),
            backup.Path,
            key,
            EncryptionAlgorithm.Aegis256,
            CancellationToken.None
        );

        var stored = await manifestService.ReadChunkManifestPreambleAsync(backup.Path, CancellationToken.None);
        Assert.NotNull(stored);

        var preamble = stored!;
        using var wrongKey = TestKeys.Random(EncryptionAlgorithm.Aegis256);
        var alteredSalt = preamble.MasterSalt.ToArray();
        alteredSalt[0] ^= 0xFF;

        Assert.Multiple(
            () => Assert.NotNull(manifestService.DecryptChunkManifest(preamble, key)),
            () => Assert.Null(manifestService.DecryptChunkManifest(preamble, wrongKey)),
            () => Assert.Null(manifestService.DecryptChunkManifest(preamble with { Algorithm = EncryptionAlgorithm.XChaCha20Poly1305 }, key)),
            () => Assert.Null(manifestService.DecryptChunkManifest(preamble with { KeyDerivation = (KeyDerivationAlgorithm)99 }, key)),
            () => Assert.Null(manifestService.DecryptChunkManifest(preamble with { MasterSalt = alteredSalt }, key)),
            () => Assert.Null(
                manifestService.DecryptChunkManifest(preamble with { Algorithm = (EncryptionAlgorithm)99 }, key)
            )
        );
    }

    [Fact]
    internal async Task DecryptChunkManifest_Document_TakesTheAlgorithmsAndSaltFromThePreamble()
    {
        await using var provider = TestHost.CreateProvider();
        var manifestService = provider.GetRequiredService<IManifestService>();
        var encryptionStrategies = provider.GetRequiredService<IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>>();

        using var key = TestKeys.Random(EncryptionAlgorithm.Aegis256);
        var preambleSalt = RandomNumberGenerator.GetBytes(EncryptionConstants.SaltSize);
        var preamble = EncryptDocument(
            encryptionStrategies,
            key,
            preambleSalt,
            """
            {"Compression":2,"Files":[{"OriginalPath":"a.txt","TotalSize":5,"LastWriteTimeUtc":"2026-01-01T00:00:00Z","Chunks":[{"Hash":"h","Size":5,"Pack":"p","Offset":7,"Length":69},{"Hash":"c","Size":5,"Pack":"p","Offset":76,"Length":62,"Compressed":true}]}]}
            """
        );

        var manifest = manifestService.DecryptChunkManifest(preamble, key);

        Assert.NotNull(manifest);
        Assert.Multiple(
            () => Assert.Equal(
                new ManifestHeader(
                EncryptionAlgorithm.Aegis256,
                KeyDerivationAlgorithm.Argon2id,
                KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Argon2id),
                CompressionMode.Selective
            ),
                manifest.Header
            ),
            () => Assert.Equal(Convert.ToBase64String(preambleSalt), manifest.MasterSalt),
            () => Assert.Equal(
                [new ChunkManifestChunkRef("h", 5, "p", 7, 69), new ChunkManifestChunkRef("c", 5, "p", 76, 62, Compressed: true)],
                manifest.Files.Single().Chunks
            )
        );
    }

    [Theory]
    [InlineData("""{"Files":[]}""")]
    [InlineData("""{"Compression":0}""")]
    [InlineData("""{"Compression":3,"Files":[]}""")]
    [InlineData("""{"Compression":99,"Files":[]}""")]
    [InlineData("""{"Compression":0,"Files":[{"OriginalPath":"a.txt","TotalSize":5,"Chunks":[]}]}""")]
    [InlineData("""{"Compression":0,"Files":[{"OriginalPath":null,"TotalSize":5,"LastWriteTimeUtc":"2026-01-01T00:00:00Z","Chunks":[]}]}""")]
    [InlineData("""{"Compression":0,"Files":[{"OriginalPath":"a.txt","TotalSize":5,"LastWriteTimeUtc":"2026-01-01T00:00:00Z"}]}""")]
    [InlineData("""{"Compression":0,"Files":[{"OriginalPath":"a.txt","TotalSize":5,"LastWriteTimeUtc":"2026-01-01T00:00:00Z","Chunks":null}]}""")]
    [InlineData("""{"Compression":0,"Files":[{"OriginalPath":"a.txt","TotalSize":5,"LastWriteTimeUtc":"2026-01-01T00:00:00Z","Chunks":[null]}]}""")]
    [InlineData("""{"Compression":0,"Files":[{"OriginalPath":"a.txt","TotalSize":5,"LastWriteTimeUtc":"2026-01-01T00:00:00Z","Chunks":[{"Hash":"h"}]}]}""")]
    [InlineData("""{"Compression":0,"Files":[{"OriginalPath":"a.txt","TotalSize":5,"LastWriteTimeUtc":"2026-01-01T00:00:00Z","Chunks":[{"Hash":"h","Size":5,"Offset":0,"Length":69}]}]}""")]
    internal async Task DecryptChunkManifest_DocumentMissingWhatItMustRecord_ReturnsNull(string json)
    {
        await using var provider = TestHost.CreateProvider();
        var manifestService = provider.GetRequiredService<IManifestService>();
        var encryptionStrategies = provider.GetRequiredService<IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>>();

        using var key = TestKeys.Random(EncryptionAlgorithm.Aegis256);
        var preamble = EncryptDocument(
            encryptionStrategies,
            key,
            RandomNumberGenerator.GetBytes(EncryptionConstants.SaltSize),
            json
        );

        Assert.Null(manifestService.DecryptChunkManifest(preamble, key));
    }

    [Theory]
    [InlineData(0, 0x00, 0x00)]
    [InlineData(1, 0x00, 0x00)]
    [InlineData(20, 0x00, 0x00)]
    [InlineData(100, 0x7F, 0x00)]
    [InlineData(100, 0x00, 0x7F)]
    internal async Task ReadChunkManifestPreambleAsync_MalformedManifest_ReturnsNull(int length, int algorithmByte, int keyDerivationByte)
    {
        await using var provider = TestHost.CreateProvider();
        var manifestService = provider.GetRequiredService<IManifestService>();

        using var backup = new TempDir();

        var raw = new byte[length];
        if (length > 5)
        {
            raw = SignedManifest(length);
            raw[4] = (byte)algorithmByte;
            raw[5] = (byte)keyDerivationByte;
        }

        _ = backup.WriteFile(BackupConstants.ManifestFileName, raw);

        var preamble = await manifestService.ReadChunkManifestPreambleAsync(backup.Path, CancellationToken.None);

        Assert.Null(preamble);
    }

    [Theory]
    [InlineData("BZX", 1)]
    [InlineData("BZC", 0)]
    [InlineData("BZC", 2)]
    internal async Task ReadChunkManifestPreambleAsync_ManifestOfAnotherFormat_ReturnsNull(string signature, int version)
    {
        await using var provider = TestHost.CreateProvider();
        var manifestService = provider.GetRequiredService<IManifestService>();

        using var signedOtherwise = new TempDir();
        using var unsigned = new TempDir();

        var raw = PlausibleManifest((byte)EncryptionAlgorithm.Aegis256);
        Encoding.ASCII.GetBytes(signature).CopyTo(raw, 0);
        raw[3] = (byte)version;

        _ = signedOtherwise.WriteFile(BackupConstants.ManifestFileName, raw);
        _ = unsigned.WriteFile(BackupConstants.ManifestFileName, UnsignedManifest());

        var signedOtherwisePreamble = await manifestService.ReadChunkManifestPreambleAsync(signedOtherwise.Path, CancellationToken.None);
        var unsignedPreamble = await manifestService.ReadChunkManifestPreambleAsync(unsigned.Path, CancellationToken.None);

        Assert.Multiple(
            () => Assert.Null(signedOtherwisePreamble),
            () => Assert.Null(unsignedPreamble)
        );
    }

    [Fact]
    internal async Task ReadChunkManifestPreambleAsync_MissingOrHeaderOnlyManifest_NeverYieldsAReadableManifest()
    {
        await using var provider = TestHost.CreateProvider();
        var manifestService = provider.GetRequiredService<IManifestService>();

        using var missing = new TempDir();
        using var headerOnly = new TempDir();

        _ = headerOnly.WriteFile(
            BackupConstants.ManifestFileName,
            SignedManifest(PreambleHeaderLength + EncryptionConstants.GetNonceSize(EncryptionAlgorithm.Aegis256))
        );

        var missingPreamble = await manifestService.ReadChunkManifestPreambleAsync(missing.Path, CancellationToken.None);
        var headerOnlyPreamble = await manifestService.ReadChunkManifestPreambleAsync(headerOnly.Path, CancellationToken.None);
        Assert.NotNull(headerOnlyPreamble);
        using var key = TestKeys.Random(EncryptionAlgorithm.Aegis256);

        Assert.Multiple(
            () => Assert.Null(missingPreamble),
            () => Assert.Empty(headerOnlyPreamble!.EncryptedPayload),
            () => Assert.Null(manifestService.DecryptChunkManifest(headerOnlyPreamble!, key))
        );
    }

    [Theory]
    [MemberData(nameof(RejectedManifests))]
    internal async Task SaveChunkManifestAsync_ManifestParametersInvalid_ReportsWriteFailureAndWritesNothing(
        string masterSalt,
        EncryptionAlgorithm algorithm,
        KeyDerivationAlgorithm keyDerivation,
        CompressionMode compression
    )
    {
        await using var provider = TestHost.CreateProvider();
        var manifestService = provider.GetRequiredService<IManifestService>();

        using var backup = new TempDir();

        ChunkManifestData manifest = new(
            new ManifestHeader(
                EncryptionAlgorithm.Aegis256,
                keyDerivation,
                KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Argon2id),
                compression
            ),
            masterSalt,
            []
        );
        using var key = TestKeys.Random(EncryptionAlgorithm.Aegis256);

        var errors = await manifestService.SaveChunkManifestAsync(
            manifest,
            backup.Path,
            key,
            algorithm,
            CancellationToken.None
        );

        Assert.Multiple(
            () => Assert.Single(errors),
            () => Assert.Contains(errors[0].Code, RejectionCodes),
            () => Assert.Empty(errors[0].Args),
            () => Assert.Empty(Directory.GetFiles(backup.Path))
        );
    }

    [Fact]
    internal async Task SaveChunkManifestAsync_KeyDerivationParametersOutsideTheAcceptedRange_ReportsUnsupportedAlgorithmAndWritesNothing()
    {
        await using var provider = TestHost.CreateProvider();
        var manifestService = provider.GetRequiredService<IManifestService>();

        using var backup = new TempDir();

        ChunkManifestData manifest = new(
            new ManifestHeader(
                EncryptionAlgorithm.Aegis256,
                KeyDerivationAlgorithm.Argon2id,
                new KeyDerivationParameters(KeyDerivationPolicy.Argon2idMinimumMemorySize - 1, 4, 1),
                CompressionMode.None
            ),
            ValidMasterSalt,
            []
        );
        using var key = TestKeys.Random(EncryptionAlgorithm.Aegis256);

        var errors = await manifestService.SaveChunkManifestAsync(
            manifest,
            backup.Path,
            key,
            EncryptionAlgorithm.Aegis256,
            CancellationToken.None
        );

        Assert.Multiple(
            () => Assert.Equal([MessageCode.ManifestUnsupportedAlgorithm], errors.Select(static e => e.Code)),
            () => Assert.Empty(Directory.GetFiles(backup.Path))
        );
    }

    [Theory]
    [InlineData(KeyDerivationPolicy.Argon2idMinimumMemorySize - 1, 4, 1)]
    [InlineData(262144, 4, 2)]
    [InlineData(-1, 4, 1)]
    internal async Task ReadingAManifest_WhoseKeyDerivationParametersAreOutsideTheAcceptedRange_FindsItUnsupported(
        int memorySize,
        int iterations,
        int parallelism
    )
    {
        await using var provider = TestHost.CreateProvider();
        var manifestService = provider.GetRequiredService<IManifestService>();

        using var backup = new TempDir();
        var content = PlausibleManifest((byte)EncryptionAlgorithm.Aegis256);
        BinaryPrimitives.WriteInt32LittleEndian(content.AsSpan(6), memorySize);
        BinaryPrimitives.WriteInt32LittleEndian(content.AsSpan(10), iterations);
        BinaryPrimitives.WriteInt32LittleEndian(content.AsSpan(14), parallelism);
        _ = backup.WriteFile(BackupConstants.ManifestFileName, content);

        var kind = await manifestService.DetectManifestKindAsync(backup.Path, CancellationToken.None);
        var preamble = await manifestService.ReadChunkManifestPreambleAsync(backup.Path, CancellationToken.None);

        Assert.Multiple(
            () => Assert.Equal(ManifestKind.Unsupported, kind),
            () => Assert.Null(preamble)
        );
    }

    [Fact]
    internal async Task SaveChunkManifestAsync_AtomicWriteFails_KeepsExistingManifestAndLeavesNoTempFile()
    {
        await using var provider = TestHost.CreateProvider();
        var realFileOperations = provider.GetRequiredService<IFileOperationsService>();
        var encryptionStrategies = provider.GetRequiredService<IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>>();
        var manifestService = new ManifestService(realFileOperations, encryptionStrategies);

        using var backup = new TempDir();
        using var key = TestKeys.Random(EncryptionAlgorithm.Aegis256);

        _ = await manifestService.SaveChunkManifestAsync(
            NewManifest(2),
            backup.Path,
            key,
            EncryptionAlgorithm.Aegis256,
            CancellationToken.None
        );

        var manifestPath = Path.Join(backup.Path, BackupConstants.ManifestFileName);
        var originalBytes = await File.ReadAllBytesAsync(manifestPath, CancellationToken.None);

        var failingFileOperations = Substitute.For<IFileOperationsService>();
        _ = failingFileOperations
            .WriteFileAtomicallyAsync(
                Arg.Any<string>(),
                Arg.Any<Func<Stream, CancellationToken, Task>>(),
                Arg.Any<CancellationToken>()
            )
            .Returns(Task.FromException(new IOException("injected atomic write failure")));

        var failingService = new ManifestService(failingFileOperations, encryptionStrategies);

        var errors = await failingService.SaveChunkManifestAsync(
            NewManifest(5),
            backup.Path,
            key,
            EncryptionAlgorithm.Aegis256,
            CancellationToken.None
        );

        var survivingBytes = await File.ReadAllBytesAsync(manifestPath, CancellationToken.None);
        var preamble = await manifestService.ReadChunkManifestPreambleAsync(backup.Path, CancellationToken.None);
        Assert.NotNull(preamble);

        var survivor = manifestService.DecryptChunkManifest(preamble!, key);
        Assert.NotNull(survivor);

        Assert.Multiple(
            () => Assert.Single(errors),
            () => Assert.Equal(MessageCode.ManifestWriteFailedFormat, errors[0].Code),
            () => Assert.Contains<object>("injected atomic write failure", errors[0].Args),
            () =>
                Assert.Empty(
                    Directory.GetFiles(backup.Path, "*.tmp", SearchOption.TopDirectoryOnly)
                ),
            () => Assert.Equal(originalBytes, survivingBytes),
            () => Assert.Equal(2, survivor!.Files.Count)
        );
    }

    [Fact]
    internal async Task SaveChunkManifestAsync_AtomicWriteFails_DoesNotCreateManifest()
    {
        await using var provider = TestHost.CreateProvider();
        var encryptionStrategies = provider.GetRequiredService<IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>>();

        using var backup = new TempDir();

        var failingFileOperations = Substitute.For<IFileOperationsService>();
        _ = failingFileOperations
            .WriteFileAtomicallyAsync(
                Arg.Any<string>(),
                Arg.Any<Func<Stream, CancellationToken, Task>>(),
                Arg.Any<CancellationToken>()
            )
            .Returns(Task.FromException(new IOException("injected atomic write failure")));

        var failingService = new ManifestService(failingFileOperations, encryptionStrategies);
        using var key = TestKeys.Random(EncryptionAlgorithm.Aegis256);

        var errors = await failingService.SaveChunkManifestAsync(
            NewManifest(2),
            backup.Path,
            key,
            EncryptionAlgorithm.Aegis256,
            CancellationToken.None
        );

        Assert.Multiple(
            () => Assert.Single(errors),
            () => Assert.Equal(MessageCode.ManifestWriteFailedFormat, errors[0].Code),
            () => Assert.Contains<object>("injected atomic write failure", errors[0].Args),
            () => Assert.False(
                File.Exists(Path.Join(backup.Path, BackupConstants.ManifestFileName)),
                "a save whose rename never happened must not leave a manifest at the destination"
            )
        );
    }

    [Fact]
    internal async Task ReadChunkManifestPreambleAsync_CancelledDuringRead_RethrowsInsteadOfReportingNoManifest()
    {
        await using var provider = TestHost.CreateProvider();
        var manifestService = provider.GetRequiredService<IManifestService>();

        using var backup = new TempDir();
        using var key = TestKeys.Random(EncryptionAlgorithm.Aegis256);

        _ = await manifestService.SaveChunkManifestAsync(
            NewManifest(1),
            backup.Path,
            key,
            EncryptionAlgorithm.Aegis256,
            CancellationToken.None
        );

        using CancellationTokenSource cancellation = new();
        await cancellation.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => manifestService.ReadChunkManifestPreambleAsync(backup.Path, cancellation.Token)
        );

        var afterwards = await manifestService.ReadChunkManifestPreambleAsync(backup.Path, CancellationToken.None);

        Assert.NotNull(afterwards);
    }

    [Fact]
    internal async Task DetectManifestKindAsync_ManifestReadFailsMidStream_ReportsDamagedAndStillClosesTheStream()
    {
        await using var stream = new FailingReadStream();
        var fileOperations = Substitute.For<IFileOperationsService>();
        _ = fileOperations.DirectoryExists(Arg.Any<string>()).Returns(true);
        _ = fileOperations.FileExists(Arg.Any<string>()).Returns(true);
        _ = fileOperations.OpenReadStream(Arg.Any<string>(), Arg.Any<int>()).Returns(stream);

        var manifestService = new ManifestService(
            fileOperations,
            Substitute.For<IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>>()
        );

        var kind = await manifestService.DetectManifestKindAsync(
            Path.Join(Path.GetTempPath(), "bzc-midread"),
            CancellationToken.None
        );

        Assert.Multiple(
            () => Assert.Equal(ManifestKind.Damaged, kind),
            () => Assert.True(
                stream.WasDisposed,
                "a manifest read that fails part way through must still release the handle it opened"
            )
        );
    }

    /// <summary>
    /// A manifest stream that opens successfully and then fails on the first read, so the detection path
    /// has to dispose a stream it already owns while the failure unwinds.
    /// </summary>
    /// <remarks>
    /// Disposal yields before it records itself, so the awaited dispose genuinely suspends while the read
    /// failure unwinds instead of completing inline.
    /// </remarks>
    private sealed class FailingReadStream : MemoryStream
    {
        /// <summary>
        /// Gets a value indicating whether the stream was asynchronously disposed.
        /// </summary>
        public bool WasDisposed { get; private set; }

        /// <inheritdoc/>
        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default
        )
        {
            throw new IOException("injected mid-read failure");
        }

        /// <inheritdoc/>
        public override async ValueTask DisposeAsync()
        {
            await Task.Yield();

            this.WasDisposed = true;

            await base.DisposeAsync();
        }
    }
}
