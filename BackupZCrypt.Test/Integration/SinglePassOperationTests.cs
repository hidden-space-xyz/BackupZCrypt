using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Infrastructure.FileSystem;
using BackupZCrypt.Test.Common;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BackupZCrypt.Test.Integration;

/// <summary>
/// End-to-end tests that an operation walks its source and derives its keys once, from validation to
/// the end of the run, and derives them again only after the user confirms a warning, so no key is
/// held while the warning is on screen.
/// </summary>
public sealed class SinglePassOperationTests
{
    /// <summary>
    /// The password every backup in these tests is created with.
    /// </summary>
    private const string Password = "Correct-Horse-Battery-Staple-42";

    /// <summary>
    /// The key derivation every operation of a test runs through, counting each derivation.
    /// </summary>
    private readonly RecordingKeyDerivationStrategy keyDerivation = new();

    /// <summary>
    /// The directory walker every operation of a test runs through, counting each walk.
    /// </summary>
    private readonly CountingScanService scanner = new();

    [Fact]
    internal async Task Update_NothingToConfirm_DerivesTheKeysOnceAndWalksTheSourceOnce()
    {
        await using var provider = this.CreateProvider();
        var operations = provider.GetRequiredService<IBackupOperations>();
        using var source = new TempDir();
        using var backup = new TempDir();
        _ = source.WriteText("a.txt", "first");
        _ = source.WriteText("b.txt", "second");
        await CreateAsync(operations, source.Path, backup.Path);
        var (derivations, walks) = this.Counts();
        _ = source.WriteText("a.txt", "first, revised");

        var result = await operations.UpdateAsync(
            new UpdateBackupRequest(source.Path, backup.Path, Password),
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.Multiple(
            () => Assert.True(result.IsSuccess && result.Value.Completion!.IsSuccess),
            () => Assert.Equal(derivations + 1, this.keyDerivation.Passwords.Count),
            () => Assert.Equal(walks + 1, this.scanner.Walks)
        );
    }

    [Fact]
    internal async Task Update_AwaitingConfirmation_DerivesTheKeysAgainOnlyOnceTheUserConfirms()
    {
        await using var provider = this.CreateProvider();
        var operations = provider.GetRequiredService<IBackupOperations>();
        using var source = new TempDir();
        using var backup = new TempDir();
        _ = source.WriteText("a.txt", "first");
        var removed = source.WriteText("b.txt", "second");
        await CreateAsync(operations, source.Path, backup.Path);
        File.Delete(removed);
        var (derivations, walks) = this.Counts();
        UpdateBackupRequest request = new(source.Path, backup.Path, Password);

        var asked = await operations.UpdateAsync(request, cancellationToken: TestContext.Current.CancellationToken);
        var (derivationsWhileAsking, walksWhileAsking) = this.Counts();
        var confirmed = await operations.UpdateAsync(
            request with { ProceedOnWarnings = true },
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.Multiple(
            () => Assert.True(asked.Value.NeedsWarningConfirmation),
            () => Assert.Contains(asked.Value.PendingWarnings, static w => w.Code is MessageCode.UpdateRemovesFilesFormat),
            () => Assert.Equal(derivations + 1, derivationsWhileAsking),
            () => Assert.Equal(walks + 1, walksWhileAsking),
            () => Assert.True(confirmed.Value.Completion!.IsSuccess),
            () => Assert.Equal(derivations + 2, this.keyDerivation.Passwords.Count),
            () => Assert.Equal(walks + 2, this.scanner.Walks)
        );
    }

    [Fact]
    internal async Task Restore_NothingToConfirm_DerivesTheKeysOnce()
    {
        await using var provider = this.CreateProvider();
        var operations = provider.GetRequiredService<IBackupOperations>();
        using var source = new TempDir();
        using var backup = new TempDir();
        using var restored = new TempDir();
        _ = source.WriteText("a.txt", "restored once");
        await CreateAsync(operations, source.Path, backup.Path);
        var (derivations, _) = this.Counts();

        var result = await operations.RestoreAsync(
            new RestoreBackupRequest(backup.Path, restored.Path, Password),
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.Multiple(
            () => Assert.True(result.IsSuccess && result.Value.Completion!.IsSuccess),
            () => Assert.Equal(derivations + 1, this.keyDerivation.Passwords.Count),
            () => Assert.Equal("restored once", File.ReadAllText(Path.Join(restored.Path, "a.txt")))
        );
    }

    [Fact]
    internal async Task Create_WalksTheSourceOnceFromValidationToTheRun()
    {
        await using var provider = this.CreateProvider();
        var operations = provider.GetRequiredService<IBackupOperations>();
        using var source = new TempDir();
        using var backup = new TempDir();
        _ = source.WriteText("a.txt", "walked once");

        await CreateAsync(operations, source.Path, backup.Path);

        Assert.Multiple(
            () => Assert.Equal(1, this.scanner.Walks),
            () => Assert.Single(this.keyDerivation.Passwords)
        );
    }

    /// <summary>
    /// Backs a source up, proceeding past any warning, and fails the test if the backup is not created.
    /// </summary>
    /// <param name="operations">The operations to run it with.</param>
    /// <param name="sourcePath">The source folder.</param>
    /// <param name="backupPath">The backup folder.</param>
    /// <returns>A task that completes once the backup exists.</returns>
    private static async Task CreateAsync(IBackupOperations operations, string sourcePath, string backupPath)
    {
        var result = await operations.CreateAsync(
            new CreateBackupRequest(
                sourcePath,
                backupPath,
                Password,
                Password,
                EncryptionAlgorithm.Aegis256,
                KeyDerivationAlgorithm.Argon2id,
                ProceedOnWarnings: true
            ),
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.True(result.IsSuccess && result.Value.Completion!.IsSuccess, "The backup under test could not be created.");
    }

    /// <summary>
    /// Builds a provider whose key derivation and directory walker count what they do.
    /// </summary>
    /// <returns>The provider, which the caller disposes.</returns>
    private ServiceProvider CreateProvider()
    {
        return TestHost.CreateProvider(services =>
        {
            services.RemoveAll<IKeyDerivationAlgorithmStrategy>();
            services.RemoveAll<IDirectoryScanService>();
            _ = services.AddSingleton<IKeyDerivationAlgorithmStrategy>(this.keyDerivation);
            _ = services.AddSingleton<IDirectoryScanService>(this.scanner);
        });
    }

    /// <summary>
    /// Returns how many derivations and walks the test's operations made so far.
    /// </summary>
    /// <returns>The number of key derivations and of source walks.</returns>
    private (int Derivations, int Walks) Counts()
    {
        return (this.keyDerivation.Passwords.Count, this.scanner.Walks);
    }

    /// <summary>
    /// The production directory walker, counting every walk it makes.
    /// </summary>
    private sealed class CountingScanService : IDirectoryScanService
    {
        /// <summary>
        /// The production walker every call is forwarded to.
        /// </summary>
        private readonly DirectoryScanService inner = new();

        /// <summary>
        /// The number of walks made so far.
        /// </summary>
        private int walks;

        /// <summary>
        /// Gets the number of walks made so far.
        /// </summary>
        public int Walks => Volatile.Read(ref this.walks);

        /// <inheritdoc/>
        public Task<DirectoryScan> ScanDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default)
        {
            _ = Interlocked.Increment(ref this.walks);
            return this.inner.ScanDirectoryAsync(directoryPath, cancellationToken);
        }
    }
}
