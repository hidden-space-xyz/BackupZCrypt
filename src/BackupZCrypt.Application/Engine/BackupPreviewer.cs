using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Engine;

/// <summary>
/// Compares what an update or restore is about to do with the backup it works on, without writing
/// anything, so its consequences can be confirmed first.
/// </summary>
/// <param name="backupOpener">The opener of the backup being previewed.</param>
/// <param name="directoryScanService">The service used to walk the source tree an update reads.</param>
internal sealed class BackupPreviewer(
    BackupOpener backupOpener,
    IDirectoryScanService directoryScanService
)
{
    /// <summary>
    /// Opens an existing backup and compares it with the source an update would read, without
    /// writing anything.
    /// </summary>
    /// <param name="sourcePath">The source directory the update would read.</param>
    /// <param name="backupPath">The directory containing the existing backup.</param>
    /// <param name="password">The password the backup was created with.</param>
    /// <param name="scope">The scope that keeps the walk of the source and the derived keys for the update that follows, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The comparison, or a failure when the backup cannot be opened.</returns>
    internal async Task<Result<BackupPreview>> PreviewUpdateAsync(
        string sourcePath,
        string backupPath,
        string password,
        OperationScope? scope,
        CancellationToken cancellationToken
    )
    {
        var (backup, openError) = await backupOpener.OpenAsync(
                backupPath,
                password,
                MessageCode.ManifestRequiredForUpdate,
                MessageCode.InvalidPassword,
                scope,
                cancellationToken
            )
            .ConfigureAwait(false);

        if (backup is null)
        {
            return Result<BackupPreview>.Failure(openError!);
        }

        using (backup)
        {
            var snapshot = scope is null
                ? await SourceScanner.ScanAsync(directoryScanService, sourcePath, cancellationToken).ConfigureAwait(false)
                : await scope.ScanSourceAsync(directoryScanService, sourcePath, cancellationToken).ConfigureAwait(false);

            if (snapshot is null)
            {
                return Result<BackupPreview>.Failure(MessageCode.SourcePathNotExist);
            }

            return Result<BackupPreview>.Success(
                CompareWithSource(backup.Manifest.Files, snapshot)
            );
        }
    }

    /// <summary>
    /// Compares the files a backup records with the source an update would read.
    /// </summary>
    /// <param name="recordedEntries">The entries of the backup's manifest.</param>
    /// <param name="snapshot">The walked source.</param>
    /// <returns>The comparison.</returns>
    private static BackupPreview CompareWithSource(
        IReadOnlyList<ChunkManifestFileEntry> recordedEntries,
        SourceSnapshot snapshot
    )
    {
        HashSet<string> sourcePaths = new(
            snapshot.Files.Select(static file => file.RelativePath),
            StringComparer.Ordinal
        );
        Dictionary<string, ChunkManifestFileEntry> recordedFiles = new(StringComparer.Ordinal);
        List<string> removedPaths = [];
        var matchedFiles = 0;

        foreach (var entry in recordedEntries)
        {
            recordedFiles[entry.OriginalPath] = entry;

            if (sourcePaths.Contains(entry.OriginalPath))
            {
                matchedFiles++;
            }
            else if (!snapshot.IsInsideInaccessibleDirectory(entry.OriginalPath))
            {
                removedPaths.Add(entry.OriginalPath);
            }
        }

        removedPaths.Sort(StringComparer.Ordinal);

        return new BackupPreview(
            recordedEntries.Count,
            recordedEntries.Sum(static entry => entry.TotalSize),
            matchedFiles,
            removedPaths,
            SumChangedBytes(snapshot.Files, recordedFiles)
        );
    }

    /// <summary>
    /// Adds up the sizes of the source files an update would read again because they are new or
    /// changed, saturating instead of overflowing.
    /// </summary>
    /// <remarks>
    /// The figure only feeds the free-space warning, so it is taken from the size and modification
    /// time the directory listing reported, without reading each file's metadata again.
    /// </remarks>
    /// <param name="sourceFiles">The files found in the source.</param>
    /// <param name="recordedFiles">The backup's entries, keyed by canonical path.</param>
    /// <returns>The total size in bytes of the files that would be read.</returns>
    private static long SumChangedBytes(
        IEnumerable<SourceFile> sourceFiles,
        Dictionary<string, ChunkManifestFileEntry> recordedFiles
    )
    {
        long total = 0;

        foreach (var file in sourceFiles)
        {
            var listed = new FileMetadata(file.Length, file.LastWriteTimeUtc, false, false, null);

            if (
                !recordedFiles.TryGetValue(file.RelativePath, out var recorded)
                || !ManifestEntries.IsUnchanged(recorded, listed)
            )
            {
                total = AddSaturating(total, Math.Max(file.Length, 0));
            }
        }

        return total;
    }

    /// <summary>
    /// Opens an existing backup and reports what a restore would write, without writing anything.
    /// </summary>
    /// <param name="backupPath">The directory containing the existing backup.</param>
    /// <param name="password">The password the backup was created with.</param>
    /// <param name="scope">The scope that keeps the derived keys for the restore that follows, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The backup's contents summary, or a failure when it cannot be opened.</returns>
    internal async Task<Result<BackupPreview>> PreviewRestoreAsync(
        string backupPath,
        string password,
        OperationScope? scope,
        CancellationToken cancellationToken
    )
    {
        var (backup, openError) = await backupOpener.OpenAsync(
                backupPath,
                password,
                MessageCode.ManifestRequiredForDecryption,
                MessageCode.InvalidPassword,
                scope,
                cancellationToken
            )
            .ConfigureAwait(false);

        if (backup is null)
        {
            return Result<BackupPreview>.Failure(openError!);
        }

        using (backup)
        {
            var files = backup.Manifest.Files;

            return Result<BackupPreview>.Success(
                new BackupPreview(files.Count, files.Sum(static file => file.TotalSize), files.Count, [], 0)
            );
        }
    }

    /// <summary>
    /// Adds a size to a running total, saturating at <see cref="long.MaxValue"/> instead of
    /// overflowing.
    /// </summary>
    /// <param name="total">The running total.</param>
    /// <param name="size">The non-negative size to add.</param>
    /// <returns>The new total.</returns>
    private static long AddSaturating(long total, long size)
    {
        return size > long.MaxValue - total ? long.MaxValue : total + size;
    }
}
