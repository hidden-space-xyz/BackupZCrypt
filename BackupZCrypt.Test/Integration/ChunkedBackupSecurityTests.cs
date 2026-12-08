using System.Globalization;
using System.Security.Cryptography;

using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Manifest;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Test.Common;

using Microsoft.Extensions.DependencyInjection;

namespace BackupZCrypt.Test.Integration;

/// <summary>
/// Integration tests pinning the security invariants of the chunked backup format: a crafted manifest
/// can never steer a write outside the restore root or past the declared byte budget, the backup folder
/// shows neither content hashes nor the size of any chunk, the purpose-bound sub-keys are not
/// interchangeable, and any damage to
/// the unencrypted manifest preamble makes the backup refuse to open instead of producing wrong data.
/// </summary>
/// <remarks>
/// <para>
/// Every case is built from a real backup and, where a hostile manifest is needed, rewritten through
/// the production <see cref="IManifestService"/> so the AEAD stays valid and the engine rejects the
/// entry on its own merits rather than on a broken signature. Files of at most a few kilobytes keep
/// the suite cheap on CI: the cases that share one expensive fixture are looped inside a
/// single test rather than repeated as separate cases, because each additional case would otherwise pay
/// for another key derivation.
/// </para>
/// <para>
/// The source files are far below the chunker's 256 KiB minimum, so each one becomes exactly a single
/// chunk whose plaintext is the whole file. That is what lets a case treat a source file's SHA-256 as
/// its chunk's content hash and expect exactly one stored chunk per file.
/// </para>
/// <para>
/// The restore roots used by the path-escape cases are nested two levels below the fixture's own
/// temporary directory, so an escape that does succeed lands inside a directory the fixture deletes
/// instead of littering the real temp folder — the assertions can prove nothing was written outside the
/// restore root without leaving anything behind when they fail.
/// </para>
/// <para>
/// The tamper cases address the manifest by its on-disk layout: bytes 0 to 2 are the <c>BZC</c>
/// signature, byte 3 the format version, byte 4 the encryption algorithm, byte 5 the key derivation,
/// bytes 6 to 21 the master salt, bytes 22 to 53 the AEGIS-256 nonce, and the ciphertext follows from
/// byte 54.
/// Everything before the nonce is the unencrypted preamble that also serves as the AEAD associated
/// data, so damaging any of it must make the backup refuse to open.
/// </para>
/// </remarks>
public sealed class ChunkedBackupSecurityTests
{
    /// <summary>
    /// The password every backup in this fixture is created with; long and varied enough to clear the
    /// validator's strength warnings.
    /// </summary>
    private const string Password = "Correct-Horse-Battery-Staple-42";

    /// <summary>
    /// A second, unrelated password used to prove that key material and chunk names are password
    /// dependent, and that a wrong password opens nothing.
    /// </summary>
    private const string OtherPassword = "Wrong-Horse-Battery-Staple-99";

    [Fact]
    internal async Task RestoreAsync_ManifestEntryEscapesDestination_RejectsEntryAndWritesNothingOutsideRestoreRoot()
    {
        await using var provider = TestHost.CreateProvider();
        var operations = provider.GetRequiredService<IBackupOperations>();

        using var source = new TempDir();
        using var destination = new TempDir();
        using var restoreArea = new TempDir();

        _ = source.WriteText("a.txt", "payload that must never escape the restore root");
        await CreateBackupAsync(operations, source.Path, destination.Path, CompressionMode.None);

        var (preamble, masterKey, manifest) = await OpenManifestAsync(
            provider,
            destination.Path,
            Password
        );
        using var manifestKey = TestKeys.Import(preamble.Algorithm, ExpandSubKey(masterKey, "BackupZCrypt/v3/aegis-256/manifest-encryption"u8));
        var entry = manifest.Files[0];

        var rootsDir = Path.Join(restoreArea.Path, "roots");

        (string Name, string EntryPath, string EscapeTarget)[] craftedCases =
        [
            (
                "forward",
                "../../escaped-forward.txt",
                Path.Join(restoreArea.Path, "escaped-forward.txt")
            ),
            (
                "backslash",
                "..\\..\\escaped-backslash.txt",
                Path.Join(restoreArea.Path, "escaped-backslash.txt")
            ),
            (
                "rooted",
                Path.Join(restoreArea.Path, "escaped-rooted.txt"),
                Path.Join(restoreArea.Path, "escaped-rooted.txt")
            ),
            (
                "sibling",
                "../sibling-evil/escaped-sibling.txt",
                Path.Join(rootsDir, "sibling-evil", "escaped-sibling.txt")
            ),
        ];

        foreach (var (name, entryPath, escapeTarget) in craftedCases)
        {
            var caseRoot = Path.Join(rootsDir, name);
            var crafted = manifest with { Files = [entry with { OriginalPath = entryPath }] };
            await SaveManifestAsync(provider, destination.Path, preamble, manifestKey, crafted);

            var result = await operations.RestoreAsync(
                NewRestoreRequest(destination.Path, caseRoot),
                cancellationToken: TestContext.Current.CancellationToken
            );

            Assert.Multiple(
                () => Assert.False(
                    result.IsSuccess && result.Value.Completion!.IsSuccess,
                    $"Restore accepted the crafted manifest entry '{entryPath}' ({name})."
                ),
                () => Assert.NotEmpty(CollectCodes(result)),
                () => Assert.False(
                    File.Exists(escapeTarget),
                    $"The crafted entry '{entryPath}' ({name}) wrote to '{escapeTarget}', outside the restore root."
                ),
                () => Assert.Empty(FilesUnder(caseRoot))
            );
        }
    }

    [Fact]
    internal async Task CreateAsync_BackupFolder_ShowsNeitherTheContentHashNorTheSizeOfAnyChunk()
    {
        await using var provider = TestHost.CreateProvider();
        var operations = provider.GetRequiredService<IBackupOperations>();

        using var source = new TempDir();
        using var firstBackup = new TempDir();
        using var secondBackup = new TempDir();

        _ = source.WriteText("alpha.txt", "alpha plaintext, one chunk");
        _ = source.WriteText("beta.txt", "beta plaintext, a different chunk of another length");

        await CreateBackupAsync(operations, source.Path, firstBackup.Path, CompressionMode.None);
        await CreateBackupAsync(
            operations,
            source.Path,
            secondBackup.Path,
            CompressionMode.None,
            OtherPassword
        );

        var firstPack = Assert.Single(BackupArchive.PackFiles(firstBackup.Path));
        var secondPack = Assert.Single(BackupArchive.PackFiles(secondBackup.Path));
        var names = new[] { Path.GetFileName(firstPack), Path.GetFileName(secondPack) };
        var packLength = (int)new FileInfo(firstPack).Length;
        var storedLengths = Directory
            .GetFiles(source.Path)
            .Select(static file => (int)new FileInfo(file).Length + ChunkCrypto.GetSealOverhead(EncryptionAlgorithm.Aegis256))
            .ToArray();

        var contentHashes = Directory
            .GetFiles(source.Path)
            .Select(f => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(f))))
            .ToArray();

        Assert.Multiple(
            () => Assert.DoesNotContain(names, n => contentHashes.Any(h => n.Contains(h[..32], StringComparison.OrdinalIgnoreCase))),
            () => Assert.NotEqual(names[0], names[1]),
            () => Assert.Equal(PackPadding.GetPaddedLength(storedLengths.Sum()), packLength),
            () => Assert.DoesNotContain(packLength, storedLengths),
            () => Assert.Equal(packLength, PackPadding.GetPaddedLength(packLength))
        );
    }

    [Fact]
    internal async Task DerivedSubKeys_BoundToDifferentPurposes_AreDistinctAndNotInterchangeable()
    {
        await using var provider = TestHost.CreateProvider();
        var operations = provider.GetRequiredService<IBackupOperations>();
        var manifestService = provider.GetRequiredService<IManifestService>();

        using var source = new TempDir();
        using var destination = new TempDir();

        _ = source.WriteText("only.txt", "sub-key separation probe");
        await CreateBackupAsync(operations, source.Path, destination.Path, CompressionMode.None);

        var (preamble, masterKey, manifest) = await OpenManifestAsync(
            provider,
            destination.Path,
            Password
        );

        var chunkEncryptionKeyBytes = ExpandSubKey(masterKey, "BackupZCrypt/v3/aegis-256/chunk-encryption"u8);
        var manifestKeyBytes = ExpandSubKey(masterKey, "BackupZCrypt/v3/aegis-256/manifest-encryption"u8);
        using var chunkEncryptionKey = TestKeys.Import(preamble.Algorithm, chunkEncryptionKeyBytes);
        using var manifestKey = TestKeys.Import(preamble.Algorithm, manifestKeyBytes);
        using var masterKeyAsKey = TestKeys.Import(preamble.Algorithm, masterKey);

        var chunkRef = manifest.Files[0].Chunks[0];
        var chunkHash = Convert.FromBase64String(chunkRef.Hash);

        var pack = await File.ReadAllBytesAsync(
            BackupArchive.PackOf(destination.Path, chunkRef),
            TestContext.Current.CancellationToken
        );
        var storedChunk = pack[chunkRef.Offset..(chunkRef.Offset + chunkRef.Length)];
        var decryptedChunk = provider
            .GetRequiredService<IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>>()
            .Resolve(EncryptionAlgorithm.Aegis256)
            .DecryptChunk(
                storedChunk.AsSpan(EncryptionConstants.GetNonceSize(EncryptionAlgorithm.Aegis256)),
                chunkEncryptionKey,
                storedChunk.AsSpan(0, EncryptionConstants.GetNonceSize(EncryptionAlgorithm.Aegis256)),
                chunkHash
            );

        var distinctSubKeys = new[] { masterKey, chunkEncryptionKeyBytes, manifestKeyBytes }
            .Select(Convert.ToHexStringLower)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Multiple(
            () => Assert.Equal(0, chunkRef.Offset),
            () => Assert.Equal("sub-key separation probe"u8.ToArray(), decryptedChunk),
            () => Assert.Equal(3, distinctSubKeys.Count),
            () => Assert.NotNull(manifestService.DecryptChunkManifest(preamble, manifestKey)),
            () => Assert.Null(manifestService.DecryptChunkManifest(preamble, chunkEncryptionKey)),
            () => Assert.Null(manifestService.DecryptChunkManifest(preamble, masterKeyAsKey))
        );
    }

    [Fact]
    internal async Task RestoreAsync_ManifestPreambleOrPasswordTampered_FailsClosedAndRestoresNothing()
    {
        await using var provider = TestHost.CreateProvider();
        var operations = provider.GetRequiredService<IBackupOperations>();

        using var source = new TempDir();
        using var destination = new TempDir();
        using var restoreArea = new TempDir();

        _ = source.WriteText("a.txt", "preamble tamper probe alpha");
        _ = source.WriteText("b.txt", "preamble tamper probe beta");
        await CreateBackupAsync(operations, source.Path, destination.Path, CompressionMode.None);

        var manifestPath = Path.Join(destination.Path, BackupConstants.ManifestFileName);
        var pristine = await File.ReadAllBytesAsync(manifestPath, TestContext.Current.CancellationToken);
        var ciphertextOffset = ManifestCodec.PreambleHeaderSize + EncryptionConstants.GetNonceSize(EncryptionAlgorithm.Aegis256) + 4;

        Assert.Multiple(
            () => Assert.True(pristine.Length > ciphertextOffset, "The manifest is too short to tamper with."),
            () => Assert.Equal("BZC"u8.ToArray(), pristine[..3]),
            () => Assert.Equal(ManifestCodec.FormatVersion, pristine[3]),
            () => Assert.Equal((byte)EncryptionAlgorithm.Aegis256, pristine[4]),
            () => Assert.Equal((byte)KeyDerivationAlgorithm.Argon2id, pristine[5])
        );

        (string Name, int Offset, byte Value, string CasePassword, MessageCode Expected)[] tamperCases =
        [
            ("signature overwritten", 0, (byte)'X', Password, MessageCode.ManifestUnsupported),
            (
                "format version set to another version",
                3,
                (byte)(ManifestCodec.FormatVersion + 1),
                Password,
                MessageCode.ManifestUnsupported
            ),
            (
                "algorithm byte downgraded to another cipher",
                4,
                (byte)EncryptionAlgorithm.XChaCha20Poly1305,
                Password,
                MessageCode.InvalidPassword
            ),
            (
                "key derivation byte set to an undefined value",
                5,
                0x7F,
                Password,
                MessageCode.ManifestUnsupported
            ),
            (
                "key derivation memory cost raised within the accepted range",
                8,
                (byte)(pristine[8] + 1),
                Password,
                MessageCode.InvalidPassword
            ),
            ("key derivation lane count set to two", 14, 2, Password, MessageCode.ManifestUnsupported),
            ("master salt bit-flipped", 21, (byte)(pristine[21] ^ 0xFF), Password, MessageCode.InvalidPassword),
            ("manifest nonce bit-flipped", 40, (byte)(pristine[40] ^ 0xFF), Password, MessageCode.InvalidPassword),
            (
                "ciphertext bit-flipped",
                ciphertextOffset,
                (byte)(pristine[ciphertextOffset] ^ 0xFF),
                Password,
                MessageCode.InvalidPassword
            ),
            ("manifest intact but the password is wrong", -1, 0, OtherPassword, MessageCode.InvalidPassword),
        ];

        var caseIndex = 0;

        foreach (var (name, offset, value, casePassword, expected) in tamperCases)
        {
            var tampered = pristine.ToArray();
            if (offset >= 0)
            {
                tampered[offset] = value;
            }

            await File.WriteAllBytesAsync(manifestPath, tampered, TestContext.Current.CancellationToken);

            var caseRoot = Path.Join(
                restoreArea.Path,
                "case" + caseIndex.ToString(CultureInfo.InvariantCulture)
            );
            caseIndex++;

            var result = await operations.RestoreAsync(
                NewRestoreRequest(destination.Path, caseRoot, casePassword),
                cancellationToken: TestContext.Current.CancellationToken
            );

            Assert.Multiple(
                () => Assert.False(
                    result.IsSuccess && result.Value.Completion!.IsSuccess,
                    $"Restore succeeded even though the {name}."
                ),
                () => Assert.Contains(expected, CollectCodes(result)),
                () => Assert.Empty(FilesUnder(caseRoot))
            );
        }
    }

    [Fact]
    internal async Task RestoreAsync_MalformedManifestMetadata_IsRejectedBeforeAnyFileIsWritten()
    {
        await using var provider = TestHost.CreateProvider();
        var operations = provider.GetRequiredService<IBackupOperations>();

        using var source = new TempDir();
        using var destination = new TempDir();
        using var restoreArea = new TempDir();

        _ = source.WriteText(
            Path.Join("nested", "only.txt"),
            "metadata validation probe stored in one chunk"
        );
        await CreateBackupAsync(operations, source.Path, destination.Path, CompressionMode.None);

        var (preamble, masterKey, manifest) = await OpenManifestAsync(
            provider,
            destination.Path,
            Password
        );
        using var manifestKey = TestKeys.Import(preamble.Algorithm, ExpandSubKey(masterKey, "BackupZCrypt/v3/aegis-256/manifest-encryption"u8));
        var entry = Assert.Single(manifest.Files);
        var chunk = Assert.Single(entry.Chunks);

        (string Name, ChunkManifestData Manifest)[] craftedCases =
        [
            (
                "duplicate canonical path",
                manifest with
                {
                    Files =
                    [
                        entry,
                        entry with { OriginalPath = entry.OriginalPath.Replace('/', '\\') },
                    ],
                }
            ),
            (
                "Unicode normalization collision",
                manifest with
                {
                    Files =
                    [
                        entry with { OriginalPath = "caf\u00E9.txt" },
                        entry with { OriginalPath = "cafe\u0301.txt" },
                    ],
                }
            ),
            (
                "negative file size",
                manifest with { Files = [entry with { TotalSize = -1 }] }
            ),
            (
                "invalid chunk hash length",
                manifest with
                {
                    Files =
                    [
                        entry with
                        {
                            Chunks =
                            [
                                chunk with
                                {
                                    Hash = Convert.ToBase64String(new byte[SHA256.HashSizeInBytes - 1]),
                                },
                            ],
                        },
                    ],
                }
            ),
            (
                "pack name that steers outside the chunks directory",
                manifest with
                {
                    Files =
                    [
                        entry with { Chunks = [chunk with { Pack = "../../" + chunk.Pack[6..] }] },
                    ],
                }
            ),
            (
                "chunk past the end of the largest pack",
                manifest with
                {
                    Files =
                    [
                        entry with { Chunks = [chunk with { Offset = BackupConstants.MaximumPackSize - 1 }] },
                    ],
                }
            ),
            (
                "negative chunk offset",
                manifest with
                {
                    Files =
                    [
                        entry with { Chunks = [chunk with { Offset = -1 }] },
                    ],
                }
            ),
            (
                "zero-sized chunk",
                manifest with
                {
                    Files =
                    [
                        entry with { Chunks = [chunk with { Size = 0 }] },
                    ],
                }
            ),
            (
                "oversized chunk",
                manifest with
                {
                    Files =
                    [
                        entry with
                        {
                            Chunks =
                            [
                                chunk with { Size = BackupConstants.MaximumChunkSize + 1 },
                            ],
                        },
                    ],
                }
            ),
            (
                "chunk sizes do not add up",
                manifest with { Files = [entry with { TotalSize = entry.TotalSize + 1 }] }
            ),
            (
                "invalid chunk hash",
                manifest with
                {
                    Files =
                    [
                        entry with { Chunks = [chunk with { Hash = "not-base64" }] },
                    ],
                }
            ),
        ];

        for (var index = 0; index < craftedCases.Length; index++)
        {
            var (name, crafted) = craftedCases[index];
            await SaveManifestAsync(provider, destination.Path, preamble, manifestKey, crafted);

            var caseRoot = Path.Join(
                restoreArea.Path,
                index.ToString(CultureInfo.InvariantCulture)
            );
            var result = await operations.RestoreAsync(
                NewRestoreRequest(destination.Path, caseRoot),
                cancellationToken: TestContext.Current.CancellationToken
            );

            Assert.Multiple(
                () => Assert.False(
                    result.IsSuccess && result.Value.Completion!.IsSuccess,
                    $"Restore accepted malformed manifest metadata: {name}."
                ),
                () => Assert.NotEmpty(CollectCodes(result)),
                () => Assert.Empty(FilesUnder(caseRoot))
            );
        }
    }

    [Fact]
    internal async Task RestoreAsync_ManifestUnderDeclaresFileSize_IsRejectedBeforeWriting()
    {
        await using var provider = TestHost.CreateProvider();
        var operations = provider.GetRequiredService<IBackupOperations>();

        using var source = new TempDir();
        using var destination = new TempDir();
        using var restored = new TempDir();

        _ = source.WriteText("bomb.txt", new string('z', 5000));
        await CreateBackupAsync(operations, source.Path, destination.Path, CompressionMode.Full);

        var (preamble, masterKey, manifest) = await OpenManifestAsync(
            provider,
            destination.Path,
            Password
        );
        using var manifestKey = TestKeys.Import(preamble.Algorithm, ExpandSubKey(masterKey, "BackupZCrypt/v3/aegis-256/manifest-encryption"u8));
        var entry = manifest.Files[0];

        Assert.Equal(5000L, entry.TotalSize);

        var understated = manifest with { Files = [entry with { TotalSize = 1L }] };
        await SaveManifestAsync(provider, destination.Path, preamble, manifestKey, understated);

        var result = await operations.RestoreAsync(
            NewRestoreRequest(destination.Path, restored.Path),
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.Multiple(
            () => Assert.False(
                result.IsSuccess && result.Value.Completion!.IsSuccess,
                "Restore accepted a chunk that decompresses past the size the manifest declares."
            ),
            () => Assert.Contains(MessageCode.UnexpectedErrorFormat, CollectCodes(result)),
            () => Assert.Empty(FilesUnder(restored.Path))
        );
    }

    /// <summary>
    /// Builds an AEGIS-256 plus Argon2id create request that proceeds past advisory warnings, matching the
    /// cheapest key derivation the app offers so the suite stays affordable on CI.
    /// </summary>
    /// <param name="sourcePath">The tree to back up.</param>
    /// <param name="destinationPath">The directory the backup is written to.</param>
    /// <param name="compression">The compression mode applied to chunks before encryption.</param>
    /// <param name="password">The password to derive keys from; defaults to the fixture password.</param>
    /// <returns>The assembled request.</returns>
    private static CreateBackupRequest NewCreateRequest(
        string sourcePath,
        string destinationPath,
        CompressionMode compression,
        string password = Password
    )
    {
        return new CreateBackupRequest(
            sourcePath,
            destinationPath,
            password,
            password,
            EncryptionAlgorithm.Aegis256,
            KeyDerivationAlgorithm.Argon2id,
            compression,
            ProceedOnWarnings: true
        );
    }

    /// <summary>
    /// Builds a restore request that proceeds past advisory warnings; the cipher, key derivation, and
    /// compression mode are read from the archive itself rather than carried by the request.
    /// </summary>
    /// <param name="backupPath">The backup directory to read from.</param>
    /// <param name="destinationPath">The directory the restored files are written to.</param>
    /// <param name="password">The password to derive keys from; defaults to the fixture password.</param>
    /// <returns>The assembled request.</returns>
    private static RestoreBackupRequest NewRestoreRequest(
        string backupPath,
        string destinationPath,
        string password = Password
    )
    {
        return new RestoreBackupRequest(backupPath, destinationPath, password, ProceedOnWarnings: true);
    }

    /// <summary>
    /// Creates a backup through the real backup operations and fails the test if it did not succeed, so a
    /// broken fixture never masquerades as a security finding.
    /// </summary>
    /// <param name="operations">The backup operations to run it with.</param>
    /// <param name="sourcePath">The directory to back up.</param>
    /// <param name="destinationPath">The directory the backup is written to.</param>
    /// <param name="compression">The compression mode applied to chunks before encryption.</param>
    /// <param name="password">The password to derive keys from; defaults to the fixture password.</param>
    /// <returns>A task that completes once the backup exists.</returns>
    private static async Task CreateBackupAsync(
        IBackupOperations operations,
        string sourcePath,
        string destinationPath,
        CompressionMode compression,
        string password = Password
    )
    {
        var result = await operations.CreateAsync(
            NewCreateRequest(sourcePath, destinationPath, compression, password)
        );

        Assert.True(
            result.IsSuccess && result.Value.Completion!.IsSuccess,
            "The fixture could not create the backup under test."
        );
    }

    /// <summary>
    /// Opens a real backup's manifest the way the engine does: it reads the unencrypted preamble,
    /// re-derives the master key from the password and the recorded salt, and decrypts the document
    /// with the manifest sub-key.
    /// </summary>
    /// <remarks>
    /// Returning the master key lets a caller expand any of the purpose-bound sub-keys without
    /// paying for a second key derivation, which dominates the cost of these tests.
    /// </remarks>
    /// <param name="provider">The provider holding the real manifest service and key derivation strategies.</param>
    /// <param name="backupRoot">The backup root directory holding the manifest.</param>
    /// <param name="password">The password the backup was created with.</param>
    /// <returns>The parsed preamble, the derived master key, and the decrypted manifest.</returns>
    /// <exception cref="InvalidOperationException">The manifest is missing, malformed, or does not decrypt.</exception>
    private static async Task<(
        ManifestPreamble Preamble,
        byte[] MasterKey,
        ChunkManifestData Manifest
    )> OpenManifestAsync(IServiceProvider provider, string backupRoot, string password)
    {
        var manifestService = provider.GetRequiredService<IManifestService>();

        var preamble =
            await manifestService.ReadChunkManifestPreambleAsync(backupRoot, CancellationToken.None)
            ?? throw new InvalidOperationException("The backup under test has no readable manifest preamble.");

        var masterKey = new byte[EncryptionConstants.KeySize / 8];
        provider
            .GetRequiredService<IStrategyRegistry<KeyDerivationAlgorithm, IKeyDerivationAlgorithmStrategy>>()
            .Resolve(preamble.KeyDerivation)
            .DeriveKey(password, preamble.MasterSalt, preamble.KeyDerivationParameters, masterKey);

        using var manifestKey = TestKeys.Import(preamble.Algorithm, ExpandSubKey(masterKey, "BackupZCrypt/v3/aegis-256/manifest-encryption"u8));
        var manifest =
            manifestService.DecryptChunkManifest(preamble, manifestKey)
            ?? throw new InvalidOperationException("The manifest under test did not decrypt with the derived key.");

        return (preamble, masterKey, manifest);
    }

    /// <summary>
    /// Re-encrypts and writes a mutated manifest through the production manifest service, so the crafted
    /// document carries a valid authentication tag and the engine must reject it on its contents alone.
    /// </summary>
    /// <param name="provider">The provider holding the real manifest service.</param>
    /// <param name="backupRoot">The backup root directory the manifest is written into.</param>
    /// <param name="preamble">The preamble the backup was written with, supplying the algorithm.</param>
    /// <param name="manifestKey">The manifest encryption sub-key.</param>
    /// <param name="manifest">The mutated manifest to persist.</param>
    /// <returns>A task that completes once the manifest has been rewritten.</returns>
    private static async Task SaveManifestAsync(
        IServiceProvider provider,
        string backupRoot,
        ManifestPreamble preamble,
        IEncryptionKey manifestKey,
        ChunkManifestData manifest
    )
    {
        var errors = await provider
            .GetRequiredService<IManifestService>()
            .SaveChunkManifestAsync(
                manifest,
                backupRoot,
                manifestKey,
                preamble.Algorithm,
                CancellationToken.None
            );

        Assert.Empty(errors);
    }

    /// <summary>
    /// Expands one purpose-bound sub-key from the master key exactly as the backup engine does, with
    /// HKDF-Expand over SHA-256 and the label that names the sub-key's cipher and purpose.
    /// </summary>
    /// <remarks>
    /// A case that reasons about sub-key separation must first anchor at least one of these keys against
    /// a value the backup really produced — a stored chunk that decrypts under a key re-derived from
    /// the password alone — because a sub-key that had drifted from the engine's own derivation would
    /// let every separation assertion pass vacuously.
    /// </remarks>
    /// <param name="masterKey">The master key derived from the password and the backup's salt.</param>
    /// <param name="context">The label identifying the sub-key's purpose.</param>
    /// <returns>The derived sub-key.</returns>
    private static byte[] ExpandSubKey(byte[] masterKey, ReadOnlySpan<byte> context)
    {
        var subKey = new byte[EncryptionConstants.KeySize / 8];
        HKDF.Expand(HashAlgorithmName.SHA256, masterKey, subKey, context);
        return subKey;
    }


    /// <summary>
    /// Lists every file under a directory, treating a directory that was never created as empty.
    /// </summary>
    /// <param name="root">The directory to enumerate.</param>
    /// <returns>The absolute paths found beneath <paramref name="root"/>.</returns>
    private static string[] FilesUnder(string root)
    {
        return Directory.Exists(root)
            ? Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            : [];
    }

    /// <summary>
    /// Gathers the operation's own error codes together with the per-file codes of the completed engine
    /// result, which is only read when the outer result succeeded and carries a completion, because
    /// <see cref="BackupZCrypt.Application.Common.Result{T}.Value"/> throws on a failure and
    /// <see cref="BackupOutcome.Completion"/> is <see langword="null"/> while warnings await confirmation.
    /// </summary>
    /// <param name="result">The operation outcome to inspect.</param>
    /// <returns>The distinct message codes reported at either level.</returns>
    private static HashSet<MessageCode> CollectCodes(Result<BackupOutcome> result)
    {
        var codes = result.Errors.Select(static e => e.Code).ToHashSet();

        if (result.IsSuccess && result.Value.Completion is { } completion)
        {
            foreach (var error in completion.Errors)
            {
                _ = codes.Add(error.Code);
            }
        }

        return codes;
    }
}
