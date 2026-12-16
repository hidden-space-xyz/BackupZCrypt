using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Engine;
using BackupZCrypt.Application.Manifest;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.TestUtilities.Hosting;
using BackupZCrypt.UnitTests.Domain.Support;

namespace BackupZCrypt.UnitTests.Application.Support;

/// <summary>
/// The backup engine wired from its production parts over an <see cref="InMemoryFileSystem"/>, with
/// fixed-size chunking and a fast key derivation stand-in, so a test drives a whole create, update,
/// restore, or verify in memory and can make any file-system step fail.
/// </summary>
internal sealed class EngineHarness
{
    public const string Password = TestPasswords.Strong;

    public static readonly ManifestHeader DefaultHeader = new(
        EncryptionAlgorithm.XChaCha20Poly1305,
        KeyDerivationAlgorithm.Argon2id,
        KeyDerivationPolicy.GetDefault(KeyDerivationAlgorithm.Argon2id),
        CompressionMode.Automatic
    );

    public EngineHarness(int chunkSize = 1024)
    {
        this.FileSystem = new InMemoryFileSystem();
        this.Chunking = new FixedSizeChunkingStrategy(chunkSize);
        this.KeyDerivations =
        [
            new FastKeyDerivationStrategy(KeyDerivationAlgorithm.Argon2id),
            new FastKeyDerivationStrategy(KeyDerivationAlgorithm.Scrypt),
        ];

        this.EncryptionStrategies = new StrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy>(
            [TestCrypto.Encryption(EncryptionAlgorithm.Aegis256), TestCrypto.Encryption(EncryptionAlgorithm.XChaCha20Poly1305)]
        );
        var keyDerivationStrategies = new StrategyRegistry<KeyDerivationAlgorithm, IKeyDerivationAlgorithmStrategy>(
            this.KeyDerivations
        );

        this.CipherFactory = new ArchiveCipherFactory(
            TestCrypto.Compression,
            TestCrypto.ChunkHash,
            this.EncryptionStrategies,
            keyDerivationStrategies
        );
        this.ManifestService = new ManifestService(this.FileSystem, this.EncryptionStrategies, TestCrypto.Compression);
        this.ChunkStore = new ChunkStore(this.FileSystem, this.Chunking);
        this.Opener = new BackupOpener(this.ManifestService, this.CipherFactory);
        this.Writer = new BackupWriter(
            this.CipherFactory,
            this.FileSystem,
            this.FileSystem,
            this.FileSystem,
            this.ManifestService,
            this.ChunkStore,
            this.Opener
        );
        this.Restorer = new BackupRestorer(this.CipherFactory, this.FileSystem, this.FileSystem, this.Opener);
        this.Previewer = new BackupPreviewer(this.Opener, this.FileSystem);
        this.Service = new ChunkedBackupService(this.Writer, this.Restorer, this.Previewer);
    }

    public static string SourcePath { get; } = TestPaths.Combine("source");

    public static string BackupPath { get; } = TestPaths.Combine("backup");

    public static string RestorePath { get; } = TestPaths.Combine("restore");

    public static string ChunksPath { get; } = Path.Join(BackupPath, BackupConstants.ChunksDirectoryName);

    public static string ManifestPath { get; } = Path.Join(BackupPath, BackupConstants.ManifestFileName);

    public InMemoryFileSystem FileSystem { get; }

    public FixedSizeChunkingStrategy Chunking { get; }

    public IReadOnlyList<FastKeyDerivationStrategy> KeyDerivations { get; }

    public StrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy> EncryptionStrategies { get; }

    public ArchiveCipherFactory CipherFactory { get; }

    public ManifestService ManifestService { get; }

    public ChunkStore ChunkStore { get; }

    public BackupOpener Opener { get; }

    public BackupWriter Writer { get; }

    public BackupRestorer Restorer { get; }

    public BackupPreviewer Previewer { get; }

    public ChunkedBackupService Service { get; }

    public int Derivations => this.KeyDerivations.Sum(static strategy => strategy.DerivationCount);

    public static string SourceFile(string relativePath)
    {
        return Path.Join(SourcePath, ManifestPathPolicy.ToPlatformPath(relativePath));
    }

    public static string RestoredFile(string relativePath)
    {
        return Path.Join(RestorePath, ManifestPathPolicy.ToPlatformPath(relativePath));
    }

    public string AddSourceFile(string relativePath, byte[] content, DateTime? lastWriteTimeUtc = null)
    {
        return this.FileSystem.AddFile(SourceFile(relativePath), content, lastWriteTimeUtc);
    }

    public Task<Result<BackupResult>> CreateAsync(IProgress<BackupStatus>? progress = null, OperationScope? scope = null)
    {
        return this.Writer.CreateAsync(
            SourcePath,
            BackupPath,
            Password,
            DefaultHeader,
            progress ?? NullProgress<BackupStatus>.Instance,
            scope,
            TestContext.Current.CancellationToken
        );
    }

    public Task<Result<BackupResult>> UpdateAsync(IProgress<BackupStatus>? progress = null, string password = Password)
    {
        return this.Writer.UpdateAsync(
            SourcePath,
            BackupPath,
            password,
            progress ?? NullProgress<BackupStatus>.Instance,
            null,
            TestContext.Current.CancellationToken
        );
    }

    public Task<Result<BackupResult>> RestoreAsync(IProgress<BackupStatus>? progress = null, string password = Password)
    {
        return this.Restorer.RestoreAsync(
            BackupPath,
            RestorePath,
            password,
            progress ?? NullProgress<BackupStatus>.Instance,
            null,
            TestContext.Current.CancellationToken
        );
    }

    public Task<Result<BackupResult>> VerifyAsync(IProgress<BackupStatus>? progress = null, string password = Password)
    {
        return this.Restorer.VerifyAsync(
            BackupPath,
            password,
            progress ?? NullProgress<BackupStatus>.Instance,
            TestContext.Current.CancellationToken
        );
    }

    public async Task<ChunkManifestData> ReadManifestAsync()
    {
        var preamble = await this.ManifestService.ReadChunkManifestPreambleAsync(
            BackupPath,
            TestContext.Current.CancellationToken
        );
        Assert.NotNull(preamble);

        using var keys = this.CipherFactory.DeriveKeys(
            Password,
            preamble.MasterSalt,
            preamble.KeyDerivation,
            preamble.KeyDerivationParameters,
            preamble.Algorithm
        );
        var manifest = this.ManifestService.DecryptChunkManifest(preamble, keys.ManifestEncryptionKey);
        Assert.NotNull(manifest);
        return manifest;
    }

    public IReadOnlyList<string> PackFiles()
    {
        return [.. this.FileSystem.FileNamesIn(ChunksPath).Where(BackupLayout.IsPackFileName)];
    }
}
