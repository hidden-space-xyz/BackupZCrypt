using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;

using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Engine;

/// <summary>
/// The read path of the backup engine: restores an archive into a folder and verifies it without
/// restoring any file, decrypting chunks in parallel and checking every chunk against the manifest.
/// </summary>
/// <param name="cipherFactory">The factory of the chunk cipher an archive is read with.</param>
/// <param name="fileOperationsService">The service used to read chunks and write restored files.</param>
/// <param name="fileMetadataService">The service used to restore file metadata.</param>
/// <param name="backupOpener">The opener of the backup being read.</param>
internal sealed class BackupRestorer(
    ArchiveCipherFactory cipherFactory,
    IFileOperationsService fileOperationsService,
    IFileMetadataService fileMetadataService,
    BackupOpener backupOpener
)
{
    /// <summary>
    /// Restores files from a chunked backup, decrypting and reassembling chunks in parallel and
    /// verifying every chunk's size and hash against the manifest before it is written.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The destination folder is created only once the manifest has been opened, so a wrong password
    /// leaves nothing behind. Each entry is checked against the running system before anything is
    /// written: a name the system cannot create, a name that clashes with another restored file on a
    /// system that ignores letter case, or a target inside the backup folder itself is reported for
    /// that file while every other file is still restored.
    /// </para>
    /// <para>
    /// Up to <see cref="EngineLimits.MaximumConcurrentFiles"/> files are restored at once, so a folder
    /// of small files keeps the disk busy while each one is created, written, and renamed, and the
    /// chunks of every file are read and decrypted ahead of the one being written, within a budget
    /// all files share, so even a single large file uses every processor.
    /// </para>
    /// <para>
    /// Only a file that replaces an existing one is flushed to the storage device before it is put in
    /// place. Flushing every new file would dominate the restore of many small ones, and one a power
    /// loss leaves empty can be restored again from the backup.
    /// </para>
    /// <para>
    /// A backup does not record the permissions of folders, so every folder the restore creates can be
    /// opened only by its owner: a file that was private because of the folder it was in stays private.
    /// A folder that already exists keeps its permissions, and the request validation warns before the
    /// restore starts when other users can open the destination.
    /// </para>
    /// </remarks>
    /// <param name="sourcePath">The directory containing the backup chunks and manifest.</param>
    /// <param name="destinationPath">The directory into which files are reconstructed.</param>
    /// <param name="password">The password the archive's keys are derived from.</param>
    /// <param name="progress">A sink that receives incremental status updates.</param>
    /// <param name="scope">The scope whose derived keys the restore reuses, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A result describing the restore outcome; a wrong password surfaces as a failure result.</returns>
    internal async Task<Result<BackupResult>> RestoreAsync(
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
                sourcePath,
                password,
                MessageCode.ManifestRequiredForDecryption,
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
            var manifest = backup.Manifest;
            using var reader = this.CreateChunkReader(backup, sourcePath);
            var budget = EngineLimits.CreateChunkBudget();
            var readyFolders = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);

            ManifestEntries.Validate(manifest.Files);

            ConcurrentBag<LocalizableMessage> errors = [];
            var plan = PlanRestore(manifest, sourcePath, destinationPath, errors);

            await fileOperationsService
                .CreatePrivateDirectoryAsync(destinationPath, cancellationToken)
                .ConfigureAwait(false);

            await this.RestoreDirectoriesAsync(
                    manifest.Directories,
                    sourcePath,
                    destinationPath,
                    errors,
                    cancellationToken
                )
                .ConfigureAwait(false);

            var totalFiles = manifest.Files.Count;
            var tracker = new ProgressTracker(
                progress,
                stopwatch,
                totalFiles,
                plan.Sum(static item => item.Entry.TotalSize)
            );
            tracker.ReportStart();

            long restoredBytes = 0;
            var processedFiles = 0;
            LocalizableMessage? fatalError = null;

            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            try
            {
                await Parallel
                    .ForEachAsync(
                        plan,
                        new ParallelOptions
                        {
                            MaxDegreeOfParallelism = EngineLimits.MaximumConcurrentFiles,
                            CancellationToken = linkedCts.Token,
                        },
                        async (item, token) =>
                        {
                            try
                            {
                                await this.RestoreFileFromChunksAsync(
                                        item.Entry,
                                        item.TargetPath,
                                        destinationPath,
                                        readyFolders,
                                        reader,
                                        budget,
                                        tracker,
                                        token
                                    )
                                    .ConfigureAwait(false);

                                _ = Interlocked.Increment(ref processedFiles);
                                _ = Interlocked.Add(ref restoredBytes, item.Entry.TotalSize);
                                tracker.CompleteFile();
                            }
                            catch (Exception ex)
                                when (ex is CryptographicException || FileFailures.IsConfinedToOneFile(ex))
                            {
                                errors.Add(
                                    new LocalizableMessage(
                                        MessageCode.DecryptionErrorFormat,
                                        item.Entry.OriginalPath,
                                        FailureReason.From(ex)
                                    )
                                );
                            }
                            catch (Exception ex) when (ex is not OperationCanceledException)
                            {
                                _ = Interlocked.CompareExchange(
                                    ref fatalError,
                                    new LocalizableMessage(
                                        MessageCode.UnexpectedErrorFormat,
                                        ex.Message
                                    ),
                                    null
                                );
                                await linkedCts.CancelAsync().ConfigureAwait(false);
                            }
                        }
                    )
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (fatalError is not null)
            {
                return Result<BackupResult>.Failure(fatalError);
            }

            var errorList = OrderMessages(errors);
            stopwatch.Stop();

            return errorList.Count > 0 && processedFiles is 0
                ? Result<BackupResult>.Failure(
                    [new LocalizableMessage(MessageCode.AllFilesFailed), .. errorList]
                )
                : Result<BackupResult>.Success(
                    new BackupResult(
                        stopwatch.Elapsed,
                        restoredBytes,
                        processedFiles,
                        totalFiles,
                        errors: errorList
                    )
                );
        }
    }

    /// <summary>
    /// Verifies the integrity of a chunked backup without restoring any file. After the manifest is
    /// decrypted (a wrong password surfaces as a failure), every distinct chunk the manifest
    /// references is read once, pack by pack, and decrypted, authenticated, decompressed, and
    /// re-hashed against the manifest, with the plaintext wiped. A file whose chunks are missing,
    /// corrupted, or do not match the manifest is reported rather than aborting the run, so the
    /// result reports every affected file.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A chunk shared by several files is checked once, and each pack is opened once and read in
    /// order, with packs checked in parallel within the chunk budget, which is the same check as
    /// reading every file through, as <see cref="VerificationPlan"/> explains, at a fraction of the
    /// reads.
    /// </para>
    /// <para>
    /// A pack holding a chunk whose stored bytes are unusable, such as content that fails
    /// authentication or a chunk past the end of a truncated pack, is renamed with the
    /// <see cref="BackupConstants.QuarantineExtension"/> extension once the run has finished. The next
    /// update then regenerates every chunk of that pack from the source, while restore and verify keep
    /// reading its undamaged chunks from the renamed file until that update no longer needs it and
    /// prunes it. Nothing is renamed when the chunks folder is a link, because the packs may then
    /// belong to another backup.
    /// </para>
    /// </remarks>
    /// <param name="sourcePath">The directory containing the backup chunks and manifest.</param>
    /// <param name="password">The password the archive's keys are derived from.</param>
    /// <param name="progress">A sink that receives incremental status updates.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A result whose value reports how many files verified successfully and any integrity errors.</returns>
    internal async Task<Result<BackupResult>> VerifyAsync(
        string sourcePath,
        string password,
        IProgress<BackupStatus> progress,
        CancellationToken cancellationToken
    )
    {
        var stopwatch = Stopwatch.StartNew();

        var (backup, openError) = await backupOpener.OpenAsync(
                sourcePath,
                password,
                MessageCode.ManifestRequiredForVerify,
                MessageCode.VerifyInvalidPassword,
                null,
                cancellationToken
            )
            .ConfigureAwait(false);

        if (backup is null)
        {
            return Result<BackupResult>.Failure(openError!);
        }

        using (backup)
        {
            var manifest = backup.Manifest;

            ManifestEntries.Validate(manifest.Files);

            var plan = VerificationPlan.For(manifest.Files);
            var tracker = new ProgressTracker(progress, stopwatch, manifest.Files.Count, plan.TotalBytes);
            tracker.ReportStart();

            for (var empty = 0; empty < plan.EmptyFileCount; empty++)
            {
                tracker.CompleteFile();
            }

            var damagedChunks = new ConcurrentDictionary<(string PackFile, ChunkHash ChunkHash), byte>();

            using (var reader = this.CreateChunkReader(backup, sourcePath))
            {
                await VerifyChunksAsync(plan, reader, tracker, damagedChunks, cancellationToken).ConfigureAwait(false);
            }

            List<LocalizableMessage> errors = [];
            long verifiedBytes = 0;
            var processedFiles = 0;

            for (var index = 0; index < manifest.Files.Count; index++)
            {
                var fileEntry = manifest.Files[index];

                if (plan.FirstFailureOf(index) is { } failure)
                {
                    errors.Add(
                        new LocalizableMessage(
                            MessageCode.IntegrityErrorFormat,
                            fileEntry.OriginalPath,
                            FailureReason.From(failure)
                        )
                    );
                    continue;
                }

                processedFiles++;
                verifiedBytes += fileEntry.TotalSize;
            }

            var setAside = this.QuarantineChunks(sourcePath, damagedChunks.Keys);
            stopwatch.Stop();

            return Result<BackupResult>.Success(
                new BackupResult(
                    stopwatch.Elapsed,
                    verifiedBytes,
                    processedFiles,
                    manifest.Files.Count,
                    errors: OrderMessages(errors),
                    warnings: setAside > 0
                        ? [new LocalizableMessage(MessageCode.DamagedChunksSetAsideFormat, setAside)]
                        : null
                )
            );
        }
    }

    /// <summary>
    /// Reads and checks every chunk of a verification plan, pack by pack, recording each outcome.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Up to <see cref="EngineLimits.MaximumConcurrentFiles"/> packs are read at once, each in offset
    /// order and in the runs <see cref="VerificationPlan.RunsOf"/> splits it into, so a hard disk reads
    /// megabytes between one pack and the next instead of a chunk. A run takes its room in a chunk
    /// budget once, before it is read, and gives it back when its last chunk has been checked, so the
    /// memory held stays bounded however large the packs and chunks are, and no pack waits for room
    /// while it holds some.
    /// </para>
    /// <para>
    /// A run that cannot be read whole, because the pack is missing, shorter than recorded, or fails to
    /// read, is read chunk by chunk instead, so only the chunks really affected are reported.
    /// </para>
    /// </remarks>
    /// <param name="plan">The chunks to check, grouped by pack.</param>
    /// <param name="reader">The reader that opens the chunks.</param>
    /// <param name="tracker">The progress tracker told about every chunk checked and file found intact.</param>
    /// <param name="damagedChunks">The collector of chunks whose stored bytes are unusable, with their pack.</param>
    /// <param name="cancellationToken">A token to cancel the verification.</param>
    /// <returns>A task that completes once every chunk has been checked.</returns>
    private static async Task VerifyChunksAsync(
        VerificationPlan plan,
        ChunkReader reader,
        ProgressTracker tracker,
        ConcurrentDictionary<(string PackFile, ChunkHash ChunkHash), byte> damagedChunks,
        CancellationToken cancellationToken
    )
    {
        var budget = EngineLimits.CreateChunkBudget();

        await Parallel
            .ForEachAsync(
                plan.Packs,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = EngineLimits.MaximumConcurrentFiles,
                    CancellationToken = cancellationToken,
                },
                async (pack, token) =>
                {
                    foreach (var run in plan.RunsOf(pack))
                    {
                        await budget.AcquireAsync(run.Room, token).ConfigureAwait(false);

                        try
                        {
                            using var storedRun = run.Chunks.Count > 1
                                ? await reader.TryReadRunAsync(run, token).ConfigureAwait(false)
                                : null;

                            foreach (var chunkIndex in run.Chunks)
                            {
                                token.ThrowIfCancellationRequested();

                                var chunk = plan.Chunks[chunkIndex];
                                Exception? failure = null;

                                try
                                {
                                    using var plaintext = await reader
                                        .OpenChunkAsync(
                                            chunk,
                                            storedRun?.Memory.Slice(chunk.Offset - run.Offset, chunk.Length),
                                            (packFile, chunkHash) => damagedChunks.TryAdd((packFile, chunkHash), 0),
                                            token
                                        )
                                        .ConfigureAwait(false);
                                }
                                catch (Exception exception) when (exception is not OperationCanceledException)
                                {
                                    failure = exception;
                                }

                                tracker.AddBytes(chunk.Size);
                                plan.Record(chunkIndex, failure, tracker.CompleteFile);
                            }
                        }
                        finally
                        {
                            budget.Release(run.Room);
                        }
                    }
                }
            )
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Decides where each recorded file is restored, reporting the files that cannot be restored on
    /// this system instead of letting one of them fail the whole restore.
    /// </summary>
    /// <param name="manifest">The decrypted manifest.</param>
    /// <param name="backupRoot">The backup folder being read.</param>
    /// <param name="destinationPath">The restore root.</param>
    /// <param name="errors">The collector the per-file problems are added to.</param>
    /// <returns>The files to restore and their target paths, in manifest order.</returns>
    private static List<RestoreItem> PlanRestore(
        ChunkManifestData manifest,
        string backupRoot,
        string destinationPath,
        ConcurrentBag<LocalizableMessage> errors
    )
    {
        var backupPrefix = WithTrailingSeparator(Path.GetFullPath(backupRoot));
        var claimedTargets = new Dictionary<string, string>(
            StringComparer.FromComparison(PathNormalizationHelper.PathComparer)
        );
        List<RestoreItem> plan = [];

        foreach (var entry in manifest.Files)
        {
            if (!ManifestPathPolicy.IsValidOnThisSystem(entry.OriginalPath))
            {
                errors.Add(
                    new LocalizableMessage(MessageCode.RestoreNameNotSupportedFormat, entry.OriginalPath)
                );
                continue;
            }

            string targetPath;
            try
            {
                targetPath = RestorePathGuard.ResolveSafeDestination(destinationPath, entry.OriginalPath);
            }
            catch (Exception exception) when (FileFailures.IsConfinedToOneFile(exception))
            {
                errors.Add(
                    new LocalizableMessage(
                        MessageCode.DecryptionErrorFormat,
                        entry.OriginalPath,
                        FailureReason.From(exception)
                    )
                );
                continue;
            }

            if (targetPath.StartsWith(backupPrefix, PathNormalizationHelper.PathComparer))
            {
                errors.Add(
                    new LocalizableMessage(MessageCode.RestoreTargetInsideBackupFormat, entry.OriginalPath)
                );
                continue;
            }

            if (claimedTargets.TryGetValue(targetPath, out var owner))
            {
                errors.Add(
                    new LocalizableMessage(MessageCode.RestoreNameConflictFormat, entry.OriginalPath, owner)
                );
                continue;
            }

            claimedTargets[targetPath] = entry.OriginalPath;
            plan.Add(new RestoreItem(entry, targetPath));
        }

        return plan;
    }

    /// <summary>
    /// Recreates the empty folders the manifest records, reporting any that cannot be created.
    /// </summary>
    /// <param name="directories">The recorded folders, or <see langword="null"/> when there are none.</param>
    /// <param name="backupRoot">The backup folder being read.</param>
    /// <param name="destinationPath">The restore root.</param>
    /// <param name="errors">The collector the per-folder problems are added to.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task that completes once every folder has been handled.</returns>
    private async Task RestoreDirectoriesAsync(
        IReadOnlyList<string>? directories,
        string backupRoot,
        string destinationPath,
        ConcurrentBag<LocalizableMessage> errors,
        CancellationToken cancellationToken
    )
    {
        var backupPrefix = WithTrailingSeparator(Path.GetFullPath(backupRoot));

        foreach (var directory in directories ?? [])
        {
            if (!ManifestPathPolicy.IsValidOnThisSystem(directory))
            {
                errors.Add(new LocalizableMessage(MessageCode.RestoreNameNotSupportedFormat, directory));
                continue;
            }

            try
            {
                var targetPath = RestorePathGuard.ResolveSafeDestination(destinationPath, directory);

                if (targetPath.StartsWith(backupPrefix, PathNormalizationHelper.PathComparer))
                {
                    errors.Add(
                        new LocalizableMessage(MessageCode.RestoreTargetInsideBackupFormat, directory)
                    );
                    continue;
                }

                RestorePathGuard.EnsureNoReparsePointDescendants(fileOperationsService, destinationPath, targetPath);
                await fileOperationsService
                    .CreatePrivateDirectoryAsync(targetPath, cancellationToken)
                    .ConfigureAwait(false);
                RestorePathGuard.EnsureNoReparsePointDescendants(fileOperationsService, destinationPath, targetPath);
            }
            catch (Exception exception) when (FileFailures.IsConfinedToOneFile(exception))
            {
                errors.Add(
                    new LocalizableMessage(
                        MessageCode.DecryptionErrorFormat,
                        directory,
                        FailureReason.From(exception)
                    )
                );
            }
        }
    }

    /// <summary>
    /// Renames the packs holding damaged chunks so the next update regenerates their chunks. A pack
    /// that cannot be renamed, for example on read-only media or because an earlier verification
    /// already set it aside, is left as it is, and so is one in a chunks folder reached through a
    /// link, which may belong to another backup.
    /// </summary>
    /// <param name="backupRoot">The backup folder being verified.</param>
    /// <param name="damagedChunks">The damaged chunks found during verification, with the pack each one is in.</param>
    /// <returns>The number of damaged chunks whose pack was set aside.</returns>
    private int QuarantineChunks(
        string backupRoot,
        IEnumerable<(string PackFile, ChunkHash ChunkHash)> damagedChunks
    )
    {
        var count = 0;

        foreach (
            var pack in damagedChunks
                .GroupBy(static chunk => chunk.PackFile, StringComparer.Ordinal)
                .OrderBy(static pack => pack.Key, StringComparer.Ordinal)
        )
        {
            try
            {
                RestorePathGuard.EnsureNoReparsePointDescendants(
                    fileOperationsService,
                    backupRoot,
                    Path.GetDirectoryName(pack.Key)!
                );
                fileOperationsService.MoveFile(pack.Key, pack.Key + BackupConstants.QuarantineExtension);
                count += pack.Count();
            }
            catch (Exception exception)
                when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                continue;
            }
        }

        return count;
    }

    /// <summary>
    /// Builds the reader that opens the chunks of an opened backup.
    /// </summary>
    /// <param name="backup">The opened backup.</param>
    /// <param name="backupRoot">The backup folder.</param>
    /// <returns>The chunk reader.</returns>
    private ChunkReader CreateChunkReader(OpenedBackup backup, string backupRoot)
    {
        return new ChunkReader(
            fileOperationsService,
            Path.Join(backupRoot, BackupConstants.ChunksDirectoryName),
            cipherFactory.CreateChunkCipher(backup.Keys, backup.Manifest.Header.EncryptionAlgorithm)
        );
    }

    /// <summary>
    /// Orders collected messages by the path they name, so a report reads the same on every run.
    /// </summary>
    /// <param name="messages">The collected messages.</param>
    /// <returns>The messages ordered by their first argument.</returns>
    private static List<LocalizableMessage> OrderMessages(IEnumerable<LocalizableMessage> messages)
    {
        return
        [
            .. messages.OrderBy(
                static m => m.Args.Count > 0 ? m.Args[0] as string ?? string.Empty : string.Empty,
                StringComparer.Ordinal
            ),
        ];
    }

    /// <summary>
    /// Appends a directory separator to a full path unless it already ends with one.
    /// </summary>
    /// <param name="path">The full path.</param>
    /// <returns>The path terminated by a directory separator.</returns>
    private static string WithTrailingSeparator(string path)
    {
        return path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;
    }

    /// <summary>
    /// Reconstructs one backed-up file on disk, creating its parent directory, writing the decrypted
    /// chunks to a path confined to the restore root, and applying the recorded modification time and
    /// attributes before the file is put in place.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The parent directory is checked for links and created before the first file restored into it, and
    /// not again for the ones that follow, so a link another program puts in its place during the run is
    /// not noticed. A directory deleted since is checked and created again.
    /// </para>
    /// <para>
    /// Nothing is applied to the file by its path once it is in place, because anyone who can write to
    /// its folder could have put a link to another file there.
    /// </para>
    /// </remarks>
    /// <param name="fileEntry">The manifest entry describing the file and its chunks.</param>
    /// <param name="destFilePath">The resolved path the file is written to.</param>
    /// <param name="destinationPath">The restore root the file is written beneath.</param>
    /// <param name="readyFolders">The directories this run already checked and created.</param>
    /// <param name="reader">The reader that opens the backup's chunks.</param>
    /// <param name="budget">The budget the chunks of every restored file share.</param>
    /// <param name="tracker">The progress tracker that is told about every chunk written.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task that completes when the file has been reconstructed and checked against the manifest.</returns>
    private async Task RestoreFileFromChunksAsync(
        ChunkManifestFileEntry fileEntry,
        string destFilePath,
        string destinationPath,
        ConcurrentDictionary<string, byte> readyFolders,
        ChunkReader reader,
        MemoryBudget budget,
        ProgressTracker tracker,
        CancellationToken cancellationToken
    )
    {
        var destDir = Path.GetDirectoryName(destFilePath)!;
        var unixMode = WithoutGroupOnlyAccess(fileEntry.UnixMode);
        var started = false;
        var written = false;

        while (!written)
        {
            var alreadyReady = readyFolders.ContainsKey(destDir);

            if (!alreadyReady)
            {
                await this.PrepareFolderAsync(destDir, destinationPath, readyFolders, cancellationToken)
                    .ConfigureAwait(false);
            }

            try
            {
                await fileOperationsService
                    .WriteFileAtomicallyAsync(
                        destFilePath,
                        async (destStream, token) =>
                        {
                            started = true;
                            await reader
                                .ReadFileAsync(fileEntry, destStream, tracker, budget, token)
                                .ConfigureAwait(false);
                            this.TryApplyMetadata(destStream, fileEntry, unixMode);
                        },
                        WriteDurability.WhenReplacing,
                        unixMode,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
                written = true;
            }
            catch (DirectoryNotFoundException) when (alreadyReady && !started)
            {
                _ = readyFolders.TryRemove(destDir, out _);
            }
        }
    }

    /// <summary>
    /// Takes from recorded Unix permission bits the access only the file's group had. A backup does not
    /// record which group that was, and a restored file belongs to whichever group the system gives it,
    /// so its group may do only what everyone may.
    /// </summary>
    /// <param name="recordedMode">The recorded permission bits, or <see langword="null"/>.</param>
    /// <returns>The permission bits to restore, or <see langword="null"/> when none were recorded.</returns>
    private static int? WithoutGroupOnlyAccess(int? recordedMode)
    {
        const int groupBits = 0b111_000;
        const int everyoneBits = 0b111;

        return recordedMode & (~groupBits | ((recordedMode & everyoneBits) << 3));
    }

    /// <summary>
    /// Creates a directory files are restored into, refusing it when it is reached through a link, and
    /// remembers it once it has passed the check.
    /// </summary>
    /// <param name="folder">The directory to create.</param>
    /// <param name="destinationPath">The restore root the directory lies beneath.</param>
    /// <param name="readyFolders">The directories this run already checked and created.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task that completes once the directory exists and has been checked.</returns>
    /// <exception cref="InvalidDataException">The directory is reached through a link.</exception>
    private async Task PrepareFolderAsync(
        string folder,
        string destinationPath,
        ConcurrentDictionary<string, byte> readyFolders,
        CancellationToken cancellationToken
    )
    {
        RestorePathGuard.EnsureNoReparsePointDescendants(fileOperationsService, destinationPath, folder);
        await fileOperationsService
            .CreatePrivateDirectoryAsync(folder, cancellationToken)
            .ConfigureAwait(false);
        RestorePathGuard.EnsureNoReparsePointDescendants(fileOperationsService, destinationPath, folder);
        readyFolders[folder] = 0;
    }

    /// <summary>
    /// Applies the modification time and attributes recorded for a file whose content has just been
    /// written. A file system that cannot store them leaves the file as written.
    /// </summary>
    /// <param name="file">The stream the file was written with, still open.</param>
    /// <param name="fileEntry">The manifest entry carrying the recorded metadata.</param>
    /// <param name="unixMode">The Unix permission bits to restore, or <see langword="null"/>.</param>
    private void TryApplyMetadata(Stream file, ChunkManifestFileEntry fileEntry, int? unixMode)
    {
        try
        {
            fileMetadataService.ApplyFileMetadata(
                file,
                fileEntry.LastWriteTimeUtc,
                fileEntry.Attributes?.HasFlag(ManifestFileAttributes.ReadOnly),
                fileEntry.Attributes?.HasFlag(ManifestFileAttributes.Hidden),
                unixMode
            );
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException)
        {
            return;
        }
    }

    /// <summary>
    /// A recorded file a restore writes, and where.
    /// </summary>
    /// <param name="Entry">The manifest entry.</param>
    /// <param name="TargetPath">The resolved path the file is written to.</param>
    private sealed record class RestoreItem(ChunkManifestFileEntry Entry, string TargetPath);
}
