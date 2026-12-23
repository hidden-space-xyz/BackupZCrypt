using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Engine;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Application.Manifest;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Backup;

/// <summary>
/// Runs the backup use cases through one shared pipeline: it validates the request, previews what an
/// update or restore will do so its consequences can be confirmed, normalizes paths, takes the
/// backup's lock, and dispatches to the chunk-based backup service. Verification has no destination
/// and takes a dedicated path that skips request validation.
/// </summary>
/// <remarks>
/// Nothing in this pipeline deletes user data. A create into a folder that holds anything other than
/// a backup is refused during validation, and a backup it replaces is only pruned by the engine after
/// the new one has been published.
/// </remarks>
/// <param name="backupRequestValidator">The validator producing blocking errors and advisory warnings.</param>
/// <param name="fileOperationsService">The service used to inspect and prepare the file system.</param>
/// <param name="fileLockService">The service that holds and probes the backup's lock file.</param>
/// <param name="chunkedBackupService">The service that performs the chunk-based backup, update, restore, and verify operations.</param>
/// <param name="systemStorage">The service used to query free space for the preview warnings.</param>
/// <param name="manifestService">The service that classifies the manifest in a folder the user picked.</param>
internal sealed class BackupOperations(
    IBackupRequestValidator backupRequestValidator,
    IFileOperationsService fileOperationsService,
    IFileLockService fileLockService,
    IChunkedBackupService chunkedBackupService,
    ISystemStorageService systemStorage,
    IManifestService manifestService
) : IBackupOperations
{
    /// <summary>
    /// Runs one already-validated operation on the chunk-based backup service.
    /// </summary>
    /// <param name="engine">The backup service, bound to the scope of the call.</param>
    /// <param name="sourcePath">The normalized absolute source path.</param>
    /// <param name="destinationPath">The normalized absolute destination path.</param>
    /// <param name="progress">A sink that receives incremental status updates.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The outcome reported by the backup service.</returns>
    private delegate Task<Result<BackupResult>> EngineRun(
        IChunkedBackupService engine,
        string sourcePath,
        string destinationPath,
        IProgress<BackupStatus> progress,
        CancellationToken cancellationToken
    );

    /// <inheritdoc/>
    public Task<Result<BackupOutcome>> CreateAsync(
        CreateBackupRequest request,
        IProgress<BackupStatus>? progress = null,
        CancellationToken cancellationToken = default
    )
    {
        return this.RunAsync(
            request,
            (engine, sourcePath, destinationPath, sink, token) =>
                engine.CreateAsync(
                    sourcePath,
                    destinationPath,
                    request.Password,
                    new ManifestHeader(
                        request.EncryptionAlgorithm,
                        request.KeyDerivationAlgorithm,
                        KeyDerivationPolicy.GetDefault(request.KeyDerivationAlgorithm),
                        request.Compression
                    ),
                    sink,
                    token
                ),
            progress,
            cancellationToken
        );
    }

    /// <inheritdoc/>
    public Task<Result<BackupOutcome>> UpdateAsync(
        UpdateBackupRequest request,
        IProgress<BackupStatus>? progress = null,
        CancellationToken cancellationToken = default
    )
    {
        return this.RunAsync(
            request,
            (engine, sourcePath, destinationPath, sink, token) =>
                engine.UpdateAsync(
                    sourcePath,
                    destinationPath,
                    request.Password,
                    sink,
                    token
                ),
            progress,
            cancellationToken
        );
    }

    /// <inheritdoc/>
    public Task<Result<BackupOutcome>> RestoreAsync(
        RestoreBackupRequest request,
        IProgress<BackupStatus>? progress = null,
        CancellationToken cancellationToken = default
    )
    {
        return this.RunAsync(
            request,
            (engine, sourcePath, destinationPath, sink, token) =>
                engine.RestoreAsync(
                    sourcePath,
                    destinationPath,
                    request.Password,
                    sink,
                    token
                ),
            progress,
            cancellationToken
        );
    }

    /// <summary>
    /// Runs the verify path, which requires a password and an existing source directory but never creates
    /// or writes to a destination.
    /// </summary>
    /// <param name="request">The request identifying the archive to verify and its password.</param>
    /// <param name="progress">A sink that receives incremental status updates, or <see langword="null"/> to discard them.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>
    /// A successful result carrying the completed verification outcome, or a failure result when the
    /// password is missing, the source path cannot be normalized, the source directory is absent, the
    /// backup is being modified or cannot be opened, or an unexpected error occurs.
    /// </returns>
    public async Task<Result<BackupOutcome>> VerifyAsync(
        VerifyBackupRequest request,
        IProgress<BackupStatus>? progress = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.Password))
        {
            return Result<BackupOutcome>.Failure(MessageCode.PasswordRequired);
        }

        try
        {
            var sourcePath =
                PathNormalizationHelper.TryNormalize(request.BackupPath, out var normalizeError)
                ?? request.BackupPath;

            if (normalizeError is not null)
            {
                return Result<BackupOutcome>.Failure(normalizeError);
            }

            var sourceError = this.CheckSourceDirectory(sourcePath);
            if (sourceError is not null)
            {
                return Result<BackupOutcome>.Failure(sourceError.Value);
            }

            if (this.IsBackupLocked(sourcePath))
            {
                return Result<BackupOutcome>.Failure(MessageCode.BackupInUse);
            }

            var engineResult = await chunkedBackupService.VerifyAsync(
                sourcePath,
                request.Password,
                progress ?? NullProgress<BackupStatus>.Instance,
                cancellationToken
            );

            return ToOutcome(engineResult);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Result<BackupOutcome>.Failure(MessageCode.UnexpectedErrorFormat, ex.Message);
        }
    }

    /// <summary>
    /// Classifies the folder a user picked as an archive by probing it through the manifest service.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="ManifestKind.Missing"/> already means "no readable manifest was found there", so a
    /// probe that throws — an unreadable directory, a permission error — is reported as exactly that
    /// rather than surfacing an exception the caller would map to the same answer anyway.
    /// </para>
    /// <para>
    /// The probe runs on the thread pool, so a sleeping disk or an unreachable network share never
    /// blocks the thread that asks, which for a page is the UI thread.
    /// </para>
    /// </remarks>
    /// <param name="backupPath">The path the user picked, as typed.</param>
    /// <param name="cancellationToken">A token to cancel the inspection.</param>
    /// <returns>
    /// The detected kind; <see cref="ManifestKind.PathNotFound"/> when the path cannot be
    /// normalized, or <see cref="ManifestKind.Missing"/> when the probe fails.
    /// </returns>
    public async Task<ManifestKind> DetectManifestKindAsync(
        string backupPath,
        CancellationToken cancellationToken = default
    )
    {
        var normalizedPath = PathNormalizationHelper.TryNormalize(backupPath, out var error);
        if (error is not null || string.IsNullOrEmpty(normalizedPath))
        {
            return ManifestKind.PathNotFound;
        }

        try
        {
            return await Task.Run(
                () => manifestService.DetectManifestKindAsync(normalizedPath, cancellationToken),
                cancellationToken
            );
        }
        catch (Exception exception)
            when (exception is not OutOfMemoryException and not OperationCanceledException)
        {
            return ManifestKind.Missing;
        }
    }

    /// <summary>
    /// Validates the request and, if it passes, runs the create, update, or restore operation it
    /// describes.
    /// </summary>
    /// <remarks>
    /// Every step of the call shares one <see cref="OperationScope"/>: the source is walked once, by
    /// validation, and the keys are derived once, by the preview, and the run reuses both. The scope
    /// is disposed of when the call returns, so the keys are wiped before a warning is shown to the
    /// user, and a call that follows the user's confirmation derives them again.
    /// </remarks>
    /// <param name="request">The backup request describing the operation, paths, and options.</param>
    /// <param name="engineRun">The backup service operation that carries out the request.</param>
    /// <param name="progress">A sink that receives incremental status updates, or <see langword="null"/> to discard them.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>
    /// A successful result carrying the completed engine outcome or the warnings awaiting the user's
    /// confirmation, or a failure result carrying validation or fatal errors.
    /// </returns>
    private async Task<Result<BackupOutcome>> RunAsync(
        BackupRequest request,
        EngineRun engineRun,
        IProgress<BackupStatus>? progress,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(request);

        using OperationScope scope = new();
        var engine = chunkedBackupService.WithScope(scope);

        var validationResult = await this.ValidateRequestAsync(request, scope, engine, cancellationToken);
        if (validationResult is not null)
        {
            return validationResult;
        }

        IReadOnlyList<string> createdDirectories = [];
        var succeeded = false;

        try
        {
            var (sourcePath, destinationPath) = NormalizePaths(request);

            var sourceError = this.CheckSourceDirectory(sourcePath);
            if (sourceError is not null)
            {
                return Result<BackupOutcome>.Failure(sourceError.Value);
            }

            if (
                request is UpdateBackupRequest
                && !fileOperationsService.DirectoryExists(destinationPath)
            )
            {
                return Result<BackupOutcome>.Failure(MessageCode.BackupDestinationMustExist);
            }

            if (request is CreateBackupRequest)
            {
                createdDirectories = this.GetMissingDirectories(destinationPath);
                await fileOperationsService.CreateDirectoryAsync(destinationPath, cancellationToken);
            }

            var engineResult = await this.RunUnderLockAsync(
                engine,
                sourcePath,
                destinationPath,
                request,
                engineRun,
                progress ?? NullProgress<BackupStatus>.Instance,
                cancellationToken
            );

            succeeded = engineResult.IsSuccess;
            return ToOutcome(engineResult);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (UnauthorizedAccessException)
        {
            return Result<BackupOutcome>.Failure(MessageCode.DestinationAccessDenied);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Result<BackupOutcome>.Failure(MessageCode.UnexpectedErrorFormat, ex.Message);
        }
        finally
        {
            if (!succeeded)
            {
                foreach (var directory in createdDirectories)
                {
                    this.TryRemoveEmptyDirectory(directory);
                }
            }
        }
    }

    /// <summary>
    /// Takes the backup's lock for the operation and dispatches it. A create or update holds the
    /// lock exclusively for its whole run; a restore only checks that no create or update holds it.
    /// </summary>
    /// <param name="engine">The backup service, bound to the scope of the call.</param>
    /// <param name="sourcePath">The normalized absolute source path.</param>
    /// <param name="destinationPath">The normalized absolute destination path.</param>
    /// <param name="request">The backup request describing the operation, paths, and options.</param>
    /// <param name="engineRun">The backup service operation that carries out the request.</param>
    /// <param name="progress">A sink that receives incremental status updates.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>
    /// The outcome reported by the engine, or a failure when the backup is in use or its lock file is
    /// a link.
    /// </returns>
    private async Task<Result<BackupResult>> RunUnderLockAsync(
        IChunkedBackupService engine,
        string sourcePath,
        string destinationPath,
        BackupRequest request,
        EngineRun engineRun,
        IProgress<BackupStatus> progress,
        CancellationToken cancellationToken
    )
    {
        if (request is RestoreBackupRequest)
        {
            return this.IsBackupLocked(sourcePath)
                ? Result<BackupResult>.Failure(MessageCode.BackupInUse)
                : await engineRun(engine, sourcePath, destinationPath, progress, cancellationToken);
        }

        IDisposable backupLock;
        try
        {
            backupLock = fileLockService.AcquireExclusiveLock(
                Path.Join(destinationPath, BackupConstants.LockFileName)
            );
        }
        catch (InvalidDataException)
        {
            return Result<BackupResult>.Failure(MessageCode.BackupLockIsLink);
        }
        catch (IOException)
        {
            return Result<BackupResult>.Failure(MessageCode.BackupInUse);
        }

        using (backupLock)
        {
            return await engineRun(engine, sourcePath, destinationPath, progress, cancellationToken);
        }
    }

    /// <summary>
    /// Determines whether a create or update currently holds the backup in a folder.
    /// </summary>
    /// <param name="backupPath">The backup folder.</param>
    /// <returns><see langword="true"/> when the backup is being modified.</returns>
    private bool IsBackupLocked(string backupPath)
    {
        return fileLockService.IsLockHeld(
            Path.Join(backupPath, BackupConstants.LockFileName)
        );
    }

    /// <summary>
    /// Lists the folders that creating a directory will create: the directory itself and each of its
    /// ancestors that does not exist yet, deepest first.
    /// </summary>
    /// <param name="directoryPath">The normalized directory about to be created.</param>
    /// <returns>The missing folders, deepest first; empty when the directory already exists.</returns>
    private List<string> GetMissingDirectories(string directoryPath)
    {
        List<string> missing = [];

        for (
            var current = directoryPath;
            !string.IsNullOrEmpty(current) && !fileOperationsService.DirectoryExists(current);
            current = Path.GetDirectoryName(current)
        )
        {
            missing.Add(current);
        }

        return missing;
    }

    /// <summary>
    /// Removes a folder this run created when the run left it empty.
    /// </summary>
    /// <param name="directoryPath">The folder the run created.</param>
    private void TryRemoveEmptyDirectory(string directoryPath)
    {
        try
        {
            if (
                fileOperationsService.DirectoryExists(directoryPath)
                && fileOperationsService.GetDirectoryEntryNames(directoryPath).Count is 0
            )
            {
                fileOperationsService.DeleteEmptyDirectory(directoryPath);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return;
        }
    }

    /// <summary>
    /// Checks that the source path is an existing directory, distinguishing a path that is a file
    /// from one that does not exist at all.
    /// </summary>
    /// <param name="sourcePath">The normalized source path to check.</param>
    /// <returns>The message code describing the problem, or <see langword="null"/> when the path is a directory.</returns>
    private MessageCode? CheckSourceDirectory(string sourcePath)
    {
        return fileOperationsService.DirectoryExists(sourcePath)
            ? null
            : this.ClassifyMissingSourceDirectory(sourcePath);
    }

    /// <summary>
    /// Classifies a source path that is known not to be a directory, distinguishing one that points at
    /// an existing file from one that does not exist at all.
    /// </summary>
    /// <param name="sourcePath">The normalized source path that failed the directory check.</param>
    /// <returns>The message code describing why the path cannot be used as a source directory.</returns>
    private MessageCode ClassifyMissingSourceDirectory(string sourcePath)
    {
        return fileOperationsService.FileExists(sourcePath)
            ? MessageCode.SourceMustBeDirectory
            : MessageCode.SourcePathNotExist;
    }

    /// <summary>
    /// Expands and resolves the request's source and destination paths, keeping the raw values when
    /// normalization fails so the caller's existence checks report the problem instead.
    /// </summary>
    /// <param name="request">The backup request whose paths are normalized.</param>
    /// <returns>The normalized source and destination paths.</returns>
    private static (string SourcePath, string DestinationPath) NormalizePaths(BackupRequest request)
    {
        var sourcePath =
            PathNormalizationHelper.TryNormalize(request.SourcePath, out _) ?? request.SourcePath;

        var destinationPath =
            PathNormalizationHelper.TryNormalize(request.DestinationPath, out _)
            ?? request.DestinationPath;

        return (sourcePath, destinationPath);
    }

    /// <summary>
    /// Runs the request validator and, unless the user already agreed to proceed, the preview of an
    /// update or restore. Blocking errors become a failure, and warnings the user has not agreed to
    /// proceed past become an outcome awaiting their confirmation.
    /// </summary>
    /// <param name="request">The backup request to validate.</param>
    /// <param name="scope">The scope of the call, which keeps the walk of the source validation made.</param>
    /// <param name="engine">The backup service, bound to the scope of the call.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>
    /// A result carrying the validation errors or pending warnings that stop the operation, or
    /// <see langword="null"/> when the request may proceed.
    /// </returns>
    private async Task<Result<BackupOutcome>?> ValidateRequestAsync(
        BackupRequest request,
        OperationScope scope,
        IChunkedBackupService engine,
        CancellationToken cancellationToken
    )
    {
        var errors = await backupRequestValidator.AnalyzeErrorsAsync(request, cancellationToken);
        List<LocalizableMessage> warnings = errors.Count is 0 && !request.ProceedOnWarnings
            ? [.. await backupRequestValidator.AnalyzeWarningsAsync(request, cancellationToken)]
            : [];

        this.KeepValidatedWalk(request, scope);

        if (errors.Count > 0)
        {
            return Result<BackupOutcome>.Failure([.. errors]);
        }

        if (request.ProceedOnWarnings)
        {
            return null;
        }

        var preview = await PreviewAsync(request, engine, cancellationToken);
        if (preview is { IsSuccess: false })
        {
            return Result<BackupOutcome>.Failure([.. preview.Errors]);
        }

        if (preview is { IsSuccess: true })
        {
            warnings.AddRange(this.BuildPreviewWarnings(request, preview.Value));
        }

        return warnings.Count > 0
            ? Result<BackupOutcome>.Success(BackupOutcome.AwaitingConfirmation(warnings))
            : null;
    }

    /// <summary>
    /// Takes the walk of the source validation made for this call and keeps it in the call's scope,
    /// so the preview and the run work from it; the validator forgets it, so no later call works from
    /// a walk made before it began.
    /// </summary>
    /// <param name="request">The validated request.</param>
    /// <param name="scope">The scope of the call.</param>
    private void KeepValidatedWalk(BackupRequest request, OperationScope scope)
    {
        var (sourcePath, _) = NormalizePaths(request);

        if (backupRequestValidator.TakeSourceSnapshot(request, sourcePath) is { } snapshot)
        {
            scope.KeepSourceSnapshot(sourcePath, snapshot);
        }
    }

    /// <summary>
    /// Opens the backup an update or restore will use and compares it with what the operation is
    /// about to do. A wrong password or a missing manifest is reported here, before anything is
    /// created or written.
    /// </summary>
    /// <param name="request">The request to preview.</param>
    /// <param name="engine">The backup service, bound to the scope of the call, so the run reuses the keys the preview derives.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The preview, or <see langword="null"/> for an operation that has none or when it could not run.</returns>
    private static async Task<Result<BackupPreview>?> PreviewAsync(
        BackupRequest request,
        IChunkedBackupService engine,
        CancellationToken cancellationToken
    )
    {
        var (sourcePath, destinationPath) = NormalizePaths(request);

        try
        {
            return request switch
            {
                UpdateBackupRequest => await engine.PreviewUpdateAsync(
                    sourcePath,
                    destinationPath,
                    request.Password,
                    cancellationToken
                ),
                RestoreBackupRequest => await engine.PreviewRestoreAsync(
                    sourcePath,
                    request.Password,
                    cancellationToken
                ),
                _ => null,
            };
        }
        catch (Exception exception)
            when (exception is not OperationCanceledException and not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>
    /// Turns a preview into the warnings the user confirms: the files an update removes from the
    /// backup, a source that shares nothing with the backup, and too little free space for the data
    /// the operation will write.
    /// </summary>
    /// <param name="request">The previewed request.</param>
    /// <param name="preview">The preview of the operation.</param>
    /// <returns>The warnings to confirm.</returns>
    private List<LocalizableMessage> BuildPreviewWarnings(BackupRequest request, BackupPreview preview)
    {
        List<LocalizableMessage> warnings = [];
        var (_, destinationPath) = NormalizePaths(request);
        long requiredSpace;

        if (request is UpdateBackupRequest)
        {
            if (preview.FileCount > 0 && preview.MatchedFiles is 0)
            {
                warnings.Add(
                    new LocalizableMessage(MessageCode.UpdateSourceMismatchFormat, preview.FileCount)
                );
            }
            else if (preview.RemovedPaths.Count > 0)
            {
                warnings.Add(
                    new LocalizableMessage(
                        MessageCode.UpdateRemovesFilesFormat,
                        preview.RemovedPaths.Count,
                        PathSample.Of(preview.RemovedPaths)
                    )
                );
            }

            requiredSpace = (long)(preview.BytesToProcess * 1.2);
        }
        else
        {
            requiredSpace = preview.TotalBytes;
        }

        var drive = systemStorage.GetPathRoot(destinationPath);
        if (string.IsNullOrEmpty(drive) || !systemStorage.IsDriveReady(drive))
        {
            return warnings;
        }

        var available = systemStorage.GetAvailableFreeSpace(drive);
        if (available >= 0 && available < requiredSpace)
        {
            warnings.Add(
                new LocalizableMessage(
                    MessageCode.LowDiskSpaceFormat,
                    new ByteCount(available),
                    new ByteCount(requiredSpace)
                )
            );
        }

        return warnings;
    }

    /// <summary>
    /// Maps the engine's result onto the operation contract, preserving the failure channel and wrapping
    /// a completed run — fully or partially successful — as a completed outcome.
    /// </summary>
    /// <param name="engineResult">The result reported by the chunk-based backup service.</param>
    /// <returns>The mapped result.</returns>
    private static Result<BackupOutcome> ToOutcome(Result<BackupResult> engineResult)
    {
        return engineResult.IsSuccess
            ? Result<BackupOutcome>.Success(BackupOutcome.Completed(engineResult.Value))
            : Result<BackupOutcome>.Failure([.. engineResult.Errors]);
    }
}
