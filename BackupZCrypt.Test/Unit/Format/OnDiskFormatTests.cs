using System.Text;

using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Manifest;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Test.Common;
using BackupZCrypt.Test.Tools;

using Microsoft.Extensions.DependencyInjection;

namespace BackupZCrypt.Test.Unit.Format;

/// <summary>
/// Pins the on-disk archive format against silent, irreversible change.
/// </summary>
/// <remarks>
/// <para>
/// There is no password recovery in this product: an archive that stops decrypting is permanently
/// lost data. Every other test that round-trips an archive writes it with the current build and
/// reads it back with the same build, so all of them keep passing when the format itself moves.
/// These do not.
/// </para>
/// <para>
/// Two guards are combined. The <b>fixture archives</b> under <c>TestData/OnDiskFormatArchives</c> were
/// written by an earlier build and are committed as binary; restoring them exercises the whole
/// format end to end, so a change to the manifest JSON keys, the preamble layout, the HKDF labels,
/// the pack layout, the stored chunk layout, the per-chunk compression flag, or the
/// compress-then-encrypt order breaks them. The
/// <b>golden vectors</b> pin the key schedule arithmetically, so a changed KDF parameter is caught
/// with a readable diff instead of an opaque "could not decrypt".
/// </para>
/// <para>
/// If one of these fails, the correct first assumption is that a change broke the format — not that
/// the test is stale. Regenerate the fixtures with <c>OnDiskFormatFixtureGenerator</c> only when the format
/// was changed deliberately and every existing archive is understood to be abandoned.
/// </para>
/// </remarks>
public sealed class OnDiskFormatTests
{
    /// <summary>
    /// The password every committed fixture archive was created with.
    /// </summary>
    private const string Password = "Correct-Horse-Battery-Staple-42";

    /// <summary>
    /// Gets the names of the fixture archives, exposed as a theory data source so each gets its own
    /// result.
    /// </summary>
    /// <remarks>
    /// It is public only because <see cref="MemberDataAttribute"/> can reference nothing less
    /// visible; every other member of this class is as private as the runner allows. Each case carries
    /// the fixture's name rather than the fixture so the runner can serialize it.
    /// </remarks>
    public static TheoryData<string> Fixtures =>
        [.. OnDiskFormatFixtures.All.Select(static fixture => fixture.Name)];

    [Theory]
    [MemberData(nameof(Fixtures))]
    internal async Task Restore_CommittedFixtureArchive_RebuildsTheOriginalTreeByteForByte(
        string fixtureName
    )
    {
        var fixture = FixtureNamed(fixtureName);

        var archive = RequireFixture(fixture);

        await using var provider = TestHost.CreateProvider();
        using var restored = new TempDir();

        var result = await provider
            .GetRequiredService<IBackupOperations>()
            .RestoreAsync(
                new RestoreBackupRequest(archive, restored.Path, Password, ProceedOnWarnings: true),
                new RecordingProgress<BackupStatus>(),
                CancellationToken.None
            );

        Assert.True(
            result.IsSuccess && result.Value.Completion!.IsSuccess,
            $"The committed '{fixture.Name}' archive no longer restores. The on-disk format changed; "
                + "every archive a user already wrote is unreadable by this build."
        );

        var restoredContents = new List<(string RelativePath, string Expected, string? Actual)>();

        foreach (var (relativePath, expected) in OnDiskFormatFixtures.SourceTree)
        {
            var restoredFile = Path.Join(
                restored.Path,
                relativePath.Replace('/', Path.DirectorySeparatorChar)
            );
            var actual = File.Exists(restoredFile)
                ? await File.ReadAllTextAsync(
                    restoredFile,
                    Encoding.UTF8,
                    TestContext.Current.CancellationToken
                )
                : null;

            restoredContents.Add((relativePath, expected, actual));
        }

        Assert.Multiple(
            () =>
                Assert.All(
                    restoredContents,
                    entry =>
                    {
                        Assert.NotNull(entry.Actual);
                        Assert.Equal(entry.Expected, entry.Actual);
                    }
                ),
            () =>
                Assert.Equal(
                    OnDiskFormatFixtures.SourceTree.Length,
                    Directory.GetFiles(restored.Path, "*", SearchOption.AllDirectories).Length
                )
        );
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    internal async Task Verify_CommittedFixtureArchive_ReportsEveryChunkIntact(
        string fixtureName
    )
    {
        var fixture = FixtureNamed(fixtureName);

        var archive = RequireFixture(fixture);

        await using var provider = TestHost.CreateProvider();

        var result = await provider
            .GetRequiredService<IBackupOperations>()
            .VerifyAsync(
                new VerifyBackupRequest(archive, Password),
                new RecordingProgress<BackupStatus>(),
                CancellationToken.None
            );

        Assert.True(
            result.IsSuccess && result.Value.Completion!.IsSuccess,
            $"Verification of the committed '{fixture.Name}' archive failed."
        );
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    internal void ManifestPreamble_OfCommittedFixture_KeepsTheSigned30BytePlaintextLayout(
        string fixtureName
    )
    {
        var fixture = FixtureNamed(fixtureName);

        var manifest = Path.Join(RequireFixture(fixture), "manifest.bzc");
        var raw = File.ReadAllBytes(manifest);

        Assert.Multiple(
            () =>
                Assert.True(
                    raw.Length > ManifestCodec.GetMinimumManifestSize(fixture.Encryption),
                    "The manifest is too short to hold a preamble, a nonce, a payload, and a tag."
                ),
            () => Assert.Equal("BZC"u8.ToArray(), raw[..3]),
            () => Assert.Equal(1, raw[3]),
            () => Assert.Equal((byte)fixture.Encryption, raw[4]),
            () => Assert.Equal((byte)fixture.KeyDerivation, raw[5]),
            () => Assert.Equal(Convert.FromHexString(PinnedCostBytesHex(fixture.KeyDerivation)), raw[6..14]),
            () => Assert.Equal(1, ManifestCodec.FormatVersion),
            () => Assert.Equal(14, ManifestCodec.IdentificationSize),
            () => Assert.Equal(30, ManifestCodec.PreambleHeaderSize)
        );
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    internal async Task Manifest_OfCommittedFixture_RecordsItsCompressionModeAndWhichChunksAreCompressed(
        string fixtureName
    )
    {
        var fixture = FixtureNamed(fixtureName);
        var archive = RequireFixture(fixture);

        await using var provider = TestHost.CreateProvider();
        var manifestService = provider.GetRequiredService<IManifestService>();
        var preamble = await manifestService.ReadChunkManifestPreambleAsync(
            archive,
            TestContext.Current.CancellationToken
        );
        Assert.NotNull(preamble);

        using var keys = ArchiveKeys.Derive(
            Password,
            preamble.MasterSalt,
            provider
                .GetRequiredService<IStrategyRegistry<KeyDerivationAlgorithm, IKeyDerivationAlgorithmStrategy>>()
                .Resolve(preamble.KeyDerivation),
            preamble.KeyDerivationParameters,
            provider
                .GetRequiredService<IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>>()
                .Resolve(preamble.Algorithm),
            provider.GetRequiredService<IChunkHashStrategy>()
        );
        var manifest = manifestService.DecryptChunkManifest(preamble, keys.ManifestEncryptionKey);
        Assert.NotNull(manifest);

        string[] expectedCompressed = fixture.Compression switch
        {
            CompressionMode.Full => [.. OnDiskFormatFixtures.SourceTree.Select(static file => file.RelativePath)],
            CompressionMode.Automatic =>
                [.. OnDiskFormatFixtures.SourceTree
                    .Select(static file => file.RelativePath)
                    .Where(static path => path != "photo.jpg")],
            _ => [],
        };

        Assert.Multiple(
            () => Assert.Equal(fixture.Compression, manifest.Header.Compression),
            () => Assert.Equal(
                expectedCompressed.Order(StringComparer.Ordinal),
                manifest.Files
                    .Where(static file => file.Chunks.Any(static chunk => chunk.Compressed))
                    .Select(static file => file.OriginalPath)
                    .Order(StringComparer.Ordinal)
            )
        );
    }

    [Theory]
    [InlineData(KeyDerivationAlgorithm.Argon2id, OnDiskFormatFixtures.GoldenArgon2idMasterKeyHex)]
    [InlineData(KeyDerivationAlgorithm.Scrypt, OnDiskFormatFixtures.GoldenScryptMasterKeyHex)]
    internal void DeriveKey_WithTheGoldenPasswordAndSalt_ReturnsThePinnedMasterKey(
        KeyDerivationAlgorithm algorithm,
        string expectedHex
    )
    {
        using var provider = TestHost.CreateProvider();
        var masterKey = new byte[EncryptionConstants.KeySize / 8];

        provider
            .GetRequiredService<IStrategyRegistry<KeyDerivationAlgorithm, IKeyDerivationAlgorithmStrategy>>()
            .Resolve(algorithm)
            .DeriveKey(Password, OnDiskFormatFixtures.GoldenSalt, KeyDerivationPolicy.GetDefault(algorithm), masterKey);

        Assert.Equal(expectedHex, Convert.ToHexStringLower(masterKey));
    }

    [Fact]
    internal void KeyDerivationPolicy_KeepsTheCostsNewArchivesAreWrittenWithAndTheRangeThisVersionReads()
    {
        Assert.Multiple(
            () => Assert.Equal(
                new KeyDerivationParameters(256 * 1024, 4),
                KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Argon2id)
            ),
            () => Assert.Equal(64 * 1024, KeyDerivationPolicy.Argon2idMinimumMemorySize),
            () => Assert.Equal(2 * 1024 * 1024, KeyDerivationPolicy.Argon2idMaximumMemorySize),
            () => Assert.Equal(1, KeyDerivationPolicy.Argon2idMinimumIterations),
            () => Assert.Equal(16, KeyDerivationPolicy.Argon2idMaximumIterations),
            () => Assert.Equal(1, KeyDerivationPolicy.Argon2idParallelism),
            () => Assert.Equal(
                new KeyDerivationParameters(256 * 1024, 1),
                KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Scrypt)
            ),
            () => Assert.Equal(128 * 1024, KeyDerivationPolicy.ScryptMinimumMemorySize),
            () => Assert.Equal(2 * 1024 * 1024, KeyDerivationPolicy.ScryptMaximumMemorySize),
            () => Assert.Equal(1, KeyDerivationPolicy.ScryptMinimumIterations),
            () => Assert.Equal(4, KeyDerivationPolicy.ScryptMaximumIterations),
            () => Assert.Equal(8, KeyDerivationPolicy.ScryptBlockSize),
            () => Assert.Equal(32, KeyDerivationPolicy.ScryptSaltSize)
        );
    }

    [Theory]
    [InlineData(KeyDerivationAlgorithm.Argon2id, 0)]
    [InlineData(KeyDerivationAlgorithm.Scrypt, 1)]
    internal void KeyDerivationAlgorithm_KeepsTheIdentifierEveryArchiveWasWrittenWith(
        KeyDerivationAlgorithm algorithm,
        byte identifier
    )
    {
        Assert.Multiple(
            () => Assert.Equal(identifier, (byte)algorithm),
            () => Assert.Equal(2, Enum.GetValues<KeyDerivationAlgorithm>().Length)
        );
    }

    [Theory]
    [InlineData(
        EncryptionAlgorithm.Aegis256,
        "BackupZCrypt/v1/aegis-256/chunk-encryption",
        OnDiskFormatFixtures.GoldenAegis256ChunkEncryptionKeyHex
    )]
    [InlineData(
        EncryptionAlgorithm.Aegis256,
        "BackupZCrypt/v1/aegis-256/manifest-encryption",
        "e8b5e24b04887bbf75bd0d41a87545f37f94672fc2e735a45d8b80aa2806321a"
    )]
    [InlineData(
        EncryptionAlgorithm.XChaCha20Poly1305,
        "BackupZCrypt/v1/xchacha20-poly1305/chunk-encryption",
        OnDiskFormatFixtures.GoldenXChaCha20Poly1305ChunkEncryptionKeyHex
    )]
    [InlineData(
        EncryptionAlgorithm.XChaCha20Poly1305,
        "BackupZCrypt/v1/xchacha20-poly1305/manifest-encryption",
        "9f230191f8b9fa973f609cf83772abb969afbb131a5b20c114e1c83d83fdbb82"
    )]
    internal void ExpandSubKey_FromThePinnedArgon2idMasterKey_ReturnsThePinnedSubKey(
        EncryptionAlgorithm algorithm,
        string label,
        string expectedHex
    )
    {
        Assert.Contains((algorithm, label), OnDiskFormatFixtures.SubKeyLabels);

        using var provider = TestHost.CreateProvider();
        var encryption = provider
            .GetRequiredService<IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>>()
            .Resolve(algorithm);
        using var keys = ArchiveKeys.FromMasterKey(
            Convert.FromHexString(OnDiskFormatFixtures.GoldenArgon2idMasterKeyHex),
            encryption,
            provider.GetRequiredService<IChunkHashStrategy>()
        );
        using var pinned = TestKeys.Import(algorithm, Convert.FromHexString(expectedHex));

        var subKey = label.EndsWith("/chunk-encryption", StringComparison.Ordinal)
            ? keys.ChunkEncryptionKey
            : keys.ManifestEncryptionKey;

        Assert.Equal(SealProbe(encryption, pinned), SealProbe(encryption, subKey));
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305)]
    internal void ExpandChunkHashSubKey_FromThePinnedArgon2idMasterKey_HashesTheGoldenChunkToThePinnedHash(
        EncryptionAlgorithm algorithm
    )
    {
        using var provider = TestHost.CreateProvider();
        var chunkHash = provider.GetRequiredService<IChunkHashStrategy>();
        using var keys = ArchiveKeys.FromMasterKey(
            Convert.FromHexString(OnDiskFormatFixtures.GoldenArgon2idMasterKeyHex),
            provider
                .GetRequiredService<IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>>()
                .Resolve(algorithm),
            chunkHash
        );
        using var pinned = TestKeys.ImportChunkHashKey(Convert.FromHexString(OnDiskFormatFixtures.GoldenChunkHashKeyHex));
        var expanded = new byte[EncryptionConstants.ChunkHashSize];
        var fromPinnedKey = new byte[EncryptionConstants.ChunkHashSize];

        chunkHash.ComputeHash(OnDiskFormatFixtures.GoldenChunkContent, keys.ChunkHashKey, expanded);
        chunkHash.ComputeHash(OnDiskFormatFixtures.GoldenChunkContent, pinned, fromPinnedKey);

        Assert.Multiple(
            () => Assert.Equal("BackupZCrypt/v1/blake2b-256/chunk-hash", OnDiskFormatFixtures.ChunkHashSubKeyLabel),
            () => Assert.Equal(OnDiskFormatFixtures.GoldenChunkHashHex, Convert.ToHexStringLower(expanded)),
            () => Assert.Equal(OnDiskFormatFixtures.GoldenChunkHashHex, Convert.ToHexStringLower(fromPinnedKey))
        );
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256, OnDiskFormatFixtures.GoldenAegis256StoredChunkHex)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, OnDiskFormatFixtures.GoldenXChaCha20Poly1305StoredChunkHex)]
    internal void Open_ThePinnedStoredChunk_ReturnsTheGoldenChunkContent(
        EncryptionAlgorithm algorithm,
        string storedChunkHex
    )
    {
        using var provider = TestHost.CreateProvider();
        var stored = Convert.FromHexString(storedChunkHex);
        var nonce = OnDiskFormatFixtures.GoldenChunkNonce(algorithm);
        using var key = TestKeys.Import(
            algorithm,
            Convert.FromHexString(OnDiskFormatFixtures.GoldenChunkEncryptionKeyHex(algorithm))
        );

        var content = provider
            .GetRequiredService<IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>>()
            .Resolve(algorithm)
            .OpenToArray(stored, Convert.FromHexString(OnDiskFormatFixtures.GoldenChunkHashHex), key);

        Assert.Multiple(
            () => Assert.Equal(nonce, stored[..nonce.Length]),
            () => Assert.Equal(
                OnDiskFormatFixtures.GoldenChunkContent.Length + ChunkCrypto.GetSealOverhead(algorithm),
                stored.Length
            ),
            () => Assert.Equal(OnDiskFormatFixtures.GoldenChunkContent, content)
        );
    }

    [Fact]
    internal void PackLayout_KeepsTheSizesAndNamesEveryArchiveWasWrittenWith()
    {
        Assert.Multiple(
            () => Assert.Equal(4 * 1024 * 1024, BackupConstants.MaximumChunkSize),
            () => Assert.Equal(16 * 1024 * 1024, BackupConstants.MaximumPackSize),
            () => Assert.Equal("chunks", BackupConstants.ChunksDirectoryName),
            () => Assert.True(BackupLayout.IsPackName("00112233445566778899aabbccddeeff")),
            () => Assert.Equal(16 * 1024 * 1024, LengthPadding.GetPaddedLength(BackupConstants.MaximumPackSize))
        );
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    internal void ChunksDirectory_OfCommittedFixture_HoldsOnlyPaddedPacks(string fixtureName)
    {
        var packs = Directory.GetFiles(Path.Join(RequireFixture(FixtureNamed(fixtureName)), BackupConstants.ChunksDirectoryName));

        Assert.Multiple(
            () => Assert.NotEmpty(packs),
            () => Assert.All(packs, static pack => Assert.True(BackupLayout.IsPackFileName(Path.GetFileName(pack)))),
            () => Assert.All(
                packs,
                static pack =>
                {
                    var length = (int)new FileInfo(pack).Length;
                    Assert.Equal(length, LengthPadding.GetPaddedLength(length));
                }
            )
        );
    }

    [Theory]
    [InlineData(CompressionMode.None, 0)]
    [InlineData(CompressionMode.Full, 1)]
    [InlineData(CompressionMode.Automatic, 2)]
    internal void CompressionMode_KeepsTheIdentifierEveryArchiveWasWrittenWith(
        CompressionMode mode,
        int identifier
    )
    {
        Assert.Multiple(
            () => Assert.Equal(identifier, (int)mode),
            () => Assert.Equal(3, Enum.GetValues<CompressionMode>().Length)
        );
    }

    [Fact]
    internal void EncryptionConstants_KeepTheSizesEveryArchiveWasWrittenWith()
    {
        Assert.Multiple(
            () => Assert.Equal(256, EncryptionConstants.KeySize),
            () => Assert.Equal(16, EncryptionConstants.SaltSize),
            () => Assert.Equal(32, EncryptionConstants.ChunkHashSize)
        );
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aegis256, 0, 32, 32)]
    [InlineData(EncryptionAlgorithm.XChaCha20Poly1305, 1, 24, 16)]
    internal void EncryptionAlgorithm_KeepsTheIdentifierAndSizesEveryArchiveWasWrittenWith(
        EncryptionAlgorithm algorithm,
        byte identifier,
        int nonceSize,
        int tagSize
    )
    {
        Assert.Multiple(
            () => Assert.Equal(identifier, (byte)algorithm),
            () => Assert.Equal(nonceSize, EncryptionConstants.GetNonceSize(algorithm)),
            () => Assert.Equal(tagSize, EncryptionConstants.GetTagSize(algorithm)),
            () => Assert.Equal(nonceSize + tagSize, ChunkCrypto.GetSealOverhead(algorithm)),
            () => Assert.Equal(30 + nonceSize + 8 + tagSize, ManifestCodec.GetMinimumManifestSize(algorithm))
        );
    }

    /// <summary>
    /// Gets the key derivation costs a fixture written at the default parameters of a function
    /// records, as the eight preamble bytes that hold them: the memory size in kibibytes and the
    /// iteration count, each a little-endian 32-bit integer.
    /// </summary>
    /// <param name="algorithm">The key derivation function of the fixture.</param>
    /// <returns>The eight bytes as hexadecimal.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="algorithm"/> has no pinned costs.</exception>
    private static string PinnedCostBytesHex(KeyDerivationAlgorithm algorithm) =>
        algorithm switch
        {
            KeyDerivationAlgorithm.Argon2id => "0000040004000000",
            KeyDerivationAlgorithm.Scrypt => "0000040001000000",
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm)),
        };

    /// <summary>
    /// Finds the fixture definition a theory case names.
    /// </summary>
    /// <param name="name">The fixture's directory name.</param>
    /// <returns>The fixture definition.</returns>
    private static OnDiskFormatFixture FixtureNamed(string name)
    {
        return OnDiskFormatFixtures.All.Single(fixture => fixture.Name == name);
    }

    /// <summary>
    /// Seals the golden chunk under a key with the cipher's golden nonce, so two keys whose bytes
    /// cannot be read are shown to be the same key by sealing the same bytes.
    /// </summary>
    /// <param name="encryption">The cipher the key is for.</param>
    /// <param name="key">The key to seal under.</param>
    /// <returns>The ciphertext and its tag.</returns>
    private static byte[] SealProbe(IEncryptionAlgorithmStrategy encryption, IEncryptionKey key)
    {
        return encryption.EncryptToArray(
            OnDiskFormatFixtures.GoldenChunkContent,
            key,
            OnDiskFormatFixtures.GoldenChunkNonce(encryption.Id),
            []
        );
    }

    /// <summary>
    /// Resolves a fixture's deployed directory, failing with a clear instruction when it is absent.
    /// </summary>
    /// <param name="fixture">The fixture to locate.</param>
    /// <returns>The absolute path of the deployed fixture archive.</returns>
    private static string RequireFixture(OnDiskFormatFixture fixture)
    {
        var path = Path.Join(OnDiskFormatFixtures.DeployedTestDataRoot, fixture.Name);

        Assert.True(
            Directory.Exists(path) && File.Exists(Path.Join(path, "manifest.bzc")),
            $"The '{fixture.Name}' fixture archive is missing from {path}. It is committed binary test "
                + "data; restore it from source control rather than regenerating it, or the format it "
                + "pins is lost."
        );

        return path;
    }
}
