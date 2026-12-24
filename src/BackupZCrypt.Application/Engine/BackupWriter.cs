using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;

using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Application.Manifest;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Engine;

/// <summary>
/// The write path of the backup engine: creates an archive from a source folder and updates an
/// existing one. Files are split into content-defined chunks that are deduplicated by content hash,
/// optionally compressed, individually encrypted with per-chunk nonces, and written in padded packs,
/// and the manifest that lists them is published only once every pack is durably on disk.
/// </summary>
/// <param name="cipherFactory">The factory of the key schedule and chunk cipher an archive is written with.</param>
/// <param name="fileOperationsService">The service used to write the packs of a run and to list the source and backup folders.</param>
/// <param name="directoryScanService">The service used to walk the source tree.</param>
/// <param name="fileMetadataService">The service used to read file metadata.</param>
/// <param name="manifestService">The service used to write the encrypted backup manifest.</param>
/// <param name="chunkStore">The chunk store the files are written into.</param>
/// <param name="backupOpener">The opener of the backup an update works on.</param>
internal sealed class BackupWriter(
    ArchiveCipherFactory cipherFactory,
    IFileOperationsService fileOperationsService,
    IDirectoryScanService directoryScanService,
    IFileMetadataService fileMetadataService,
    IManifestService manifestService,
    ChunkStore chunkStore,
    BackupOpener backupOpener
)
{
    /// <summary>
    /// Creates a new chunked backup, processing files in parallel, deduplicating chunks by content,
    /// and persisting an encrypted manifest.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An existing backup in the destination is replaced without ever being removed first: the new
    /// chunks are written to new packs under fresh random names, the manifest is swapped atomically
    /// only once every pack is on disk, and only then are the previous backup's packs pruned. A run
    /// that fails or is cancelled before that point deletes the packs it wrote and leaves the
    /// previous backup exactly as it was. A source folder that disappears while it is read, such as
    /// one on a disk that is unplugged, fails the run too, instead of replacing the previous backup
    /// with the few files read until then.
    /// </para>
    /// <para>
    /// Packs in a destination that holds no manifest, usually those of a run that crashed, belong to no
    /// backup that can be opened, so they are deleted before anything is written instead of taking up
    /// space the new backup may need. Which packs an existing manifest needs is only known with its
    /// password, so nothing next to one is deleted before the new manifest is published.
    /// </para>
    /// </remarks>
    /// <param name="sourcePath">The directory to back up.</param>
    /// <param name="destinationPath">The directory where the chunks directory and manifest are written.</param>
    /// <param name="password">The password the archive's keys are derived from.</param>
    /// <param name="algorithms">The cipher, key derivation function, and compression the archive is written with.</param>
    /// <param name="progress">A sink that receives incremental status updates.</param>
    /// <param name="scope">The scope whose walk of the source the run reuses, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A result describing the backup outcome, including any per-file errors.</returns>
    internal async Task<Result<BackupResult>> CreateAsync(
        string sourcePath,
        string destinationPath,
        string password,
        ManifestHeader algorithms,
        IProgress<BackupStatus> progress,
        OperationScope? scope,
        CancellationToken cancellationToken
    )
    {
        var stopwatch = Stopwatch.StartNew();

        var snapshot = await this.ScanSourceAsync(sourcePath, scope, cancellationToken).ConfigureAwait(false);

        if (snapshot is null)
        {
            return Result<BackupResult>.Failure(MessageCode.SourcePathNotExist);
        }

        if (snapshot.Files.Count is 0)
        {
            return Result<BackupResult>.Failure(
                [new LocalizableMessage(MessageCode.NoFilesInSourceDirectory), .. snapshot.Errors]
            );
        }

        var chunksDir = await chunkStore.PrepareChunksDirectoryAsync(destinationPath, cancellationToken)
            .ConfigureAwait(false);

        if (this.HoldsNoManifest(destinationPath))
        {
            _ = await chunkStore.TryPruneBackupAsync(destinationPath, chunksDir, [], cancellationToken)
                .ConfigureAwait(false);
        }

        byte[]? masterSalt = null;
        using var context = new ChunkWriteContext(
            EngineLimits.CreateChunkBudget(),
            new PackWriter(fileOperationsService, chunksDir)
        );
        var committed = false;

        try
        {
            masterSalt = ArchiveKeys.GenerateMasterSalt();
            using var keys = cipherFactory.DeriveKeys(
                password,
                masterSalt,
                algorithms.KeyDerivationAlgorithm,
                algorithms.KeyDerivationParameters,
                algorithms.EncryptionAlgorithm
            );

            var cipher = cipherFactory.CreateChunkCipher(keys, algorithms.EncryptionAlgorithm);

            List<ChunkWorkItem> workItems = [.. snapshot.Files.Select(static f => new ChunkWorkItem(f, null, f.Length))];

            var tracker = new ProgressTracker(
                progress,
                stopwatch,
                workItems.Count,
                snapshot.TotalLength
            );
            tracker.ReportStart();

            var run = await this.ChunkFilesAsync(
                    workItems,
                    sourcePath,
                    new ChunkTarget(
                        chunksDir,
                        cipher,
                        algorithms.Compression,
                        new ConcurrentDictionary<ChunkHash, Lazy<Task<ChunkManifestChunkRef>>>()
                    ),
                    context,
                    tracker,
                    cancellationToken
                )
                .ConfigureAwait(false);

            if (run.FatalError is not null)
            {
                return Result<BackupResult>.Failure(run.FatalError);
            }

            List<LocalizableMessage> errors = [.. snapshot.Errors, .. run.Errors];

            if (run.Entries.Count is 0)
            {
                return Result<BackupResult>.Failure(
                    [new LocalizableMessage(MessageCode.AllFilesFailed), .. errors]
                );
            }

            var manifestData = new ChunkManifestData(
                algorithms,
                masterSalt,
                [.. run.Entries.OrderBy(static f => f.OriginalPath, StringComparer.Ordinal)],
                MergeDirectories(snapshot, null, run.Entries, FailedPaths(run))
            );

            ManifestEntries.Validate(manifestData.Files);

            await context.Packs.CompleteAsync(cancellationToken).ConfigureAwait(false);

            var manifestErrors = await manifestService
                .SaveChunkManifestAsync(
                    manifestData,
                    destinationPath,
                    keys.ManifestEncryptionKey,
                    cancellationToken
                )
                .ConfigureAwait(false);

            if (manifestErrors.Count > 0)
            {
                return Result<BackupResult>.Failure([.. manifestErrors, .. errors]);
            }

            committed = true;

            _ = await chunkStore.TryPruneBackupAsync(
                    destinationPath,
                    chunksDir,
                    manifestData.Files.SelectMany(static f => f.Chunks).Select(static c => c.Pack),
                    CancellationToken.None
                )
                .ConfigureAwait(false);

            stopwatch.Stop();

            return Result<BackupResult>.Success(
                new BackupResult(
                    stopwatch.Elapsed,
                    run.Entries.Sum(static e => e.TotalSize),
                    run.Entries.Count,
                    workItems.Count + snapshot.Collisions.Count + snapshot.UnsupportedNames.Count,
                    errors,
                    snapshot.LinksWarning is { } linksWarning ? [linksWarning] : null
                )
            );
        }
        finally
        {
            if (!committed)
            {
                await chunkStore.DeleteWrittenPacksAsync(context, chunksDir).ConfigureAwait(false);
            }

            if (masterSalt is not null)
            {
                CryptographicOperations.ZeroMemory(masterSalt);
            }
        }
    }

    /// <summary>
    /// Updates an existing chunked backup by re-chunking only the files that are new or whose size or
    /// modification time changed, rewriting the manifest, and pruning packs no longer referenced once
    /// the manifest is saved. The encryption, key derivation, and compression settings are taken from
    /// the existing backup.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An update reuses the algorithms the archive was written with, which is why it takes none: a
    /// different key derivation function produces a different master key and the archive stops
    /// opening.
    /// </para>
    /// <para>
    /// A file whose size and modification time match the manifest, and whose chunks are all present,
    /// is carried over without being read. Every other file is chunked again; chunks the backup
    /// already holds deduplicate against it, so an unchanged file whose time merely moved writes
    /// nothing. A file that fails to read keeps its previous entry, and so does every recorded file
    /// below a folder that could not be read or whose name keeps it from being read, so a transient access
    /// problem never removes data from the backup. A file the source no longer holds keeps its entry too
    /// while a new file of the same size and modification time fails to read, because that is what a
    /// renamed file looks like.
    /// </para>
    /// <para>
    /// A source folder that disappears while it is read, such as one on a disk that is unplugged, fails
    /// the run and leaves the backup as it was: what is missing from a folder that is gone says nothing
    /// about what the user deleted.
    /// </para>
    /// <para>
    /// Packs the manifest being updated does not reference, such as those of a run that crashed, are
    /// pruned before anything is written, so they never take up space the update needs.
    /// </para>
    /// <para>
    /// Chunks of removed or changed files stay in their packs as dead bytes until the pack holds no
    /// live chunk and is pruned, or until too much of the backup is dead and the update rewrites the
    /// most wasteful packs, as <see cref="ChunkStore.RepackAsync"/> describes. Those are written once
    /// every pack of the update's own is on disk, and a failure to write them, usually because the disk
    /// is full, only leaves the backup as wasteful as it was: the update is published without them, and
    /// pruning then frees the packs that hold no live chunk.
    /// </para>
    /// </remarks>
    /// <param name="sourcePath">The source directory whose current state is compared against the backup.</param>
    /// <param name="destinationPath">The directory containing the existing backup to update.</param>
    /// <param name="password">The password the archive's keys are derived from.</param>
    /// <param name="progress">A sink that receives incremental status updates.</param>
    /// <param name="scope">The scope whose walk of the source and derived keys the run reuses, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A result describing the update outcome, including any per-file errors.</returns>
    internal async Task<Result<BackupResult>> UpdateAsync(
        string sourcePath,
        string destinationPath,
        string password,
        IProgress<BackupStatus> progress,
        OperationScope? scope,
        CancellationToken cancellationToken
    )
    {
        var stopwatch = Stopwatch.StartNew();

        var (backup, openError) = await backupOpener.OpenAsync(
                destinationPath,
                password,
                MessageCode.ManifestRequiredForUpdate,
                MessageCode.InvalidPassword,
                scope,
                cancellationToken
            )
            .ConfigureAwait(false);

        if (backup is null)
        {
            return Result<BackupResult>.Failure(openError!);
        }

        using (backup)
        {
            return await this.UpdateOpenedBackupAsync(
                    sourcePath,
                    destinationPath,
                    backup,
                    progress,
                    stopwatch,
                    scope,
                    cancellationToken
                )
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Runs an update against a backup whose manifest has already been opened.
    /// </summary>
    /// <param name="sourcePath">The source directory whose current state is compared against the backup.</param>
    /// <param name="destinationPath">The directory containing the existing backup to update.</param>
    /// <param name="backup">The opened backup, whose keys stay owned by the caller.</param>
    /// <param name="progress">A sink that receives incremental status updates.</param>
    /// <param name="stopwatch">The running timer of the operation.</param>
    /// <param name="scope">The scope whose walk of the source the run reuses, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A result describing the update outcome, including any per-file errors.</returns>
    private async Task<Result<BackupResult>> UpdateOpenedBackupAsync(
        string sourcePath,
        string destinationPath,
        OpenedBackup backup,
        IProgress<BackupStatus> progress,
        Stopwatch stopwatch,
        OperationScope? scope,
        CancellationToken cancellationToken
    )
    {
        var snapshot = await this.ScanSourceAsync(sourcePath, scope, cancellationToken).ConfigureAwait(false);

        if (snapshot is null || (snapshot.InaccessibleDirectories.Count > 0 && !this.HoldsAnyEntry(sourcePath)))
        {
            return Result<BackupResult>.Failure(MessageCode.SourcePathNotExist);
        }

        var existingManifest = backup.Manifest;
        var keys = backup.Keys;
        var cipher = cipherFactory.CreateChunkCipher(keys, backup.Preamble.Algorithm);

        var chunksDir = await chunkStore.PrepareChunksDirectoryAsync(destinationPath, cancellationToken)
            .ConfigureAwait(false);

        ManifestEntries.Validate(existingManifest.Files);

        var previousPacks = existingManifest.Files
            .SelectMany(static f => f.Chunks)
            .Select(static c => c.Pack)
            .ToHashSet(StringComparer.Ordinal);

        _ = await chunkStore.TryPruneBackupAsync(destinationPath, chunksDir, previousPacks, cancellationToken)
            .ConfigureAwait(false);

        var existingFileIndex = new Dictionary<string, ChunkManifestFileEntry>(StringComparer.Ordinal);
        foreach (var entry in existingManifest.Files)
        {
            existingFileIndex[entry.OriginalPath] = entry;
        }

        var storedChunks = ChunkStore.BuildStoredChunkCache(existingManifest.Files);
        chunkStore.RemoveUnavailableStoredChunks(
            storedChunks,
            existingManifest.Files,
            chunksDir,
            cipher
        );

        var plan = await this.PlanUpdateAsync(snapshot, existingFileIndex, storedChunks, cancellationToken)
            .ConfigureAwait(false);
        var target = new ChunkTarget(chunksDir, cipher, existingManifest.Header.Compression, storedChunks);

        using var context = new ChunkWriteContext(
            EngineLimits.CreateChunkBudget(),
            new PackWriter(fileOperationsService, chunksDir)
        );
        using var repackContext = new ChunkWriteContext(
            EngineLimits.CreateChunkBudget(),
            new PackWriter(fileOperationsService, chunksDir)
        );
        var committed = false;

        try
        {
            var tracker = new ProgressTracker(
                progress,
                stopwatch,
                plan.WorkItems.Count,
                plan.WorkItems.Sum(static w => w.Size)
            );
            tracker.ReportStart();

            var run = await this.ChunkFilesAsync(
                    plan.WorkItems,
                    sourcePath,
                    target,
                    context,
                    tracker,
                    cancellationToken
                )
                .ConfigureAwait(false);

            if (run.FatalError is not null)
            {
                return Result<BackupResult>.Failure(run.FatalError);
            }

            await context.Packs.CompleteAsync(cancellationToken).ConfigureAwait(false);

            var unreadRenames = FindUnreadRenames(plan.Removed, run.FailedItems);

            IReadOnlyList<ChunkManifestFileEntry> entries =
            [
                .. plan.CarriedOver
                    .Concat(unreadRenames)
                    .Concat(run.Entries)
                    .Concat(
                        run.FailedItems
                            .Where(static item => item.PreviousEntry is not null)
                            .Select(static item => item.PreviousEntry!)
                    )
                    .Select(entry => ChunkStore.WithStoredLocations(entry, storedChunks))
                    .OrderBy(static e => e.OriginalPath, StringComparer.Ordinal),
            ];

            try
            {
                var repacked = await chunkStore
                    .RepackAsync(entries, previousPacks, target, repackContext.Packs, cancellationToken)
                    .ConfigureAwait(false);
                await repackContext.Packs.CompleteAsync(cancellationToken).ConfigureAwait(false);
                entries = repacked;
            }
            catch (InvalidOperationException)
            {
                await chunkStore.DeleteWrittenPacksAsync(repackContext, chunksDir).ConfigureAwait(false);
            }

            var newManifest = new ChunkManifestData(
                new ManifestHeader(
                    backup.Preamble.Algorithm,
                    backup.Preamble.KeyDerivation,
                    backup.Preamble.KeyDerivationParameters,
                    existingManifest.Header.Compression
                ),
                existingManifest.MasterSalt,
                entries,
                MergeDirectories(snapshot, existingManifest.Directories, entries, FailedPaths(run))
            );
            ManifestEntries.Validate(newManifest.Files);

            var manifestErrors = await manifestService
                .SaveChunkManifestAsync(
                    newManifest,
                    destinationPath,
                    keys.ManifestEncryptionKey,
                    cancellationToken
                )
                .ConfigureAwait(false);

            List<LocalizableMessage> errors = [.. snapshot.Errors, .. run.Errors];

            if (manifestErrors.Count > 0)
            {
                return Result<BackupResult>.Failure([.. manifestErrors, .. errors]);
            }

            committed = true;

            _ = await chunkStore.TryPruneBackupAsync(
                    destinationPath,
                    chunksDir,
                    entries.SelectMany(static f => f.Chunks).Select(static c => c.Pack),
                    CancellationToken.None
                )
                .ConfigureAwait(false);

            stopwatch.Stop();

            return Result<BackupResult>.Success(
                new BackupResult(
                    stopwatch.Elapsed,
                    run.Entries.Sum(static e => e.TotalSize),
                    run.Entries.Count,
                    plan.WorkItems.Count + snapshot.Collisions.Count + snapshot.UnsupportedNames.Count,
                    errors,
                    snapshot.LinksWarning is { } linksWarning ? [linksWarning] : null,
                    new UpdateSummary(plan.CarriedOver.Count, plan.Removed.Count - unreadRenames.Count)
                )
            );
        }
        finally
        {
            if (!committed)
            {
                await chunkStore.DeleteWrittenPacksAsync(repackContext, chunksDir).ConfigureAwait(false);
                await chunkStore.DeleteWrittenPacksAsync(context, chunksDir).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Walks the source, or takes the walk an earlier step of the same operation already made.
    /// </summary>
    /// <param name="sourcePath">The normalized source folder.</param>
    /// <param name="scope">The scope of the operation, or <see langword="null"/> to walk the source.</param>
    /// <param name="cancellationToken">A token to cancel the walk.</param>
    /// <returns>The walk, or <see langword="null"/> when the source folder does not exist.</returns>
    private Task<SourceSnapshot?> ScanSourceAsync(
        string sourcePath,
        OperationScope? scope,
        CancellationToken cancellationToken
    )
    {
        return scope is null
            ? SourceScanner.ScanAsync(directoryScanService, sourcePath, cancellationToken)
            : scope.ScanSourceAsync(directoryScanService, sourcePath, cancellationToken);
    }

    /// <summary>
    /// Determines whether a backup folder is known to hold no manifest, in which case none of its packs
    /// belongs to a backup that can be opened.
    /// </summary>
    /// <remarks>
    /// Only a complete listing proves that a manifest is absent. Looking for the file reports it as
    /// absent when it cannot be reached either, so it is not used here, and a folder that cannot be
    /// listed is taken to hold one.
    /// </remarks>
    /// <param name="destinationPath">The backup folder.</param>
    /// <returns><see langword="true"/> when the folder was listed and holds no manifest.</returns>
    private bool HoldsNoManifest(string destinationPath)
    {
        try
        {
            return !fileOperationsService
                .GetDirectoryEntryNames(destinationPath)
                .Contains(BackupConstants.ManifestFileName, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Splits the source into the manifest entries an update carries over unchanged and the files it
    /// has to chunk again, and gathers the recorded files the source no longer holds.
    /// </summary>
    /// <remarks>
    /// The metadata of up to <see cref="EngineLimits.MaximumConcurrentFiles"/> files is read at once,
    /// because each lookup waits for the disk or the network. What to do with each file is decided
    /// afterwards, in the order of the snapshot, so the plan does not depend on which lookup finished
    /// first.
    /// </remarks>
    /// <param name="snapshot">The walked source.</param>
    /// <param name="existingFileIndex">The entries of the manifest being updated, keyed by canonical path.</param>
    /// <param name="storedChunks">The cache of stored chunks that are safe to reuse.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The update plan.</returns>
    private async Task<UpdatePlan> PlanUpdateAsync(
        SourceSnapshot snapshot,
        Dictionary<string, ChunkManifestFileEntry> existingFileIndex,
        ConcurrentDictionary<ChunkHash, Lazy<Task<ChunkManifestChunkRef>>> storedChunks,
        CancellationToken cancellationToken
    )
    {
        var fileMetadata = new FileMetadata?[snapshot.Files.Count];

        await Parallel
            .ForEachAsync(
                Enumerable.Range(0, snapshot.Files.Count),
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = EngineLimits.MaximumConcurrentFiles,
                    CancellationToken = cancellationToken,
                },
                (index, _) =>
                {
                    try
                    {
                        fileMetadata[index] = fileMetadataService.GetFileMetadata(snapshot.Files[index].FullPath);
                    }
                    catch (Exception exception) when (FileFailures.IsConfinedToOneFile(exception))
                    {
                        fileMetadata[index] = null;
                    }

                    return ValueTask.CompletedTask;
                }
            )
            .ConfigureAwait(false);

        List<ChunkManifestFileEntry> carriedOver = [];
        List<ChunkWorkItem> workItems = [];
        var seen = new HashSet<string>(StringComparer.Ordinal);

        for (var index = 0; index < snapshot.Files.Count; index++)
        {
            var file = snapshot.Files[index];
            var metadata = fileMetadata[index];
            _ = seen.Add(file.RelativePath);
            _ = existingFileIndex.TryGetValue(file.RelativePath, out var existing);

            if (
                existing is not null
                && metadata is not null
                && ManifestEntries.IsUnchanged(existing, metadata)
                && existing.Chunks.All(chunk => storedChunks.ContainsKey(chunk.Hash))
            )
            {
                carriedOver.Add(ManifestEntries.WithMetadata(existing, metadata));
                continue;
            }

            workItems.Add(new ChunkWorkItem(file, existing, metadata?.Size ?? existing?.TotalSize ?? 0, metadata));
        }

        List<ChunkManifestFileEntry> removed = [];
        foreach (var (path, entry) in existingFileIndex)
        {
            if (seen.Contains(path))
            {
                continue;
            }

            if (snapshot.MayStillExist(path))
            {
                carriedOver.Add(entry);
                continue;
            }

            removed.Add(entry);
        }

        return new UpdatePlan(carriedOver, workItems, removed);
    }

    /// <summary>
    /// Finds the recorded files an update keeps although the source no longer holds them, because a new
    /// file that could not be read has the same size and modification time.
    /// </summary>
    /// <remarks>
    /// Renaming a file or a folder above it changes neither, so the new file is most likely the recorded
    /// one under another name, and removing the entry would leave the backup without either of them.
    /// </remarks>
    /// <param name="removed">The recorded files the source no longer holds.</param>
    /// <param name="failedItems">The files that could not be backed up.</param>
    /// <returns>The entries to keep.</returns>
    private static List<ChunkManifestFileEntry> FindUnreadRenames(
        List<ChunkManifestFileEntry> removed,
        List<ChunkWorkItem> failedItems
    )
    {
        HashSet<(long Size, DateTime LastWriteTimeUtc)> unread =
        [
            .. failedItems
                .Where(static item => item.PreviousEntry is null)
                .Select(static item =>
                    (
                        item.Metadata?.Size ?? item.File.Length,
                        (item.Metadata?.LastWriteTimeUtc ?? item.File.LastWriteTimeUtc).ToUniversalTime()
                    )
                ),
        ];

        return [.. removed.Where(entry => unread.Contains((entry.TotalSize, entry.LastWriteTimeUtc.ToUniversalTime())))];
    }

    /// <summary>
    /// Builds the folder list of a manifest: the empty folders found in the source and the ones something
    /// was left out of, plus, in an update, the recorded ones below a folder that could not be read, minus
    /// any that restoring a file or another folder of the list creates anyway.
    /// </summary>
    /// <remarks>
    /// Restoring a file or folder creates every folder above it, so the folders above every entry and
    /// candidate are gathered once and each candidate is looked up among them, which keeps the merge
    /// linear in the number of entries however many empty folders the source has.
    /// </remarks>
    /// <param name="snapshot">The walked source.</param>
    /// <param name="previousDirectories">The folders the previous manifest recorded, if any.</param>
    /// <param name="entries">The file entries of the new manifest.</param>
    /// <param name="failedPaths">The canonical paths of the files that could not be backed up.</param>
    /// <returns>The folders to record.</returns>
    internal static List<string> MergeDirectories(
        SourceSnapshot snapshot,
        IReadOnlyList<string>? previousDirectories,
        IReadOnlyList<ChunkManifestFileEntry> entries,
        IEnumerable<string> failedPaths
    )
    {
        var directories = new HashSet<string>(snapshot.EmptyDirectories, StringComparer.Ordinal);
        directories.UnionWith(snapshot.IncompleteDirectories);
        directories.UnionWith(FoldersAbove(failedPaths));
        directories.UnionWith((previousDirectories ?? []).Where(snapshot.IsInsideInaccessibleDirectory));

        if (directories.Count is 0)
        {
            return [];
        }

        var created = FoldersAbove(entries.Select(static entry => entry.OriginalPath).Concat(directories));
        _ = directories.RemoveWhere(created.Contains);

        return [.. directories.Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// Lists the files a run could not back up.
    /// </summary>
    /// <param name="run">The outcome of the run.</param>
    /// <returns>The canonical paths of the files.</returns>
    private static IEnumerable<string> FailedPaths(ChunkRunOutcome run)
    {
        return run.FailedItems.Select(static item => item.File.RelativePath);
    }

    /// <summary>
    /// Gathers every folder that holds at least one of the given files and folders, at any depth.
    /// </summary>
    /// <remarks>
    /// The folders of a path are added from the deepest up, and the walk up stops at the first
    /// folder already gathered, because every folder above it was gathered with it.
    /// </remarks>
    /// <param name="paths">The canonical paths, which use <c>/</c> as the separator.</param>
    /// <returns>The folders above the paths.</returns>
    private static HashSet<string> FoldersAbove(IEnumerable<string> paths)
    {
        var folders = new HashSet<string>(StringComparer.Ordinal);

        foreach (var path in paths)
        {
            for (var end = path.LastIndexOf('/'); end > 0; end = path.LastIndexOf('/', end - 1))
            {
                if (!folders.Add(path[..end]))
                {
                    break;
                }
            }
        }

        return folders;
    }

    /// <summary>
    /// Chunks, encrypts, and stores a list of files in parallel.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Up to <see cref="EngineLimits.MaximumConcurrentFiles"/> files are processed at once, so a
    /// folder of small files keeps the disk busy instead of waiting on one file at a time. Each file
    /// first takes room for its read window in a budget of <see cref="EngineLimits.FileWindowBudget"/>
    /// bytes, so only a few large files, each holding a full window, are read at once, while small
    /// files, whose windows are small, run alongside them.
    /// </para>
    /// <para>
    /// A failure confined to one file is collected and the run continues; anything else latches the
    /// first fatal error and cancels the remaining workers through a token linked to the caller's,
    /// so the caller can abandon the run without touching the manifest.
    /// </para>
    /// <para>
    /// A failed read is also fatal when the source folder is no longer there: the files left would fail
    /// one by one, and the previous backup would be replaced with those read before.
    /// </para>
    /// </remarks>
    /// <param name="workItems">The files to capture.</param>
    /// <param name="sourcePath">The source folder, whose disappearance stops the run.</param>
    /// <param name="target">The chunks directory, cipher, and deduplication cache of the run.</param>
    /// <param name="context">The run's chunk budget and pack writer.</param>
    /// <param name="tracker">The progress tracker of the run.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The entries produced, the files that failed, and the first fatal error if one occurred.</returns>
    private async Task<ChunkRunOutcome> ChunkFilesAsync(
        IReadOnlyList<ChunkWorkItem> workItems,
        string sourcePath,
        ChunkTarget target,
        ChunkWriteContext context,
        ProgressTracker tracker,
        CancellationToken cancellationToken
    )
    {
        var entries = new ChunkManifestFileEntry?[workItems.Count];
        var failures = new LocalizableMessage?[workItems.Count];
        LocalizableMessage? fatalError = null;

        if (workItems.Count is 0)
        {
            return new ChunkRunOutcome([], [], [], null);
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var windows = new MemoryBudget(EngineLimits.FileWindowBudget, EngineLimits.MaximumConcurrentFiles);

        try
        {
            await Parallel
                .ForEachAsync(
                    Enumerable.Range(0, workItems.Count),
                    new ParallelOptions
                    {
                        MaxDegreeOfParallelism = EngineLimits.MaximumConcurrentFiles,
                        CancellationToken = linkedCts.Token,
                    },
                    async (index, token) =>
                    {
                        var item = workItems[index];
                        var window = FileParallelismPolicy.FileWindowSize(item.Size);

                        await windows.AcquireAsync(window, token).ConfigureAwait(false);

                        try
                        {
                            var metadata = item.Metadata ?? fileMetadataService.GetFileMetadata(item.File.FullPath);

                            entries[index] = await chunkStore.ChunkAndEncryptFileAsync(
                                    item.File.FullPath,
                                    item.File.RelativePath,
                                    metadata,
                                    target,
                                    context,
                                    tracker,
                                    token
                                )
                                .ConfigureAwait(false);
                            tracker.CompleteFile();
                        }
                        catch (Exception ex) when (FileFailures.IsConfinedToOneFile(ex))
                        {
                            var reason = FailureReason.From(ex);

                            if (
                                ex is IOException
                                && reason.Code is not MessageCode.ReasonFileInUse
                                && !this.HoldsAnyEntry(sourcePath)
                            )
                            {
                                _ = Interlocked.CompareExchange(
                                    ref fatalError,
                                    new LocalizableMessage(MessageCode.SourcePathNotExist),
                                    null
                                );
                                await linkedCts.CancelAsync().ConfigureAwait(false);
                                return;
                            }

                            failures[index] = new LocalizableMessage(
                                MessageCode.FileBackupErrorFormat,
                                item.File.DisplayPath,
                                reason
                            );
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            _ = Interlocked.CompareExchange(
                                ref fatalError,
                                new LocalizableMessage(MessageCode.UnexpectedErrorFormat, ex.Message),
                                null
                            );
                            await linkedCts.CancelAsync().ConfigureAwait(false);
                        }
                        finally
                        {
                            windows.Release(window);
                        }
                    }
                )
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (fatalError is not null)
        {
            return new ChunkRunOutcome([], [], [], fatalError);
        }

        List<ChunkManifestFileEntry> produced = [];
        List<LocalizableMessage> errors = [];
        List<ChunkWorkItem> failedItems = [];

        for (var index = 0; index < workItems.Count; index++)
        {
            if (entries[index] is { } entry)
            {
                produced.Add(entry);
            }
            else if (failures[index] is { } failure)
            {
                errors.Add(failure);
                failedItems.Add(workItems[index]);
            }
        }

        return new ChunkRunOutcome(produced, errors, failedItems, null);
    }

    /// <summary>
    /// Determines whether a folder can be listed and holds at least one entry.
    /// </summary>
    /// <remarks>
    /// The folder is listed rather than probed, because the mount point of a disk that is gone still
    /// exists on Unix, but holds nothing.
    /// </remarks>
    /// <param name="directoryPath">The folder to list.</param>
    /// <returns><see langword="true"/> when the folder holds something.</returns>
    private bool HoldsAnyEntry(string directoryPath)
    {
        try
        {
            return fileOperationsService.GetDirectoryEntryNames(directoryPath).Count > 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// One file a create or update has to chunk.
    /// </summary>
    /// <param name="File">The source file.</param>
    /// <param name="PreviousEntry">The file's entry in the backup being updated, or <see langword="null"/>.</param>
    /// <param name="Size">The file size used for progress reporting and to size its read window.</param>
    /// <param name="Metadata">
    /// The file's metadata as an update read it while planning, recorded in its entry instead of being
    /// read again, or <see langword="null"/> to read it right before the file is.
    /// </param>
    private sealed record class ChunkWorkItem(
        SourceFile File,
        ChunkManifestFileEntry? PreviousEntry,
        long Size,
        FileMetadata? Metadata = null
    );

    /// <summary>
    /// What an update does with each file.
    /// </summary>
    /// <param name="CarriedOver">The entries kept without reading their files.</param>
    /// <param name="WorkItems">The files to chunk again.</param>
    /// <param name="Removed">The recorded files the source no longer holds.</param>
    private sealed record class UpdatePlan(
        List<ChunkManifestFileEntry> CarriedOver,
        List<ChunkWorkItem> WorkItems,
        List<ChunkManifestFileEntry> Removed
    );

    /// <summary>
    /// The outcome of chunking a list of files.
    /// </summary>
    /// <param name="Entries">The entries produced, in work-list order.</param>
    /// <param name="Errors">The per-file errors, in work-list order.</param>
    /// <param name="FailedItems">The work items that failed.</param>
    /// <param name="FatalError">The first error that stopped the run, if any.</param>
    private sealed record class ChunkRunOutcome(
        List<ChunkManifestFileEntry> Entries,
        List<LocalizableMessage> Errors,
        List<ChunkWorkItem> FailedItems,
        LocalizableMessage? FatalError
    );
}
