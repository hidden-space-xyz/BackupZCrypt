using System.Security.Cryptography;

using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;
using BackupZCrypt.Test.Common;

using Microsoft.Extensions.DependencyInjection;

namespace BackupZCrypt.Test.Integration;

/// <summary>
/// Integration tests for the backup verify operation.
/// </summary>
/// <remarks>
/// Verify reconstructs every file into <see cref="Stream.Null"/>, so it writes to no directory and never
/// rewrites a byte of an intact archive. The one change it makes is to rename a pack holding a chunk
/// that fails authentication, so that the next update rebuilds its chunks instead of reusing damaged
/// data, while its undamaged chunks stay readable.
/// </remarks>
public sealed class BackupVerifyTests
{
    /// <summary>
    /// The password every backup in this fixture is created and verified with; long and varied
    /// enough to clear the validator's strength warnings.
    /// </summary>
    private const string Password = "Correct-Horse-Battery-Staple-42";

    /// <summary>
    /// The number of files <see cref="CreateBackupAsync"/> puts in the source tree; each has distinct
    /// content, so the backup holds exactly one chunk per file, all in one pack, and damaging one chunk
    /// can only ever affect one file.
    /// </summary>
    private const int SourceFileCount = 3;

    [Theory]
    [InlineData(CompressionMode.None)]
    [InlineData(CompressionMode.Full)]
    [InlineData(CompressionMode.Automatic)]
    internal async Task Verify_IntactBackup_SucceedsWithoutTouchingTheArchive(
        CompressionMode compression
    )
    {
        await using var provider = TestHost.CreateProvider();
        var operations = provider.GetRequiredService<IBackupOperations>();

        using var source = new TempDir();
        using var destination = new TempDir();
        await CreateBackupAsync(operations, source, destination, compression);

        var archiveBefore = Snapshot(destination.Path);

        var result = await operations.VerifyAsync(
            NewVerifyRequest(destination.Path),
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.Multiple(
            () => Assert.True(result.IsSuccess),
            () => Assert.True(result.Value.Completion!.IsSuccess),
            () => Assert.Equal(SourceFileCount, result.Value.Completion!.TotalFiles),
            () => Assert.Equal(result.Value.Completion!.TotalFiles, result.Value.Completion!.ProcessedFiles),
            () => Assert.Empty(result.Value.Completion!.Errors),
            () => Assert.Equal(archiveBefore, Snapshot(destination.Path))
        );
    }

    [Fact]
    internal async Task Verify_WrongPassword_FailsWithInvalidPasswordAndReportsNoVerifiedFiles()
    {
        await using var provider = TestHost.CreateProvider();
        var operations = provider.GetRequiredService<IBackupOperations>();

        using var source = new TempDir();
        using var destination = new TempDir();
        await CreateBackupAsync(operations, source, destination, CompressionMode.None);

        var result = await operations.VerifyAsync(
            NewVerifyRequest(destination.Path, password: "a-different-password-1"),
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.Multiple(
            () => Assert.False(
                result.IsSuccess,
                "Verify with a wrong password unexpectedly succeeded. A wrong password stops verification "
                    + "before any file is read, so the outer result must fail outright rather than report a "
                    + "partial verification alongside the authentication failure."
            ),
            () => Assert.Contains(MessageCode.VerifyInvalidPassword, CollectCodes(result)),
            () => Assert.Single(CollectCodes(result))
        );
    }

    [Fact]
    internal async Task Verify_CorruptedChunk_ReportsIntegrityErrorForAffectedFile()
    {
        await using var provider = TestHost.CreateProvider();
        var operations = provider.GetRequiredService<IBackupOperations>();

        using var source = new TempDir();
        using var destination = new TempDir();
        await CreateBackupAsync(operations, source, destination, CompressionMode.None);
        var pack = await DamageChunkOfAsync(provider, destination.Path, "b.txt");

        var result = await operations.VerifyAsync(
            NewVerifyRequest(destination.Path),
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.Multiple(
            () => Assert.True(result.IsSuccess),
            () => Assert.False(result.Value.Completion!.IsSuccess),
            () => Assert.Equal(SourceFileCount, result.Value.Completion!.TotalFiles),
            () => Assert.Equal(SourceFileCount - 1, result.Value.Completion!.ProcessedFiles),
            () => Assert.Equal("b.txt", Assert.Single(result.Value.Completion!.Errors).Args[0]),
            () => Assert.All(
                result.Value.Completion!.Errors,
                e => Assert.True(e.Code is MessageCode.IntegrityErrorFormat)
            ),
            () =>
                Assert.Equal(
                    [(MessageCode.DamagedChunksSetAsideFormat, 1)],
                    result.Value.Completion!.Warnings.Select(static w => (w.Code, (int)w.Args[0]))
                ),
            () => Assert.False(File.Exists(pack), "The pack holding the damaged chunk was left in place."),
            () => Assert.True(File.Exists(pack + BackupConstants.QuarantineExtension))
        );
    }

    [Fact]
    internal async Task Verify_ChunkSharedByTwoFilesDamaged_ReportsBothFilesAndReadsTheChunkOnce()
    {
        await using var provider = TestHost.CreateProvider();
        var operations = provider.GetRequiredService<IBackupOperations>();

        using var source = new TempDir();
        using var destination = new TempDir();
        _ = source.WriteText("copy-1.txt", new string('d', 6000));
        _ = source.WriteText(Path.Join("sub", "copy-2.txt"), new string('d', 6000));
        _ = source.WriteText("other.txt", "unrelated content");
        var created = await operations.CreateAsync(
            NewCreateRequest(source.Path, destination.Path, CompressionMode.None),
            cancellationToken: TestContext.Current.CancellationToken
        );
        Assert.True(created.IsSuccess && created.Value.Completion!.IsSuccess);
        _ = await DamageChunkOfAsync(provider, destination.Path, "copy-1.txt");
        RecordingProgress<BackupStatus> progress = new();

        var result = await operations.VerifyAsync(
            NewVerifyRequest(destination.Path),
            progress,
            TestContext.Current.CancellationToken
        );

        var completion = result.Value.Completion!;
        Assert.Multiple(
            () => Assert.Equal(["copy-1.txt", "sub/copy-2.txt"], completion.Errors.Select(static e => (string)e.Args[0])),
            () => Assert.Equal(1, completion.ProcessedFiles),
            () => Assert.Equal(3, completion.TotalFiles),
            () => Assert.Equal(
                [(MessageCode.DamagedChunksSetAsideFormat, 1)],
                completion.Warnings.Select(static w => (w.Code, (int)w.Args[0]))
            ),
            () => Assert.Equal(6000 + "unrelated content".Length, progress.Reports[^1].TotalBytes),
            () => Assert.Equal(progress.Reports[^1].TotalBytes, progress.Reports[^1].ProcessedBytes),
            () => Assert.Equal(1, progress.Reports[^1].ProcessedFiles)
        );
    }

    [Fact]
    internal async Task VerifyAndRestore_AfterAPackWasSetAside_StillReadItsUndamagedChunks()
    {
        await using var provider = TestHost.CreateProvider();
        var operations = provider.GetRequiredService<IBackupOperations>();

        using var source = new TempDir();
        using var destination = new TempDir();
        using var restored = new TempDir();
        await CreateBackupAsync(operations, source, destination, CompressionMode.None);
        var pack = await DamageChunkOfAsync(provider, destination.Path, "b.txt");
        _ = await operations.VerifyAsync(NewVerifyRequest(destination.Path), cancellationToken: TestContext.Current.CancellationToken);
        var setAside = Snapshot(destination.Path);

        var verify = await operations.VerifyAsync(
            NewVerifyRequest(destination.Path),
            cancellationToken: TestContext.Current.CancellationToken
        );
        var restore = await operations.RestoreAsync(
            new RestoreBackupRequest(destination.Path, restored.Path, Password, ProceedOnWarnings: true),
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.Multiple(
            () => Assert.True(File.Exists(pack + BackupConstants.QuarantineExtension)),
            () => Assert.Equal(SourceFileCount - 1, verify.Value.Completion!.ProcessedFiles),
            () => Assert.Empty(verify.Value.Completion!.Warnings),
            () => Assert.Equal(setAside, Snapshot(destination.Path)),
            () => Assert.Equal(SourceFileCount - 1, restore.Value.Completion!.ProcessedFiles),
            () => Assert.Equal(new string('a', 4096), File.ReadAllText(restored.Combine("a.txt"))),
            () => Assert.Equal("hello world", File.ReadAllText(restored.Combine("sub", "c.txt"))),
            () => Assert.False(File.Exists(restored.Combine("b.txt")))
        );
    }

    [Fact]
    internal async Task Update_AfterVerifySetADamagedChunkAside_RebuildsItFromTheSource()
    {
        await using var provider = TestHost.CreateProvider();
        var operations = provider.GetRequiredService<IBackupOperations>();

        using var source = new TempDir();
        using var destination = new TempDir();
        await CreateBackupAsync(operations, source, destination, CompressionMode.None);
        _ = await DamageChunkOfAsync(provider, destination.Path, "a.txt");

        _ = await operations.VerifyAsync(NewVerifyRequest(destination.Path), cancellationToken: TestContext.Current.CancellationToken);

        var update = await operations.UpdateAsync(
            new UpdateBackupRequest(source.Path, destination.Path, Password, ProceedOnWarnings: true),
            new RecordingProgress<BackupStatus>(),
            TestContext.Current.CancellationToken
        );

        var verify = await operations.VerifyAsync(
            NewVerifyRequest(destination.Path),
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.Multiple(
            () => Assert.True(update.IsSuccess && update.Value.Completion!.IsSuccess),
            () => Assert.True(verify.IsSuccess && verify.Value.Completion!.IsSuccess, "The update did not repair the backup."),
            () => Assert.Single(BackupArchive.PackFiles(destination.Path)),
            () =>
                Assert.Empty(
                    Directory.GetFiles(
                        Path.Join(destination.Path, BackupConstants.ChunksDirectoryName),
                        "*" + BackupConstants.QuarantineExtension
                    )
                )
        );
    }

    [Fact]
    internal async Task Verify_PackMissing_ReportsIntegrityErrorForEveryFileItHeld()
    {
        await using var provider = TestHost.CreateProvider();
        var operations = provider.GetRequiredService<IBackupOperations>();

        using var source = new TempDir();
        using var destination = new TempDir();
        await CreateBackupAsync(operations, source, destination, CompressionMode.None);

        File.Delete(Assert.Single(BackupArchive.PackFiles(destination.Path)));

        var result = await operations.VerifyAsync(
            NewVerifyRequest(destination.Path),
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.Multiple(
            () => Assert.True(result.IsSuccess),
            () => Assert.False(result.Value.Completion!.IsSuccess),
            () => Assert.Equal(SourceFileCount, result.Value.Completion!.TotalFiles),
            () => Assert.Equal(0, result.Value.Completion!.ProcessedFiles),
            () => Assert.Equal(SourceFileCount, result.Value.Completion!.Errors.Count),
            () => Assert.All(
                result.Value.Completion!.Errors,
                e => Assert.True(e.Code is MessageCode.IntegrityErrorFormat)
            ),
            () => Assert.Empty(result.Value.Completion!.Warnings)
        );
    }

    [Fact]
    internal async Task Verify_MissingManifest_FailsWithManifestRequired()
    {
        await using var provider = TestHost.CreateProvider();
        var operations = provider.GetRequiredService<IBackupOperations>();

        using var backup = new TempDir();
        _ = backup.WriteText("stray.txt", "not a manifest");

        var result = await operations.VerifyAsync(
            NewVerifyRequest(backup.Path),
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.Contains(MessageCode.ManifestRequiredForVerify, CollectCodes(result));
    }

    [Fact]
    internal async Task Verify_MissingSource_FailsWithSourcePathNotExist()
    {
        await using var provider = TestHost.CreateProvider();
        var operations = provider.GetRequiredService<IBackupOperations>();

        var missing = Path.Join(Path.GetTempPath(), "bzc-missing", Guid.NewGuid().ToString("N"));

        var result = await operations.VerifyAsync(
            NewVerifyRequest(missing),
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.Contains(MessageCode.SourcePathNotExist, CollectCodes(result));
    }

    /// <summary>
    /// Fills the source with three files of distinct content, one of them nested, and backs them up
    /// so the verify tests have an intact backup to work against. Fails the test if creation does not
    /// succeed.
    /// </summary>
    /// <param name="operations">The backup operations to run it with.</param>
    /// <param name="source">The directory the sample files are written to.</param>
    /// <param name="destination">The directory the backup is written to.</param>
    /// <param name="compression">The compression mode applied to chunks before encryption.</param>
    /// <returns>A task that completes once the backup exists.</returns>
    private static async Task CreateBackupAsync(
        IBackupOperations operations,
        TempDir source,
        TempDir destination,
        CompressionMode compression
    )
    {
        _ = source.WriteText("a.txt", new string('a', 4096));
        _ = source.WriteText("b.txt", new string('b', 8192));
        _ = source.WriteText(Path.Join("sub", "c.txt"), "hello world");

        var result = await operations.CreateAsync(NewCreateRequest(source.Path, destination.Path, compression));

        Assert.Multiple(
            () => Assert.True(result.IsSuccess && result.Value.Completion!.IsSuccess, "Backup creation failed."),
            () => Assert.Single(BackupArchive.PackFiles(destination.Path))
        );
    }

    /// <summary>
    /// Damages the stored chunk of one file of the backup, and nothing else.
    /// </summary>
    /// <param name="provider">The provider holding the real manifest service and key derivation strategies.</param>
    /// <param name="backupPath">The backup folder.</param>
    /// <param name="originalPath">The manifest path of the file whose single chunk is damaged.</param>
    /// <returns>The path of the pack that holds the damaged chunk.</returns>
    private static async Task<string> DamageChunkOfAsync(IServiceProvider provider, string backupPath, string originalPath)
    {
        var manifest = await BackupArchive.ReadManifestAsync(provider, backupPath, Password);
        var chunk = manifest.Files.Single(file => file.OriginalPath == originalPath).Chunks.Single();

        return BackupArchive.DamageChunk(backupPath, chunk);
    }

    /// <summary>
    /// Builds an AEGIS-256 plus Argon2id create request that proceeds past advisory warnings.
    /// </summary>
    /// <param name="sourcePath">The tree to back up.</param>
    /// <param name="destinationPath">The directory the backup is written to.</param>
    /// <param name="compression">The compression mode applied to chunks before encryption.</param>
    /// <returns>The assembled request.</returns>
    private static CreateBackupRequest NewCreateRequest(string sourcePath, string destinationPath, CompressionMode compression)
    {
        return new CreateBackupRequest(
            sourcePath,
            destinationPath,
            Password,
            Password,
            EncryptionAlgorithm.Aegis256,
            KeyDerivationAlgorithm.Argon2id,
            compression,
            ProceedOnWarnings: true
        );
    }

    /// <summary>
    /// Builds a verify request, by default with the fixture password.
    /// </summary>
    /// <param name="backupPath">The backup directory to verify.</param>
    /// <param name="password">The password to derive keys from; defaults to the fixture password.</param>
    /// <returns>The assembled request.</returns>
    private static VerifyBackupRequest NewVerifyRequest(string backupPath, string password = Password)
    {
        return new VerifyBackupRequest(backupPath, password);
    }

    /// <summary>
    /// Captures the exact content of every file under a directory, so a later comparison detects any
    /// write, deletion, or addition without depending on file system timestamps.
    /// </summary>
    /// <param name="root">The directory to snapshot.</param>
    /// <returns>One ordered entry per file, pairing its relative path with the hash of its bytes.</returns>
    private static string[] Snapshot(string root)
    {
        return
        [
            .. Directory
                .GetFiles(root, "*", SearchOption.AllDirectories)
                .Select(file =>
                    Path.GetRelativePath(root, file).Replace('\\', '/')
                    + "|"
                    + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))
                )
                .Order(StringComparer.Ordinal),
        ];
    }

    /// <summary>
    /// Gathers the operation's own error codes together with the per-file codes of the completed engine
    /// result, which is only read when the outer result succeeded with a completion because
    /// <see cref="BackupZCrypt.Application.Common.Result{T}.Value"/> throws on a failure.
    /// </summary>
    /// <param name="result">The operation outcome to inspect.</param>
    /// <returns>The distinct message codes reported at either level.</returns>
    private static HashSet<MessageCode> CollectCodes(Result<BackupOutcome> result)
    {
        var codes = result.Errors.Select(static e => e.Code).ToHashSet();
        if (result.IsSuccess && result.Value.Completion is not null)
        {
            foreach (var error in result.Value.Completion.Errors)
            {
                _ = codes.Add(error.Code);
            }
        }

        return codes;
    }
}
