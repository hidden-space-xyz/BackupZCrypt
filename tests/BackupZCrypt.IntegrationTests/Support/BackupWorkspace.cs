using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Engine;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Application.Manifest;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Infrastructure.FileSystem;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.TestUtilities.FileSystem;
using BackupZCrypt.TestUtilities.Hosting;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BackupZCrypt.IntegrationTests.Support;

/// <summary>
/// One test's private backup setup: a temporary folder holding a source, a backup, and a restore
/// folder, and the application's real service graph over the real file system, with every file call
/// passing through an <see cref="InterceptingFileOperations"/> the test can observe or fault.
/// </summary>
internal sealed class BackupWorkspace : IDisposable
{
    internal const string Password = TestPasswords.Strong;

    internal BackupWorkspace(Action<IServiceCollection>? configure = null)
    {
        this.Root = new TemporaryDirectory();
        this.Files = new InterceptingFileOperations(new FileOperationsService());
        this.Services = TestServices.CreateProvider(services =>
        {
            _ = services.RemoveAll<IFileOperationsService>();
            _ = services.AddSingleton<IFileOperationsService>(this.Files);
            configure?.Invoke(services);
        });
        this.Operations = this.Services.GetRequiredService<IBackupOperations>();
        _ = Directory.CreateDirectory(this.SourcePath);
    }

    internal TemporaryDirectory Root { get; }

    internal InterceptingFileOperations Files { get; }

    internal ServiceProvider Services { get; }

    internal IBackupOperations Operations { get; }

    internal string SourcePath => this.Root.Combine("source");

    internal string BackupPath => this.Root.Combine("backup");

    internal string RestorePath => this.Root.Combine("restore");

    internal string ChunksPath => Path.Join(this.BackupPath, BackupConstants.ChunksDirectoryName);

    internal string ManifestPath => Path.Join(this.BackupPath, BackupConstants.ManifestFileName);

    internal static CancellationToken Token => TestContext.Current.CancellationToken;

    internal string SourceFile(string relativePath)
    {
        return Path.Join(this.SourcePath, relativePath);
    }

    internal string WriteSource(string relativePath, byte[] content)
    {
        return this.Root.WriteFile(Path.Join("source", relativePath), content);
    }

    internal string WriteSourceText(string relativePath, string content)
    {
        return this.Root.WriteText(Path.Join("source", relativePath), content);
    }

    internal string CreateSourceDirectory(string relativePath)
    {
        return this.Root.CreateDirectory(Path.Join("source", relativePath));
    }

    internal CreateBackupRequest CreateRequest(
        EncryptionAlgorithm encryption = EncryptionAlgorithm.Aegis256,
        KeyDerivationAlgorithm keyDerivation = KeyDerivationAlgorithm.Argon2id,
        CompressionMode compression = CompressionMode.Automatic,
        bool proceed = false
    )
    {
        return new CreateBackupRequest(
            this.SourcePath,
            this.BackupPath,
            Password,
            Password,
            encryption,
            keyDerivation,
            compression,
            proceed
        );
    }

    internal UpdateBackupRequest UpdateRequest(bool proceed = false, string password = Password)
    {
        return new UpdateBackupRequest(this.SourcePath, this.BackupPath, password, proceed);
    }

    internal RestoreBackupRequest RestoreRequest(string? destination = null, bool proceed = false, string password = Password)
    {
        return new RestoreBackupRequest(this.BackupPath, destination ?? this.RestorePath, password, proceed);
    }

    internal VerifyBackupRequest VerifyRequest(string password = Password)
    {
        return new VerifyBackupRequest(this.BackupPath, password);
    }

    internal Task<Result<BackupOutcome>> CreateAsync(CreateBackupRequest? request = null, IProgress<BackupStatus>? progress = null)
    {
        return this.Operations.CreateAsync(request ?? this.CreateRequest(), progress, Token);
    }

    internal Task<Result<BackupOutcome>> UpdateAsync(UpdateBackupRequest? request = null, IProgress<BackupStatus>? progress = null)
    {
        return this.Operations.UpdateAsync(request ?? this.UpdateRequest(), progress, Token);
    }

    internal Task<Result<BackupOutcome>> RestoreAsync(RestoreBackupRequest? request = null, IProgress<BackupStatus>? progress = null)
    {
        return this.Operations.RestoreAsync(request ?? this.RestoreRequest(), progress, Token);
    }

    internal Task<Result<BackupOutcome>> VerifyAsync(VerifyBackupRequest? request = null, IProgress<BackupStatus>? progress = null)
    {
        return this.Operations.VerifyAsync(request ?? this.VerifyRequest(), progress, Token);
    }

    internal DirectorySnapshot SourceSnapshot()
    {
        return DirectorySnapshot.Capture(this.SourcePath);
    }

    internal DirectorySnapshot BackupSnapshot()
    {
        return DirectorySnapshot.Capture(this.BackupPath);
    }

    internal DirectorySnapshot RestoreSnapshot()
    {
        return DirectorySnapshot.Capture(this.RestorePath);
    }

    internal string[] PackFiles()
    {
        return Directory.Exists(this.ChunksPath)
            ? [.. Directory.GetFiles(this.ChunksPath).Where(static path => BackupLayout.IsPackFileName(Path.GetFileName(path))).Order(StringComparer.Ordinal)]
            : [];
    }

    internal string[] ChunksDirectoryEntries()
    {
        return Directory.Exists(this.ChunksPath)
            ? [.. Directory.GetFileSystemEntries(this.ChunksPath).Select(static path => Path.GetFileName(path)!).Order(StringComparer.Ordinal)]
            : [];
    }

    internal static string[] TemporaryFiles(string directoryPath)
    {
        return Directory.Exists(directoryPath)
            ?
            [
                .. Directory
                    .EnumerateFiles(directoryPath, "*", SearchOption.AllDirectories)
                    .Where(static path => BackupLayout.IsTemporaryFileName(Path.GetFileName(path))),
            ]
            : [];
    }

    internal int DerivationCount(KeyDerivationAlgorithm algorithm)
    {
        var strategy = this.Services
            .GetRequiredService<IStrategyRegistry<KeyDerivationAlgorithm, IKeyDerivationAlgorithmStrategy>>()
            .Resolve(algorithm);

        return Assert.IsType<FastKeyDerivationStrategy>(strategy).DerivationCount;
    }

    internal async Task<ChunkManifestData> ReadManifestAsync(string password = Password)
    {
        var manifestService = this.Services.GetRequiredService<IManifestService>();
        var preamble = await manifestService.ReadChunkManifestPreambleAsync(this.BackupPath, Token);
        Assert.NotNull(preamble);

        using var keys = this.DeriveKeys(preamble, password);
        var manifest = manifestService.DecryptChunkManifest(preamble, keys.ManifestEncryptionKey);
        Assert.NotNull(manifest);

        return manifest;
    }

    internal async Task RewriteManifestAsync(Func<ChunkManifestData, ChunkManifestData> edit, string password = Password)
    {
        ArgumentNullException.ThrowIfNull(edit);

        var manifestService = this.Services.GetRequiredService<IManifestService>();
        var preamble = await manifestService.ReadChunkManifestPreambleAsync(this.BackupPath, Token);
        Assert.NotNull(preamble);

        using var keys = this.DeriveKeys(preamble, password);
        var manifest = manifestService.DecryptChunkManifest(preamble, keys.ManifestEncryptionKey);
        Assert.NotNull(manifest);

        var errors = await manifestService.SaveChunkManifestAsync(edit(manifest), this.BackupPath, keys.ManifestEncryptionKey, Token);
        Assert.Empty(errors);
    }

    public void Dispose()
    {
        this.Services.Dispose();
        this.Root.Dispose();
    }

    private ArchiveKeys DeriveKeys(ManifestPreamble preamble, string password)
    {
        return this.Services
            .GetRequiredService<ArchiveCipherFactory>()
            .DeriveKeys(password, preamble.MasterSalt, preamble.KeyDerivation, preamble.KeyDerivationParameters, preamble.Algorithm);
    }
}
