using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Manifest;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.UnitTests.Application.Support;
using BackupZCrypt.UnitTests.Domain.Support;

namespace BackupZCrypt.UnitTests.Application.Manifest;

/// <summary>
/// Tests for <see cref="ManifestService"/>.
/// </summary>
public sealed class ManifestServiceTests : IDisposable
{
    private static readonly string Root = TestPaths.Combine("backup");

    private static readonly string ManifestPath = Path.Join(Root, BackupConstants.ManifestFileName);

    private static readonly byte[] Salt = new byte[EncryptionConstants.SaltSize];

    private readonly InMemoryFileSystem fileSystem = new();

    private readonly TestCipher cipher = new(EncryptionAlgorithm.XChaCha20Poly1305);

    private readonly ManifestService service;

    /// <summary>
    /// Initializes a new instance of the <see cref="ManifestServiceTests"/> class with an empty backup folder.
    /// </summary>
    public ManifestServiceTests()
    {
        _ = this.fileSystem.AddDirectory(Root);
        this.service = new ManifestService(
            this.fileSystem,
            new StrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>([TestCrypto.Encryption(EncryptionAlgorithm.XChaCha20Poly1305)]),
            TestCrypto.Compression
        );
    }

    /// <summary>
    /// Wipes the keys the test encrypted its manifests with.
    /// </summary>
    public void Dispose()
    {
        this.cipher.Dispose();
    }

    [Fact]
    internal async Task ASavedManifestReadsAndDecryptsBackToTheSameContent()
    {
        var manifest = Manifest();

        var errors = await this.SaveAsync(manifest);
        var preamble = await this.service.ReadChunkManifestPreambleAsync(Root, TestContext.Current.CancellationToken);
        var decrypted = this.service.DecryptChunkManifest(preamble!, this.cipher.Keys.ManifestEncryptionKey);

        Assert.Empty(errors);
        Assert.Equal(EncryptionAlgorithm.XChaCha20Poly1305, preamble!.Algorithm);
        Assert.Equal(KeyDerivationAlgorithm.Scrypt, preamble.KeyDerivation);
        Assert.Equal(manifest.Header, decrypted!.Header);
        Assert.Equal(Salt, decrypted.MasterSalt);
        Assert.Equal(ManifestText.Describe(manifest.Files), ManifestText.Describe(decrypted.Files));
        Assert.Equal(manifest.Directories, decrypted.Directories);
        Assert.Equal(ManifestKind.Encrypted, await this.service.DetectManifestKindAsync(Root, TestContext.Current.CancellationToken));
    }

    [Fact]
    internal async Task AManifestOpenedWithAnotherKeyYieldsNothing()
    {
        _ = await this.SaveAsync(Manifest());
        using var other = new TestCipher(seed: 9);
        var preamble = await this.service.ReadChunkManifestPreambleAsync(Root, TestContext.Current.CancellationToken);

        Assert.Null(this.service.DecryptChunkManifest(preamble!, other.Keys.ManifestEncryptionKey));
    }

    [Fact]
    internal void AManifestNamingACipherThisBuildLacksYieldsNothing()
    {
        var preamble = new ManifestPreamble(
            EncryptionAlgorithm.Aegis256,
            KeyDerivationAlgorithm.Argon2id,
            KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Argon2id),
            Salt,
            new byte[32],
            new byte[64]
        );

        Assert.Null(this.service.DecryptChunkManifest(preamble, this.cipher.Keys.ManifestEncryptionKey));
    }

    [Theory]
    [InlineData("encryption")]
    [InlineData("parameters")]
    [InlineData("compression")]
    internal async Task AManifestWithAnAlgorithmTheFormatCannotRecordIsNotWritten(string invalid)
    {
        var header = Manifest().Header;
        var manifest = Manifest() with
        {
            Header = invalid switch
            {
                "encryption" => header with { EncryptionAlgorithm = (EncryptionAlgorithm)9 },
                "parameters" => header with { KeyDerivationParameters = new KeyDerivationParameters(1, 1) },
                _ => header with { Compression = (CompressionMode)9 },
            },
        };

        var errors = await this.SaveAsync(manifest);

        MessageAssert.Codes([MessageCode.ManifestWriteFailedFormat], errors);
        Assert.False(this.fileSystem.FileExists(ManifestPath));
    }

    [Fact]
    internal async Task AManifestThatCannotBeWrittenIsReportedWithTheReason()
    {
        this.fileSystem.Fault = (operation, _) => operation is FileOperation.Write ? new IOException("media is write protected") : null;

        var errors = await this.SaveAsync(Manifest());

        MessageAssert.Equal([MessageAssert.Message(MessageCode.ManifestWriteFailedFormat, "media is write protected")], errors);
    }

    [Fact]
    internal async Task AManifestForACipherThisBuildLacksIsReportedAsAFailedWrite()
    {
        var manifest = Manifest() with { Header = Manifest().Header with { EncryptionAlgorithm = EncryptionAlgorithm.Aegis256 } };

        var errors = await this.SaveAsync(manifest);

        MessageAssert.Codes([MessageCode.ManifestWriteFailedFormat], errors);
        Assert.False(this.fileSystem.FileExists(ManifestPath));
    }

    [Fact]
    internal async Task CancellingASaveCancelsIt()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => this.service.SaveChunkManifestAsync(Manifest(), Root, this.cipher.Keys.ManifestEncryptionKey, cancellation.Token)
        );
        Assert.False(this.fileSystem.FileExists(ManifestPath));
    }

    [Fact]
    internal async Task AFolderWithoutAManifestHasNoPreamble()
    {
        Assert.Null(await this.service.ReadChunkManifestPreambleAsync(Root, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("truncated")]
    [InlineData("foreign")]
    internal async Task AManifestThatCannotBeParsedHasNoPreamble(string problem)
    {
        _ = await this.SaveAsync(Manifest());
        var bytes = this.fileSystem.ReadFile(ManifestPath);

        switch (problem)
        {
            case "truncated":
                this.fileSystem.WriteFile(ManifestPath, bytes[..10]);
                break;
            default:
                bytes[0] = (byte)'X';
                this.fileSystem.WriteFile(ManifestPath, bytes);
                break;
        }

        Assert.Null(await this.service.ReadChunkManifestPreambleAsync(Root, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    internal async Task AManifestThatCannotBeReadIsNotTakenForAMalformedOne(Type failure)
    {
        _ = await this.SaveAsync(Manifest());
        this.fileSystem.Fault = (operation, _) =>
            operation is FileOperation.ReadAll ? (Exception)Activator.CreateInstance(failure)! : null;

        _ = await Assert.ThrowsAsync(
            failure,
            () => this.service.ReadChunkManifestPreambleAsync(Root, TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    internal async Task CancellingTheReadCancelsIt()
    {
        _ = await this.SaveAsync(Manifest());
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        _ = await Assert.ThrowsAsync<OperationCanceledException>(
            () => this.service.ReadChunkManifestPreambleAsync(Root, cancellation.Token)
        );
    }

    [Theory]
    [InlineData("missing", ManifestKind.Missing)]
    [InlineData("tiny", ManifestKind.Damaged)]
    [InlineData("foreign", ManifestKind.Unsupported)]
    [InlineData("header-only", ManifestKind.Damaged)]
    [InlineData("whole", ManifestKind.Encrypted)]
    [InlineData("denied", ManifestKind.Unreadable)]
    [InlineData("in use", ManifestKind.Unreadable)]
    [InlineData("cut short", ManifestKind.Damaged)]
    internal async Task AFolderIsClassifiedByWhatItsManifestHolds(string content, ManifestKind expected)
    {
        if (content is not "missing")
        {
            _ = await this.SaveAsync(Manifest());
        }

        var bytes = content is "missing" ? [] : this.fileSystem.ReadFile(ManifestPath);

        switch (content)
        {
            case "tiny":
                this.fileSystem.WriteFile(ManifestPath, bytes[..(ManifestCodec.IdentificationSize - 1)]);
                break;
            case "foreign":
                bytes[1] = (byte)'Y';
                this.fileSystem.WriteFile(ManifestPath, bytes);
                break;
            case "header-only":
                this.fileSystem.WriteFile(ManifestPath, bytes[..ManifestCodec.IdentificationSize]);
                break;
            case "denied":
                this.fileSystem.Fault = (operation, _) => operation is FileOperation.OpenRead ? new UnauthorizedAccessException() : null;
                break;
            case "in use":
                this.fileSystem.Fault = (operation, _) =>
                    operation is FileOperation.OpenRead ? new IOException("in use", unchecked((int)0x80070020)) : null;
                break;
            case "cut short":
                this.fileSystem.Fault = (operation, _) => operation is FileOperation.OpenRead ? new EndOfStreamException() : null;
                break;
        }

        Assert.Equal(expected, await this.service.InspectManifestAsync(Root, TestContext.Current.CancellationToken));
        Assert.Equal(expected, await this.service.DetectManifestKindAsync(Root, TestContext.Current.CancellationToken));
    }

    [Fact]
    internal async Task APathThatIsNoFolderIsClassifiedWithoutLookingForAManifest()
    {
        var file = this.fileSystem.AddFile(TestPaths.Combine("file.bin"), [1]);

        Assert.Equal(ManifestKind.NotADirectory, await this.service.DetectManifestKindAsync(file, TestContext.Current.CancellationToken));
        Assert.Equal(ManifestKind.PathNotFound, await this.service.DetectManifestKindAsync(TestPaths.Combine("nowhere"), TestContext.Current.CancellationToken));

        this.fileSystem.Fault = (operation, _) => operation is FileOperation.Probe ? new UnauthorizedAccessException() : null;

        Assert.Equal(ManifestKind.PathNotFound, await this.service.DetectManifestKindAsync(Root, TestContext.Current.CancellationToken));
    }

    [Fact]
    internal async Task CancellingTheInspectionCancelsIt()
    {
        _ = await this.SaveAsync(Manifest());
        this.fileSystem.Fault = (operation, _) => operation is FileOperation.OpenRead ? new OperationCanceledException() : null;

        _ = await Assert.ThrowsAsync<OperationCanceledException>(
            () => this.service.InspectManifestAsync(Root, TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    internal async Task BlankPathsAndMissingArgumentsAreRejected()
    {
        var key = this.cipher.Keys.ManifestEncryptionKey;
        var token = TestContext.Current.CancellationToken;

        _ = await Assert.ThrowsAsync<ArgumentException>(() => this.service.DetectManifestKindAsync(" ", token));
        _ = await Assert.ThrowsAsync<ArgumentException>(() => this.service.InspectManifestAsync(string.Empty, token));
        _ = await Assert.ThrowsAsync<ArgumentException>(() => this.service.ReadChunkManifestPreambleAsync("\t", token));
        _ = await Assert.ThrowsAsync<ArgumentException>(() => this.service.SaveChunkManifestAsync(Manifest(), " ", key, token));
        _ = await Assert.ThrowsAsync<ArgumentNullException>(() => this.service.SaveChunkManifestAsync(null!, Root, key, token));
        _ = await Assert.ThrowsAsync<ArgumentNullException>(() => this.service.SaveChunkManifestAsync(Manifest(), Root, null!, token));
        _ = Assert.Throws<ArgumentNullException>(() => this.service.DecryptChunkManifest(null!, key));
    }

    private static ChunkManifestData Manifest()
    {
        return new ChunkManifestData(
            new ManifestHeader(
                EncryptionAlgorithm.XChaCha20Poly1305,
                KeyDerivationAlgorithm.Scrypt,
                KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Scrypt),
                CompressionMode.Full
            ),
            Salt,
            [
                new ChunkManifestFileEntry(
                    "dir/a.txt",
                    [new ChunkManifestChunkRef(ChunkHash.FromBytes(new byte[32]), 10, "0123456789abcdef0123456789abcdef", 0, 50, true)],
                    InMemoryFileSystem.DefaultWriteTime,
                    ManifestFileAttributes.Hidden,
                    420
                ),
            ],
            ["empty"]
        );
    }

    private Task<IReadOnlyList<LocalizableMessage>> SaveAsync(ChunkManifestData manifest)
    {
        return this.service.SaveChunkManifestAsync(manifest, Root, this.cipher.Keys.ManifestEncryptionKey, TestContext.Current.CancellationToken);
    }
}
