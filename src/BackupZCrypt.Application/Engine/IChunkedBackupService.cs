using BackupZCrypt.Application.Common;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Engine;

/// <summary>
/// Performs chunk-based backup operations: splitting files into content-defined chunks that are
/// optionally compressed, individually encrypted, and recorded in an encrypted manifest.
/// </summary>
internal interface IChunkedBackupService
{
    /// <summary>
    /// Returns the engine with every operation but a verification sharing what the given scope holds:
    /// the walk of the source and the keys derived from the password, so a preview and the operation it
    /// previews walk the source and derive the keys once.
    /// </summary>
    /// <param name="operationScope">The scope of the operation, owned and disposed of by the caller.</param>
    /// <returns>The engine bound to <paramref name="operationScope"/>.</returns>
    public IChunkedBackupService WithScope(OperationScope operationScope);

    /// <summary>
    /// Creates a new chunked backup of the source at the destination.
    /// </summary>
    /// <param name="sourcePath">The directory to back up.</param>
    /// <param name="destinationPath">The directory where chunks and the manifest are written.</param>
    /// <param name="password">The password the archive's keys are derived from.</param>
    /// <param name="algorithms">The cipher, key derivation function, and compression the archive is written with.</param>
    /// <param name="progress">A sink that receives incremental status updates.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A result describing the backup outcome.</returns>
    public Task<Result<BackupResult>> CreateAsync(
        string sourcePath,
        string destinationPath,
        string password,
        ManifestHeader algorithms,
        IProgress<BackupStatus> progress,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Updates an existing chunked backup, re-chunking only new or changed files and pruning the packs
    /// no file references any more.
    /// </summary>
    /// <param name="sourcePath">The source directory whose current state is compared against the backup.</param>
    /// <param name="destinationPath">The directory containing the existing backup to update.</param>
    /// <param name="password">The password the archive's keys are derived from.</param>
    /// <param name="progress">A sink that receives incremental status updates.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A result describing the update outcome.</returns>
    public Task<Result<BackupResult>> UpdateAsync(
        string sourcePath,
        string destinationPath,
        string password,
        IProgress<BackupStatus> progress,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Restores files from a chunked backup, verifying integrity against the manifest.
    /// </summary>
    /// <param name="sourcePath">The directory containing the backup chunks and manifest.</param>
    /// <param name="destinationPath">The directory into which files are reconstructed.</param>
    /// <param name="password">The password the archive's keys are derived from.</param>
    /// <param name="progress">A sink that receives incremental status updates.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A result describing the restore outcome.</returns>
    public Task<Result<BackupResult>> RestoreAsync(
        string sourcePath,
        string destinationPath,
        string password,
        IProgress<BackupStatus> progress,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Verifies the integrity of a chunked backup without restoring any file: it decrypts the
    /// manifest, then decrypts, authenticates, and re-hashes every distinct chunk the files list, once
    /// each and pack by pack, reporting any file whose chunks are missing, corrupted, or do not match
    /// the manifest. A pack holding a damaged chunk is renamed, so the next update regenerates its
    /// chunks from the source.
    /// </summary>
    /// <param name="sourcePath">The directory containing the backup chunks and manifest.</param>
    /// <param name="password">The password the archive's keys are derived from.</param>
    /// <param name="progress">A sink that receives incremental status updates.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A result whose value reports how many files verified successfully and any integrity errors.</returns>
    public Task<Result<BackupResult>> VerifyAsync(
        string sourcePath,
        string password,
        IProgress<BackupStatus> progress,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Opens an existing backup and compares it with the source an update would read, without
    /// writing anything, so the files the update would remove can be confirmed first.
    /// </summary>
    /// <param name="sourcePath">The source directory the update would read.</param>
    /// <param name="backupPath">The directory containing the existing backup.</param>
    /// <param name="password">The password the archive's keys are derived from.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The comparison, or a failure when the backup cannot be opened.</returns>
    public Task<Result<BackupPreview>> PreviewUpdateAsync(
        string sourcePath,
        string backupPath,
        string password,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Opens an existing backup and reports what a restore would write, without writing anything.
    /// </summary>
    /// <param name="backupPath">The directory containing the existing backup.</param>
    /// <param name="password">The password the archive's keys are derived from.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The backup's contents summary, or a failure when it cannot be opened.</returns>
    public Task<Result<BackupPreview>> PreviewRestoreAsync(
        string backupPath,
        string password,
        CancellationToken cancellationToken
    );
}
