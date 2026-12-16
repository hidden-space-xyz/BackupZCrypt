namespace BackupZCrypt.Application.Common;

/// <summary>
/// The immutable outcome of a completed create, update, restore, or verify operation, including
/// timing, counts, and any accumulated errors and warnings.
/// </summary>
public sealed record class BackupResult
{
    /// <summary>
    /// Initializes a new instance of the <see cref="BackupResult"/> class.
    /// </summary>
    /// <param name="elapsedTime">The total time the operation took.</param>
    /// <param name="totalBytes">The total number of bytes processed.</param>
    /// <param name="processedFiles">The number of files processed successfully.</param>
    /// <param name="totalFiles">The total number of files in the operation.</param>
    /// <param name="errors">The errors that occurred, if any.</param>
    /// <param name="warnings">The warnings that were raised, if any.</param>
    /// <param name="update">What an update did to the files the backup already held, or <see langword="null"/> for any other operation.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="elapsedTime"/> is negative, a byte or file count is negative, or
    /// <paramref name="processedFiles"/> exceeds <paramref name="totalFiles"/>.
    /// </exception>
    public BackupResult(
        TimeSpan elapsedTime,
        long totalBytes,
        int processedFiles,
        int totalFiles,
        IEnumerable<LocalizableMessage>? errors = null,
        IEnumerable<LocalizableMessage>? warnings = null,
        UpdateSummary? update = null
    )
    {
        ValidateInputs(elapsedTime, totalBytes, processedFiles, totalFiles);

        this.ElapsedTime = elapsedTime;
        this.TotalBytes = totalBytes;
        this.ProcessedFiles = processedFiles;
        this.TotalFiles = totalFiles;
        this.Errors = errors?.ToArray() ?? Array.Empty<LocalizableMessage>();
        this.Warnings = warnings?.ToArray() ?? Array.Empty<LocalizableMessage>();
        this.Update = update;
    }

    /// <summary>
    /// Gets a value indicating whether the operation completed successfully: every file was
    /// processed and nothing was recorded against it.
    /// </summary>
    public bool IsSuccess => this.Errors.Count is 0 && this.ProcessedFiles == this.TotalFiles;

    /// <summary>
    /// Gets the total time the operation took.
    /// </summary>
    public TimeSpan ElapsedTime { get; }

    /// <summary>
    /// Gets the total number of bytes processed.
    /// </summary>
    public long TotalBytes { get; }

    /// <summary>
    /// Gets the number of files processed successfully.
    /// </summary>
    public int ProcessedFiles { get; }

    /// <summary>
    /// Gets the total number of files in the operation.
    /// </summary>
    public int TotalFiles { get; }

    /// <summary>
    /// Gets what an update did to the files the backup already held, or <see langword="null"/> when
    /// the operation was not an update. Its presence, not its counts, tells an update apart: an update
    /// can rewrite every file and remove none.
    /// </summary>
    public UpdateSummary? Update { get; }

    /// <summary>
    /// Gets the errors that occurred during the operation, if any.
    /// </summary>
    public IReadOnlyList<LocalizableMessage> Errors { get; }

    /// <summary>
    /// Gets the warnings that were raised during the operation, if any.
    /// </summary>
    public IReadOnlyList<LocalizableMessage> Warnings { get; }

    /// <summary>
    /// Guards the constructor arguments, rejecting negative values and a processed file count
    /// that exceeds the total.
    /// </summary>
    /// <param name="elapsedTime">The total time the operation took.</param>
    /// <param name="totalBytes">The total number of bytes processed.</param>
    /// <param name="processedFiles">The number of files processed successfully.</param>
    /// <param name="totalFiles">The total number of files in the operation.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A value is negative or <paramref name="processedFiles"/> exceeds <paramref name="totalFiles"/>.
    /// </exception>
    private static void ValidateInputs(
        TimeSpan elapsedTime,
        long totalBytes,
        int processedFiles,
        int totalFiles
    )
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(elapsedTime, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfNegative(totalBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(processedFiles);
        ArgumentOutOfRangeException.ThrowIfNegative(totalFiles);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(processedFiles, totalFiles);
    }
}
