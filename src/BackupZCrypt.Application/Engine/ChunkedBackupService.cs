using BackupZCrypt.Application.Common;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Engine;

/// <summary>
/// The chunk-based backup engine behind <see cref="IChunkedBackupService"/>. Each operation is owned
/// by one part: <see cref="BackupWriter"/> creates and updates archives, <see cref="BackupRestorer"/>
/// restores and verifies them, and <see cref="BackupPreviewer"/> compares an update or restore with
/// the archive before it runs. <see cref="BackupOpener"/> opens the archive for all three, while
/// <see cref="ChunkStore"/> backs the writer and <see cref="ChunkReader"/> the restorer.
/// </summary>
/// <param name="writer">The part that creates and updates archives.</param>
/// <param name="restorer">The part that restores and verifies archives.</param>
/// <param name="previewer">The part that previews updates and restores.</param>
/// <param name="scope">
/// The scope every operation but a verification shares the walk of the source and the derived keys
/// through, or <see langword="null"/> for an engine whose operations each walk the source and derive
/// the keys themselves.
/// </param>
internal sealed class ChunkedBackupService(
    BackupWriter writer,
    BackupRestorer restorer,
    BackupPreviewer previewer,
    OperationScope? scope = null
) : IChunkedBackupService
{
    /// <inheritdoc/>
    public IChunkedBackupService WithScope(OperationScope operationScope)
    {
        ArgumentNullException.ThrowIfNull(operationScope);

        return new ChunkedBackupService(writer, restorer, previewer, operationScope);
    }

    /// <inheritdoc/>
    public Task<Result<BackupResult>> CreateAsync(
        string sourcePath,
        string destinationPath,
        string password,
        ManifestHeader algorithms,
        IProgress<BackupStatus> progress,
        CancellationToken cancellationToken
    )
    {
        return writer.CreateAsync(
            sourcePath,
            destinationPath,
            password,
            algorithms,
            progress,
            scope,
            cancellationToken
        );
    }

    /// <inheritdoc/>
    public Task<Result<BackupResult>> UpdateAsync(
        string sourcePath,
        string destinationPath,
        string password,
        IProgress<BackupStatus> progress,
        CancellationToken cancellationToken
    )
    {
        return writer.UpdateAsync(sourcePath, destinationPath, password, progress, scope, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<Result<BackupResult>> RestoreAsync(
        string sourcePath,
        string destinationPath,
        string password,
        IProgress<BackupStatus> progress,
        CancellationToken cancellationToken
    )
    {
        return restorer.RestoreAsync(sourcePath, destinationPath, password, progress, scope, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<Result<BackupResult>> VerifyAsync(
        string sourcePath,
        string password,
        IProgress<BackupStatus> progress,
        CancellationToken cancellationToken
    )
    {
        return restorer.VerifyAsync(sourcePath, password, progress, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<Result<BackupPreview>> PreviewUpdateAsync(
        string sourcePath,
        string backupPath,
        string password,
        CancellationToken cancellationToken
    )
    {
        return previewer.PreviewUpdateAsync(sourcePath, backupPath, password, scope, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<Result<BackupPreview>> PreviewRestoreAsync(
        string backupPath,
        string password,
        CancellationToken cancellationToken
    )
    {
        return previewer.PreviewRestoreAsync(backupPath, password, scope, cancellationToken);
    }
}
