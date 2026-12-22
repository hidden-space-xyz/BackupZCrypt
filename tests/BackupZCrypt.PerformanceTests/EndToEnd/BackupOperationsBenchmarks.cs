using System.Diagnostics.CodeAnalysis;

using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.Backup;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.PerformanceTests.Configuration;
using BackupZCrypt.TestUtilities.Data;
using BackupZCrypt.TestUtilities.FileSystem;
using BackupZCrypt.TestUtilities.Hosting;

using BenchmarkDotNet.Attributes;

using Microsoft.Extensions.DependencyInjection;

namespace BackupZCrypt.PerformanceTests.EndToEnd;

/// <summary>
/// Measures the operations a user waits on, through the same <see cref="IBackupOperations"/> use cases
/// the desktop client calls, on the <see cref="SyntheticDataset"/> in a temporary folder: creating an
/// archive, updating it when nothing changed, and restoring it.
/// </summary>
/// <remarks>
/// <para>
/// The services are the application's own registrations with key derivation replaced by the fast HKDF
/// stand-in of the test utilities, so the figures show the engine (scanning, chunking, hashing,
/// compressing, sealing, and writing packs and the manifest, and the reverse) rather than the fixed
/// cost the real key derivation spends on purpose at the start of every operation, which would hide
/// an engine regression on a dataset this small and which the KeyDerivation category measures on its
/// own. Each request goes through validation and the preview as the client's first call does, and
/// anything short of a complete success fails the benchmark.
/// </para>
/// <para>
/// Each create and restore writes into a fresh folder made before it is timed and deleted after it,
/// so one invocation runs per iteration. The update runs against the archive the setup created, and
/// must carry every file over unread, which is the fast path an unchanged folder takes. The disk and
/// the operating system's file cache take part, so these figures vary more from run to run and from
/// machine to machine than the in-memory ones.
/// </para>
/// </remarks>
[MemoryDiagnoser]
[BenchmarkCategory(BenchmarkCategories.EndToEnd)]
[Throughput(SyntheticDataset.TotalBytes)]
[InvocationCount(1)]
[SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "BenchmarkDotNet owns the lifetime of a benchmark instance and ends it with the "
        + "[GlobalCleanup] and [IterationCleanup] methods, which dispose of these fields."
)]
public class BackupOperationsBenchmarks
{
    /// <summary>
    /// The application's services, with the fast key derivation.
    /// </summary>
    private ServiceProvider? services;

    /// <summary>
    /// The use cases under measurement.
    /// </summary>
    private IBackupOperations operations = null!;

    /// <summary>
    /// The temporary directory that holds the source folder and the archive the setup created.
    /// </summary>
    private TemporaryDirectory? workspace;

    /// <summary>
    /// The fresh temporary directory the current create or restore writes into.
    /// </summary>
    private TemporaryDirectory? iterationDirectory;

    /// <summary>
    /// The folder holding the dataset.
    /// </summary>
    private string sourcePath = string.Empty;

    /// <summary>
    /// The folder holding the archive the setup created from the dataset.
    /// </summary>
    private string archivePath = string.Empty;

    /// <summary>
    /// Writes the dataset and creates the archive the update and the restore read.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The dataset does not have its declared size, or creating the archive was not a complete success.
    /// </exception>
    [GlobalSetup]
    public void Setup()
    {
        this.services = TestServices.CreateProvider();
        this.operations = this.services.GetRequiredService<IBackupOperations>();
        this.workspace = new TemporaryDirectory();
        this.sourcePath = SyntheticDataset.Write(this.workspace, "source");
        this.archivePath = this.workspace.Combine("archive");

        _ = EnsureCompleted(
            this.operations.CreateAsync(this.CreateRequest(this.archivePath)).GetAwaiter().GetResult(),
            "creating the archive the update and the restore read",
            SyntheticDataset.FileCount
        );
    }

    /// <summary>
    /// Deletes every folder the benchmarks wrote and disposes of the services.
    /// </summary>
    [GlobalCleanup]
    public void Cleanup()
    {
        this.DeleteIterationDirectory();
        this.workspace?.Dispose();
        this.services?.Dispose();
    }

    /// <summary>
    /// Makes the fresh folder the next create or restore writes into.
    /// </summary>
    [IterationSetup(Targets = [nameof(Create), nameof(Restore)])]
    public void CreateIterationDirectory()
    {
        this.iterationDirectory = new TemporaryDirectory();
    }

    /// <summary>
    /// Deletes the folder the last create or restore wrote into.
    /// </summary>
    [IterationCleanup(Targets = [nameof(Create), nameof(Restore)])]
    public void DeleteIterationDirectory()
    {
        this.iterationDirectory?.Dispose();
        this.iterationDirectory = null;
    }

    /// <summary>
    /// Creates a new archive of the dataset in an empty folder.
    /// </summary>
    /// <returns>The number of bytes backed up.</returns>
    /// <exception cref="InvalidOperationException">The create was not a complete success.</exception>
    [Benchmark]
    public async Task<long> Create()
    {
        var result = await this.operations.CreateAsync(this.CreateRequest(this.iterationDirectory!.Combine("archive")));

        return EnsureCompleted(result, "create", SyntheticDataset.FileCount).TotalBytes;
    }

    /// <summary>
    /// Updates the archive from the dataset it already holds, which only scans the folder, compares
    /// every file's size and time with the manifest, and saves the manifest again.
    /// </summary>
    /// <returns>The number of files carried over.</returns>
    /// <exception cref="InvalidOperationException">
    /// The update was not a complete success, or read a file again instead of carrying it over.
    /// </exception>
    [Benchmark]
    public async Task<int> UpdateUnchanged()
    {
        var result = await this.operations.UpdateAsync(
            new UpdateBackupRequest(this.sourcePath, this.archivePath, TestPasswords.Strong)
        );
        var unchangedFiles = EnsureCompleted(result, "update", expectedProcessedFiles: 0).Update?.UnchangedFiles;

        return unchangedFiles == SyntheticDataset.FileCount
            ? unchangedFiles.Value
            : throw new InvalidOperationException(
                $"The update carried over {unchangedFiles} files instead of all {SyntheticDataset.FileCount}."
            );
    }

    /// <summary>
    /// Restores the archive into an empty folder.
    /// </summary>
    /// <returns>The number of bytes restored.</returns>
    /// <exception cref="InvalidOperationException">The restore was not a complete success.</exception>
    [Benchmark]
    public async Task<long> Restore()
    {
        var result = await this.operations.RestoreAsync(
            new RestoreBackupRequest(this.archivePath, this.iterationDirectory!.Combine("restored"), TestPasswords.Strong)
        );

        return EnsureCompleted(result, "restore", SyntheticDataset.FileCount).TotalBytes;
    }

    /// <summary>
    /// Returns the result of an operation that completed without an error and processed the expected
    /// number of files.
    /// </summary>
    /// <param name="result">The result of the operation.</param>
    /// <param name="operation">What the operation was doing, for the exception message.</param>
    /// <param name="expectedProcessedFiles">
    /// The number of files the operation must have read or written: every file of the dataset for a
    /// create or restore, and none for an update of an unchanged folder.
    /// </param>
    /// <returns>The completed result.</returns>
    /// <exception cref="InvalidOperationException">
    /// The operation failed, stopped for warnings, reported an error, or processed another number of
    /// files.
    /// </exception>
    private static BackupResult EnsureCompleted(Result<BackupOutcome> result, string operation, int expectedProcessedFiles)
    {
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException($"The {operation} failed: {Codes(result.Errors)}.");
        }

        var completion = result.Value.Completion
            ?? throw new InvalidOperationException(
                $"The {operation} stopped for warnings: {Codes(result.Value.PendingWarnings)}."
            );

        return completion.IsSuccess && completion.ProcessedFiles == expectedProcessedFiles
            ? completion
            : throw new InvalidOperationException(
                $"The {operation} processed {completion.ProcessedFiles} files instead of {expectedProcessedFiles}, "
                    + $"with the errors: {Codes(completion.Errors)}."
            );
    }

    /// <summary>
    /// Lists the codes of messages for an exception message.
    /// </summary>
    /// <param name="messages">The messages.</param>
    /// <returns>The codes, separated by commas.</returns>
    private static string Codes(IEnumerable<LocalizableMessage> messages)
    {
        return string.Join(", ", messages.Select(static message => message.Code));
    }

    /// <summary>
    /// Builds the request a user makes for a new archive with the default choices: the cipher
    /// recommended on this machine, Argon2id, and automatic compression.
    /// </summary>
    /// <param name="destinationPath">The folder the archive is written into.</param>
    /// <returns>The request.</returns>
    private CreateBackupRequest CreateRequest(string destinationPath)
    {
        return new CreateBackupRequest(
            this.sourcePath,
            destinationPath,
            TestPasswords.Strong,
            TestPasswords.Strong,
            RecommendedEncryption.ForThisComputer,
            KeyDerivationAlgorithm.Argon2id,
            CompressionMode.Automatic
        );
    }
}
