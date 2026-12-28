using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.Engine;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Application.Passwords;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Backup;

/// <summary>
/// Validates backup requests against the file system and storage, collecting blocking errors
/// (invalid paths, missing sources, unusable or breached passwords, a destination holding other data)
/// and advisory warnings (low disk space, weak passwords, a breach check that could not be completed,
/// entries that will be skipped, a backup that will be replaced, files a restore may overwrite, a restore
/// into a folder other users can open).
/// </summary>
/// <param name="fileOperations">The service used to inspect files and directories.</param>
/// <param name="directoryScanService">The service used to walk the source tree and the destination of a restore.</param>
/// <param name="systemStorage">The service used to query drive readiness, format, and free space.</param>
/// <param name="passwordService">The service used to assess password strength and check passwords against known data breaches.</param>
/// <param name="algorithmCatalog">The catalog of algorithms this build can write an archive with.</param>
internal sealed class BackupRequestValidator(
    IFileOperationsService fileOperations,
    IDirectoryScanService directoryScanService,
    ISystemStorageService systemStorage,
    IPasswordService passwordService,
    IAlgorithmCatalog algorithmCatalog
) : IBackupRequestValidator
{
    /// <summary>
    /// The number of pack files above which a FAT32 destination risks running out of folder entries:
    /// each long pack file name takes four of the 65,534 entries FAT32 allows per folder.
    /// </summary>
    private const long FatPackFileLimit = 16_000;

    /// <summary>
    /// Analyzes a request for blocking errors such as invalid or missing paths, password problems,
    /// a destination that holds data other than a backup, source/destination overlap, and, for a
    /// create that asks for it, a password that appears in known data breaches, and then, unless there
    /// are errors or the request already proceeds past warnings, for the advisory warnings.
    /// </summary>
    /// <remarks>
    /// The source and destination overlap checks are best-effort: when the paths cannot be probed they
    /// are skipped, so an unreadable path never blocks the backup with a spurious error. The breach
    /// check consults an online service, so it runs only for a request that has no other error.
    /// </remarks>
    /// <param name="request">The backup request to validate.</param>
    /// <param name="scope">The scope of the operation, which keeps the walk of the source made here.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>
    /// The localizable errors found, empty when the request is valid, and the localizable warnings,
    /// empty when there are none or they were not looked for.
    /// </returns>
    public async Task<(IReadOnlyList<LocalizableMessage> Errors, IReadOnlyList<LocalizableMessage> Warnings)> AnalyzeAsync(
        BackupRequest request,
        OperationScope scope,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(scope);

        List<LocalizableMessage> errors = [];

        var sourcePath = PathNormalizationHelper.TryNormalize(
            request.SourcePath,
            out var sourceNormalizeError
        );
        var destinationPath = PathNormalizationHelper.TryNormalize(
            request.DestinationPath,
            out var destinationNormalizeError
        );

        if (sourceNormalizeError is not null)
        {
            errors.Add(sourceNormalizeError);
        }

        if (destinationNormalizeError is not null)
        {
            errors.Add(destinationNormalizeError);
        }

        if (sourcePath is null || destinationPath is null)
        {
            return (errors, []);
        }

        await this.ValidateSourcePathAsync(request, sourcePath, scope, errors, cancellationToken);
        this.ValidateDestination(request, destinationPath, errors);
        ValidatePassword(request, errors);
        ValidateConfirmPassword(request, errors);
        this.ValidateAlgorithms(request, errors);
        this.ValidatePathOverlap(request, sourcePath, destinationPath, errors);

        PasswordBreachStatus? breachStatus = null;

        if (errors.Count is 0 && request is CreateBackupRequest { CheckPasswordBreach: true } create)
        {
            breachStatus = await this.GetPasswordBreachStatusAsync(create, cancellationToken);

            if (breachStatus is PasswordBreachStatus.Breached)
            {
                errors.Add(new LocalizableMessage(MessageCode.PasswordBreached));
            }
        }

        if (errors.Count > 0 || request.ProceedOnWarnings)
        {
            return (errors, []);
        }

        var warnings = await this.AnalyzeWarningsAsync(
            request,
            sourcePath,
            destinationPath,
            breachStatus,
            scope,
            cancellationToken
        );

        return (errors, warnings);
    }

    /// <summary>
    /// Analyzes a request without errors for advisory warnings: low free space and a FAT32 destination
    /// for a create, a backup a create will replace, source entries a create or update will skip, a
    /// restore into a folder other users can open, files a restore may overwrite, and, on a create, a weak
    /// password or a breach check that could not be completed.
    /// </summary>
    /// <remarks>
    /// Every probe is advisory and never fails the operation: a failure part-way through returns the
    /// warnings gathered so far. A cancellation is not such a failure and cancels the analysis.
    /// </remarks>
    /// <param name="request">The backup request to inspect.</param>
    /// <param name="sourcePath">The normalized source path.</param>
    /// <param name="destinationPath">The normalized destination path.</param>
    /// <param name="breachStatus">The outcome of the breach check, or <see langword="null"/> when the request does not ask for it.</param>
    /// <param name="scope">The scope of the operation, which holds the walk of the source.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The localizable warnings found; empty when there are none.</returns>
    private async Task<IReadOnlyList<LocalizableMessage>> AnalyzeWarningsAsync(
        BackupRequest request,
        string sourcePath,
        string destinationPath,
        PasswordBreachStatus? breachStatus,
        OperationScope scope,
        CancellationToken cancellationToken
    )
    {
        List<LocalizableMessage> warnings = [];

        try
        {
            switch (request)
            {
                case CreateBackupRequest create:
                    this.CheckReplacedBackup(destinationPath, warnings);

                    if (await scope.ScanSourceAsync(directoryScanService, sourcePath, cancellationToken) is { } snapshot)
                    {
                        var totalBytes = snapshot.TotalLength;

                        AddSourceWarnings(snapshot, warnings);
                        this.CheckFreeSpace(totalBytes, destinationPath, warnings);
                        this.CheckFatDestination(totalBytes, destinationPath, warnings);
                    }

                    this.CheckPasswordStrength(create, warnings);

                    if (breachStatus is PasswordBreachStatus.Unavailable)
                    {
                        warnings.Add(new LocalizableMessage(MessageCode.PasswordBreachCheckUnavailable));
                    }

                    break;

                case UpdateBackupRequest:
                    if (await scope.ScanSourceAsync(directoryScanService, sourcePath, cancellationToken) is { } updateSnapshot)
                    {
                        AddSourceWarnings(updateSnapshot, warnings);
                    }

                    break;

                case RestoreBackupRequest:
                    this.CheckDestinationAccess(destinationPath, warnings);
                    await this.CheckExistingDestinationFilesAsync(
                        destinationPath,
                        warnings,
                        cancellationToken
                    );
                    break;
            }
        }
        catch (Exception exception)
            when (exception is not OutOfMemoryException and not OperationCanceledException)
        {
            return warnings;
        }

        return warnings;
    }

    /// <summary>
    /// Reports the blocking problems of the source path: empty, a file rather than a directory,
    /// missing, unreadable, or, for a create or update, holding no file that can be backed up.
    /// </summary>
    /// <param name="request">The request whose operation decides how deeply the source is inspected.</param>
    /// <param name="sourcePath">The normalized source path.</param>
    /// <param name="scope">The scope of the operation, which keeps the walk of the source made here.</param>
    /// <param name="errors">The list the findings are appended to.</param>
    /// <param name="cancellationToken">A token to cancel the walk.</param>
    /// <returns>A task that completes once the source has been inspected.</returns>
    private async Task ValidateSourcePathAsync(
        BackupRequest request,
        string sourcePath,
        OperationScope scope,
        List<LocalizableMessage> errors,
        CancellationToken cancellationToken
    )
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            errors.Add(new LocalizableMessage(MessageCode.SourcePathEmpty));
            return;
        }

        if (fileOperations.FileExists(sourcePath))
        {
            errors.Add(new LocalizableMessage(MessageCode.SourceMustBeDirectory));
            return;
        }

        if (!fileOperations.DirectoryExists(sourcePath))
        {
            errors.Add(new LocalizableMessage(MessageCode.SourcePathNotExistFormat, sourcePath));
            return;
        }

        try
        {
            if (request is not (CreateBackupRequest or UpdateBackupRequest))
            {
                _ = fileOperations.GetDirectoryEntryNames(sourcePath);
                return;
            }

            var snapshot =
                await scope.ScanSourceAsync(directoryScanService, sourcePath, cancellationToken)
                ?? throw new DirectoryNotFoundException(sourcePath);

            if (snapshot.Files.Count is 0)
            {
                errors.Add(
                    new LocalizableMessage(
                        snapshot.SkippedLinks.Count > 0
                            ? MessageCode.SourceOnlyLinks
                            : MessageCode.SourceDirectoryEmpty
                    )
                );
                errors.AddRange(snapshot.Errors);
            }
        }
        catch (UnauthorizedAccessException)
        {
            errors.Add(new LocalizableMessage(MessageCode.SourceAccessDenied));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            errors.Add(new LocalizableMessage(MessageCode.SourceAccessErrorFormat, FailureReason.From(ex)));
        }
    }

    /// <summary>
    /// Reports an empty destination path, a destination whose drive cannot be reached, a destination
    /// that is a file, and — for a create — a destination folder that holds anything other than a
    /// backup, which a create must never overwrite, or that cannot be listed to find out.
    /// </summary>
    /// <remarks>
    /// A root that cannot be determined at all is not an error on its own; only a known root that
    /// reports itself as not ready is.
    /// </remarks>
    /// <param name="request">The request whose operation decides which rules apply.</param>
    /// <param name="destinationPath">The normalized destination path.</param>
    /// <param name="errors">The list the findings are appended to.</param>
    private void ValidateDestination(
        BackupRequest request,
        string destinationPath,
        List<LocalizableMessage> errors
    )
    {
        if (string.IsNullOrWhiteSpace(destinationPath))
        {
            errors.Add(new LocalizableMessage(MessageCode.DestinationPathEmpty));
            return;
        }

        try
        {
            var drive = systemStorage.GetPathRoot(destinationPath);

            if (!string.IsNullOrEmpty(drive) && !systemStorage.IsDriveReady(drive))
            {
                errors.Add(
                    new LocalizableMessage(MessageCode.DestinationDriveNotAccessibleFormat, drive)
                );
                return;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            errors.Add(new LocalizableMessage(MessageCode.DestinationInvalidFormat, FailureReason.From(ex)));
            return;
        }

        if (fileOperations.FileExists(destinationPath))
        {
            errors.Add(new LocalizableMessage(MessageCode.DestinationIsFile));
            return;
        }

        if (request is not CreateBackupRequest)
        {
            return;
        }

        try
        {
            if (
                fileOperations.DirectoryExists(destinationPath)
                && !fileOperations.ContainsOnlyBackupFiles(destinationPath, out _)
            )
            {
                errors.Add(new LocalizableMessage(MessageCode.DestinationNotEmpty));
            }
        }
        catch (UnauthorizedAccessException)
        {
            errors.Add(new LocalizableMessage(MessageCode.DestinationAccessDenied));
        }
        catch (IOException ex)
        {
            errors.Add(new LocalizableMessage(MessageCode.DestinationInvalidFormat, FailureReason.From(ex)));
        }
    }

    /// <summary>
    /// Reports a missing password and, for a create, one outside the accepted length range or padded
    /// with spaces a user cannot see.
    /// </summary>
    /// <remarks>
    /// The length and spacing rules only apply when a password is chosen. Every other operation
    /// opens a backup whose password already exists, so the backup itself decides whether the
    /// password is right.
    /// </remarks>
    /// <param name="request">The backup request carrying the password.</param>
    /// <param name="errors">The list the findings are appended to.</param>
    private static void ValidatePassword(BackupRequest request, List<LocalizableMessage> errors)
    {
        if (string.IsNullOrWhiteSpace(request.Password))
        {
            errors.Add(new LocalizableMessage(MessageCode.PasswordRequired));
            return;
        }

        if (request is not CreateBackupRequest)
        {
            return;
        }

        if (request.Password.Length < PasswordConstants.MinLength)
        {
            errors.Add(new LocalizableMessage(MessageCode.PasswordTooShort));
        }

        if (request.Password.Length > PasswordConstants.MaxLength)
        {
            errors.Add(new LocalizableMessage(MessageCode.PasswordTooLong));
        }

        if (request.Password.Trim() != request.Password)
        {
            errors.Add(new LocalizableMessage(MessageCode.PasswordLeadingTrailingSpaces));
        }
    }

    /// <summary>
    /// Reports a missing or mismatched confirmation password, which only a create has to supply.
    /// </summary>
    /// <param name="request">The backup request carrying both password fields.</param>
    /// <param name="errors">The list the findings are appended to.</param>
    private static void ValidateConfirmPassword(
        BackupRequest request,
        List<LocalizableMessage> errors
    )
    {
        if (request is not CreateBackupRequest create)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(create.ConfirmPassword))
        {
            errors.Add(new LocalizableMessage(MessageCode.ConfirmPasswordRequired));
        }
        else if (!string.Equals(create.Password, create.ConfirmPassword, StringComparison.Ordinal))
        {
            errors.Add(new LocalizableMessage(MessageCode.PasswordMismatch));
        }
    }

    /// <summary>
    /// Reports a create that names an algorithm or compression mode this build cannot write, such as
    /// one read from a hand-edited settings file, before any key is derived.
    /// </summary>
    /// <param name="request">The backup request carrying the algorithm choices.</param>
    /// <param name="errors">The list the findings are appended to.</param>
    private void ValidateAlgorithms(BackupRequest request, List<LocalizableMessage> errors)
    {
        if (
            request is CreateBackupRequest create
            && (
                !algorithmCatalog.EncryptionAlgorithms.Contains(create.EncryptionAlgorithm)
                || !algorithmCatalog.KeyDerivationAlgorithms.Contains(create.KeyDerivationAlgorithm)
                || !algorithmCatalog.CompressionModes.Contains(create.Compression)
            )
        )
        {
            errors.Add(new LocalizableMessage(MessageCode.AlgorithmNotSupported));
        }
    }

    /// <summary>
    /// Reports a destination that is the source itself, sits inside it, or contains it.
    /// </summary>
    /// <remarks>
    /// A restore may write into a folder that contains the backup, such as the root of the drive the
    /// backup lives on: the restore itself refuses any file whose target falls inside the backup
    /// folder. The probe is best-effort: a source that cannot be probed is not checked.
    /// </remarks>
    /// <param name="request">The request whose operation decides whether a source inside the destination is allowed.</param>
    /// <param name="sourcePath">The normalized source path.</param>
    /// <param name="destinationPath">The normalized destination path.</param>
    /// <param name="errors">The list the findings are appended to.</param>
    private void ValidatePathOverlap(
        BackupRequest request,
        string sourcePath,
        string destinationPath,
        List<LocalizableMessage> errors
    )
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || string.IsNullOrWhiteSpace(destinationPath))
        {
            return;
        }

        try
        {
            if (!fileOperations.DirectoryExists(sourcePath))
            {
                return;
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return;
        }

        if (string.Equals(sourcePath, destinationPath, PathNormalizationHelper.PathComparer))
        {
            errors.Add(new LocalizableMessage(MessageCode.SourceDestinationSameDirectory));
        }
        else if (destinationPath.StartsWith(ContainmentPrefixOf(sourcePath), PathNormalizationHelper.PathComparer))
        {
            errors.Add(new LocalizableMessage(MessageCode.DestinationInsideSource));
        }
        else if (
            request is not RestoreBackupRequest
            && sourcePath.StartsWith(ContainmentPrefixOf(destinationPath), PathNormalizationHelper.PathComparer)
        )
        {
            errors.Add(new LocalizableMessage(MessageCode.SourceInsideDestination));
        }
    }

    /// <summary>
    /// Returns the prefix every path contained by <paramref name="path"/> must start with: the path
    /// itself followed by exactly one directory separator.
    /// </summary>
    /// <param name="path">The normalized absolute path to build a containment prefix for.</param>
    /// <returns>The path terminated by exactly one directory separator.</returns>
    private static string ContainmentPrefixOf(string path)
    {
        return path.EndsWith(Path.DirectorySeparatorChar)
            ? path
            : path + Path.DirectorySeparatorChar;
    }

    /// <summary>
    /// Adds the warnings about source entries a create or update will leave out: links, unreadable
    /// folders, names that collide once normalized, and names a manifest cannot record.
    /// </summary>
    /// <param name="snapshot">The walked source.</param>
    /// <param name="warnings">The list the findings are appended to.</param>
    private static void AddSourceWarnings(SourceSnapshot snapshot, List<LocalizableMessage> warnings)
    {
        if (snapshot.LinksWarning is { } linksWarning)
        {
            warnings.Add(linksWarning);
        }

        if (snapshot.InaccessibleDirectories.Count > 0)
        {
            warnings.Add(
                new LocalizableMessage(
                    MessageCode.SourceInaccessibleFoldersFormat,
                    snapshot.InaccessibleDirectories.Count,
                    PathSample.Of(snapshot.InaccessibleDirectories)
                )
            );
        }

        if (snapshot.Collisions.Count > 0)
        {
            warnings.Add(
                new LocalizableMessage(
                    MessageCode.SourceNameCollisionsFormat,
                    snapshot.Collisions.Count,
                    PathSample.Of(snapshot.Collisions.Select(static c => c.SkippedPath))
                )
            );
        }

        List<string> unsupportedNames = [.. snapshot.UnsupportedNames, .. snapshot.UnsupportedDirectories];

        if (unsupportedNames.Count > 0)
        {
            warnings.Add(
                new LocalizableMessage(
                    MessageCode.SourceUnsupportedNamesFormat,
                    unsupportedNames.Count,
                    PathSample.Of(unsupportedNames)
                )
            );
        }
    }

    /// <summary>
    /// Warns when a create is about to delete a backup in the destination folder, or the pack files left
    /// of one, and when that folder cannot be listed to find out.
    /// </summary>
    /// <param name="destinationPath">The normalized destination path.</param>
    /// <param name="warnings">The list the findings are appended to.</param>
    private void CheckReplacedBackup(string destinationPath, List<LocalizableMessage> warnings)
    {
        try
        {
            if (
                fileOperations.DirectoryExists(destinationPath)
                && fileOperations.ContainsOnlyBackupFiles(destinationPath, out var containsBackup)
                && containsBackup
            )
            {
                warnings.Add(new LocalizableMessage(MessageCode.DestinationContainsBackup));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            warnings.Add(new LocalizableMessage(MessageCode.DestinationInvalidFormat, FailureReason.From(exception)));
        }
    }

    /// <summary>
    /// Warns when the destination drive reports less free space than a create is estimated to need.
    /// </summary>
    /// <remarks>
    /// A negative free-space reading means the volume cannot be queried at all, so it is left alone
    /// rather than treated as full.
    /// </remarks>
    /// <param name="totalBytes">The total size of the files to back up.</param>
    /// <param name="destinationPath">The normalized destination path.</param>
    /// <param name="warnings">The list the findings are appended to.</param>
    private void CheckFreeSpace(long totalBytes, string destinationPath, List<LocalizableMessage> warnings)
    {
        var destinationDrive = systemStorage.GetPathRoot(destinationPath);
        if (string.IsNullOrEmpty(destinationDrive) || !systemStorage.IsDriveReady(destinationDrive))
        {
            return;
        }

        var requiredSpace = (long)(totalBytes * 1.2);
        var available = systemStorage.GetAvailableFreeSpace(destinationPath);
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
    }

    /// <summary>
    /// Warns when a large create targets a FAT32 drive, whose per-folder entry limit the chunks
    /// directory can exceed part-way through the backup.
    /// </summary>
    /// <param name="totalBytes">The total size of the files to back up.</param>
    /// <param name="destinationPath">The normalized destination path.</param>
    /// <param name="warnings">The list the findings are appended to.</param>
    private void CheckFatDestination(long totalBytes, string destinationPath, List<LocalizableMessage> warnings)
    {
        var estimatedPacks =
            (totalBytes / BackupConstants.MaximumPackSize) + Math.Sign(totalBytes % BackupConstants.MaximumPackSize);

        var destinationDrive = systemStorage.GetPathRoot(destinationPath);
        if (string.IsNullOrEmpty(destinationDrive) || estimatedPacks <= FatPackFileLimit)
        {
            return;
        }

        if (IsFatFormat(systemStorage.GetDriveFormat(destinationDrive)))
        {
            warnings.Add(new LocalizableMessage(MessageCode.FatFileSystemWarning));
        }
    }

    /// <summary>
    /// Determines whether a drive format names a FAT file system as the host reports it: <c>FAT</c>,
    /// <c>FAT16</c>, or <c>FAT32</c> on Windows, <c>vfat</c> or <c>msdos</c> on Linux, and
    /// <c>msdos</c> on macOS. exFAT has no such per-folder limit and is not matched.
    /// </summary>
    /// <param name="format">The drive format reported by the host, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the format names a FAT file system.</returns>
    private static bool IsFatFormat(string? format)
    {
        return format is not null
            && (
                format.StartsWith("FAT", StringComparison.OrdinalIgnoreCase)
                || format.Equals("vfat", StringComparison.OrdinalIgnoreCase)
                || format.Equals("msdos", StringComparison.OrdinalIgnoreCase)
            );
    }

    /// <summary>
    /// Warns when a restore is about to write into an existing destination other users can open.
    /// </summary>
    /// <remarks>
    /// A restore creates its own folders for their owner only, but an existing one keeps its permissions,
    /// and the files in it are restored with the permissions they had, which may have been private only
    /// because of the folder they were in. A folder whose permissions cannot be read counts as one other
    /// users can open, so the failure neither hides the risk nor stops the checks that follow.
    /// </remarks>
    /// <param name="destinationPath">The normalized destination path.</param>
    /// <param name="warnings">The list the findings are appended to.</param>
    private void CheckDestinationAccess(string destinationPath, List<LocalizableMessage> warnings)
    {
        if (fileOperations.DirectoryExists(destinationPath) && this.MayBeOpenToOtherUsers(destinationPath))
        {
            warnings.Add(new LocalizableMessage(MessageCode.DestinationOpenToOtherUsers));
        }
    }

    /// <summary>
    /// Determines whether other users may be able to open an existing folder.
    /// </summary>
    /// <param name="directoryPath">The folder to inspect.</param>
    /// <returns><see langword="true"/> unless its permissions are known to keep other users out.</returns>
    private bool MayBeOpenToOtherUsers(string directoryPath)
    {
        try
        {
            return fileOperations.IsOpenToOtherUsers(directoryPath);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return true;
        }
    }

    /// <summary>
    /// Warns when a restore is about to write into a destination that already holds files, and when that
    /// destination could not be read completely to find out.
    /// </summary>
    /// <remarks>
    /// The listing gives the number of files, but it passes over a folder it is denied and fails as a whole
    /// on any other folder it cannot open. A walk that records such folders tells whether some were missed,
    /// and gives the number of files when the listing fails.
    /// </remarks>
    /// <param name="destinationPath">The normalized destination path.</param>
    /// <param name="warnings">The list the findings are appended to.</param>
    /// <param name="cancellationToken">A token to cancel the listing and the walk.</param>
    /// <returns>A task that completes once the destination has been listed and walked.</returns>
    private async Task CheckExistingDestinationFilesAsync(
        string destinationPath,
        List<LocalizableMessage> warnings,
        CancellationToken cancellationToken
    )
    {
        if (!fileOperations.DirectoryExists(destinationPath))
        {
            return;
        }

        var listedFiles = await this.CountListedFilesAsync(destinationPath, cancellationToken);
        var scan = await this.TryScanDestinationAsync(destinationPath, cancellationToken);
        var existingFiles = listedFiles ?? scan?.Files.Count ?? 0;

        if (existingFiles > 0)
        {
            warnings.Add(
                new LocalizableMessage(MessageCode.DestinationExistingFilesFormat, existingFiles)
            );
        }

        if (
            listedFiles is null
            || scan is null
            || scan.InaccessibleDirectories.Any(directory => this.RestoreMayWriteInto(destinationPath, directory))
        )
        {
            warnings.Add(new LocalizableMessage(MessageCode.DestinationNotFullyRead));
        }
    }

    /// <summary>
    /// Counts the files the listing of a restore destination returns.
    /// </summary>
    /// <param name="destinationPath">The normalized destination path.</param>
    /// <param name="cancellationToken">A token to cancel the listing.</param>
    /// <returns>The number of files, or <see langword="null"/> when the listing fails.</returns>
    private async Task<int?> CountListedFilesAsync(string destinationPath, CancellationToken cancellationToken)
    {
        try
        {
            return (await fileOperations.GetFilesAsync(destinationPath, cancellationToken)).Length;
        }
        catch (Exception exception)
            when (exception is not OutOfMemoryException and not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>
    /// Walks a restore destination, recording the folders that cannot be listed.
    /// </summary>
    /// <param name="destinationPath">The normalized destination path.</param>
    /// <param name="cancellationToken">A token to cancel the walk.</param>
    /// <returns>The outcome of the walk, or <see langword="null"/> when it fails.</returns>
    private async Task<DirectoryScan?> TryScanDestinationAsync(string destinationPath, CancellationToken cancellationToken)
    {
        try
        {
            return await directoryScanService.ScanDirectoryAsync(destinationPath, cancellationToken);
        }
        catch (Exception exception)
            when (exception is not OutOfMemoryException and not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>
    /// Determines whether a restore could replace files in a folder of its destination that could not be
    /// listed.
    /// </summary>
    /// <remarks>
    /// A restore refuses names the system cannot reach by their path and folders at or below a reparse
    /// point, so an unlisted folder of either kind hides no file it could replace. A folder that cannot be
    /// inspected counts as one the restore could write into.
    /// </remarks>
    /// <param name="destinationPath">The normalized destination path.</param>
    /// <param name="directory">The folder below the destination that could not be listed.</param>
    /// <returns><see langword="true"/> unless the restore is known to refuse the folder.</returns>
    private bool RestoreMayWriteInto(string destinationPath, InaccessibleDirectory directory)
    {
        if (directory.Error is UnreachableNameException)
        {
            return false;
        }

        try
        {
            for (
                var current = directory.Path;
                current is not null && current.Length > destinationPath.Length;
                current = Path.GetDirectoryName(current)
            )
            {
                if (fileOperations.IsReparsePoint(current))
                {
                    return false;
                }
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return true;
        }

        return true;
    }

    /// <summary>
    /// Warns when a create is about to protect an archive with a weak password.
    /// </summary>
    /// <remarks>
    /// Only a create is checked: every other operation is opening an archive whose password was
    /// already chosen, so warning about it would be advice the user can no longer act on.
    /// </remarks>
    /// <param name="request">The create request carrying the chosen password.</param>
    /// <param name="warnings">The list the findings are appended to.</param>
    private void CheckPasswordStrength(CreateBackupRequest request, List<LocalizableMessage> warnings)
    {
        if (passwordService.AnalyzePasswordStrength(request.Password) < PasswordStrength.Good)
        {
            warnings.Add(new LocalizableMessage(MessageCode.WeakPasswordWarning));
        }
    }

    /// <summary>
    /// Checks the password of a create against known data breaches.
    /// </summary>
    /// <remarks>
    /// Whatever keeps the check from completing, other than a cancellation the caller asked for, reads
    /// as <see cref="PasswordBreachStatus.Unavailable"/> and never as
    /// <see cref="PasswordBreachStatus.NotBreached"/>, so the user is always asked before a backup is
    /// written with a password that was not checked.
    /// </remarks>
    /// <param name="request">The create request carrying the chosen password.</param>
    /// <param name="cancellationToken">A token to cancel the check.</param>
    /// <returns>The outcome of the check.</returns>
    private async Task<PasswordBreachStatus> GetPasswordBreachStatusAsync(
        CreateBackupRequest request,
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await passwordService.CheckPasswordBreachAsync(request.Password, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return PasswordBreachStatus.Unavailable;
        }
    }
}
