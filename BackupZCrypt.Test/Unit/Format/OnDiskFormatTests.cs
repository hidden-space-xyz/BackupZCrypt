using System.Security.Cryptography;
using System.Text;

using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Common;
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
/// format end to end, so a change to the manifest document layout or its padding, the preamble
/// layout, the key check value, the manifest mirror, the HKDF labels, the pack layout, the stored
/// chunk layout, or the compress-then-encrypt order breaks them. The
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

        await AssertRestoresTheSourceTreeAsync(RequireFixture(fixture), fixture.Name);
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    internal async Task Restore_CommittedFixtureMirrorAlone_RebuildsTheOriginalTreeByteForByte(
        string fixtureName
    )
    {
        var fixture = FixtureNamed(fixtureName);
        var archive = RequireFixture(fixture);
        using var copy = new TempDir();

        foreach (var file in Directory.GetFiles(archive, "*", SearchOption.AllDirectories))
        {
            var target = Path.Join(copy.Path, Path.GetRelativePath(archive, file));
            _ = Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        File.Delete(Path.Join(copy.Path, BackupConstants.ManifestFileName));

        await AssertRestoresTheSourceTreeAsync(copy.Path, fixture.Name + " mirror");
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
    internal void ManifestPreamble_OfCommittedFixture_KeepsTheSigned54BytePlaintextLayout(
        string fixtureName
    )
    {
        var fixture = FixtureNamed(fixtureName);
        var archive = RequireFixture(fixture);

        var raw = File.ReadAllBytes(Path.Join(archive, BackupConstants.ManifestFileName));
        var mirror = File.ReadAllBytes(Path.Join(archive, BackupConstants.ManifestMirrorFileName));
        var nonceSize = EncryptionConstants.GetNonceSize(fixture.Encryption);

        Assert.Multiple(
            () =>
                Assert.True(
                    raw.Length > ManifestCodec.GetMinimumManifestSize(fixture.Encryption),
                    "The manifest is too short to hold a preamble, a nonce, a payload, and a tag."
                ),
            () => Assert.Equal("BZC"u8.ToArray(), raw[..3]),
            () => Assert.Equal(3, raw[3]),
            () => Assert.Equal((byte)fixture.Encryption, raw[4]),
            () => Assert.Equal((byte)fixture.KeyDerivation, raw[5]),
            () => Assert.Equal(3, ManifestCodec.FormatVersion),
            () => Assert.Equal(54, ManifestCodec.PreambleHeaderSize),
            () => Assert.Equal("manifest.bzc", BackupConstants.ManifestFileName),
            () => Assert.Equal("manifest-mirror.bzc", BackupConstants.ManifestMirrorFileName),
            () => Assert.Equal(raw[..54], mirror[..54]),
            () => Assert.Equal(raw.Length, mirror.Length),
            () => Assert.NotEqual(raw[54..(54 + nonceSize)], mirror[54..(54 + nonceSize)])
        );
    }

    [Theory]
    [InlineData(
        KeyDerivationAlgorithm.Argon2id,
        "ca793492139ffad71a517210a071dae3a5f849aecb765bafe4d578f43bcd528a"
    )]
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
            .DeriveKey(Password, OnDiskFormatFixtures.GoldenSalt, masterKey);

        Assert.Equal(expectedHex, Convert.ToHexStringLower(masterKey));
    }

    [Theory]
    [InlineData("chunk-encryption", "7b13b5ea486c0c64ea96db304cd5bbf26b7b818073fb803da494e281215b31a3")]
    [InlineData(
        "manifest-encryption",
        "8fabc80f713f55ab4e7e0ebd0f8b873462bc4b852e45f83ad62abe068b6a1af0"
    )]
    internal void ExpandSubKey_FromThePinnedArgon2idMasterKey_ReturnsThePinnedSubKey(
        string label,
        string expectedHex
    )
    {
        Assert.Contains(label, OnDiskFormatFixtures.SubKeyLabels);

        using var provider = TestHost.CreateProvider();
        var encryptionStrategies = provider.GetRequiredService<
            IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>
        >();

        Assert.All(
            Enum.GetValues<EncryptionAlgorithm>(),
            algorithm =>
            {
                var encryption = encryptionStrategies.Resolve(algorithm);
                using var keys = ArchiveKeys.FromMasterKey(
                    Convert.FromHexString("ca793492139ffad71a517210a071dae3a5f849aecb765bafe4d578f43bcd528a"),
                    encryption
                );
                using var pinned = TestKeys.Import(algorithm, Convert.FromHexString(expectedHex));

                var subKey = label switch
                {
                    "chunk-encryption" => keys.ChunkEncryptionKey,
                    "manifest-encryption" => keys.ManifestEncryptionKey,
                    _ => throw new ArgumentOutOfRangeException(nameof(label)),
                };

                Assert.Equal(SealProbe(encryption, pinned), SealProbe(encryption, subKey));
            }
        );
    }

    [Fact]
    internal void KeyCheck_FromThePinnedArgon2idMasterKey_IsThePinnedValue()
    {
        Assert.Equal("key-check", OnDiskFormatFixtures.SubKeyLabels[0]);

        using var provider = TestHost.CreateProvider();
        var encryptionStrategies = provider.GetRequiredService<
            IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>
        >();

        Assert.All(
            Enum.GetValues<EncryptionAlgorithm>(),
            algorithm =>
            {
                using var keys = ArchiveKeys.FromMasterKey(
                    Convert.FromHexString("ca793492139ffad71a517210a071dae3a5f849aecb765bafe4d578f43bcd528a"),
                    encryptionStrategies.Resolve(algorithm)
                );

                Assert.Equal(
                    "df26084a321c8d3a1f6860b8c6e1855676e3bf122eecb4af52a97c0ad546ffc8",
                    Convert.ToHexStringLower(keys.KeyCheck)
                );
            }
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
            Convert.FromHexString(OnDiskFormatFixtures.GoldenChunkEncryptionKeyHex)
        );

        var content = ChunkCrypto.Open(
            stored,
            SHA256.HashData(OnDiskFormatFixtures.GoldenChunkContent),
            key,
            provider
                .GetRequiredService<IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>>()
                .Resolve(algorithm)
        );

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
            () => Assert.Equal(16 * 1024 * 1024, PackPadding.GetPaddedLength(BackupConstants.MaximumPackSize))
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
                    Assert.Equal(length, PackPadding.GetPaddedLength(length));
                }
            )
        );
    }

    [Fact]
    internal void EncryptionConstants_KeepTheSizesEveryArchiveWasWrittenWith()
    {
        Assert.Multiple(
            () => Assert.Equal(256, EncryptionConstants.KeySize),
            () => Assert.Equal(16, EncryptionConstants.SaltSize),
            () => Assert.Equal(32, EncryptionConstants.KeyCheckSize)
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
            () => Assert.Equal(54 + nonceSize + tagSize, ManifestCodec.GetMinimumManifestSize(algorithm))
        );
    }

    /// <summary>
    /// Restores an archive and asserts that it rebuilds the fixture source tree byte for byte.
    /// </summary>
    /// <param name="archive">The archive folder to restore.</param>
    /// <param name="description">What the archive is, for the failure message.</param>
    /// <returns>A task that completes once the restored tree has been checked.</returns>
    private static async Task AssertRestoresTheSourceTreeAsync(string archive, string description)
    {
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
            $"The committed '{description}' archive no longer restores. The on-disk format changed; "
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
