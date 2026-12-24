using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Engine;

/// <summary>
/// Walks a source folder once and turns what it finds into the manifest-ready view a create or
/// update works from: every regular file with its canonical manifest path, the empty folders to
/// recreate, and every entry that cannot be backed up together with the reason, so nothing the user
/// selected is left out silently.
/// </summary>
internal static class SourceScanner
{
    /// <summary>
    /// Walks the source folder and classifies everything below it.
    /// </summary>
    /// <param name="directoryScanService">The service used to walk the folder.</param>
    /// <param name="sourcePath">The normalized source folder.</param>
    /// <param name="cancellationToken">A token to cancel the walk.</param>
    /// <returns>The snapshot, or <see langword="null"/> when the folder does not exist.</returns>
    /// <exception cref="UnauthorizedAccessException">The source folder itself cannot be listed.</exception>
    /// <exception cref="IOException">The source folder itself cannot be opened.</exception>
    internal static async Task<SourceSnapshot?> ScanAsync(
        IDirectoryScanService directoryScanService,
        string sourcePath,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(directoryScanService);

        DirectoryScan scan;
        try
        {
            scan = await directoryScanService
                .ScanDirectoryAsync(sourcePath, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }

        List<LocalizableMessage> errors = [];
        List<string> leftOut = [.. scan.InaccessibleDirectories.Select(static d => d.Path)];

        List<string> inaccessibleDirectories = [];
        foreach (var directory in scan.InaccessibleDirectories.OrderBy(static d => d.Path, StringComparer.Ordinal))
        {
            var relative = DisplayPath(sourcePath, directory.Path);
            inaccessibleDirectories.Add(relative);
            errors.Add(
                new LocalizableMessage(
                    MessageCode.InaccessibleFolderFormat,
                    relative,
                    FailureReason.From(directory.Error)
                )
            );
        }

        List<SourceFile> candidates = [];
        List<string> unsupportedNames = [];

        foreach (var file in scan.Files)
        {
            var display = DisplayPath(sourcePath, file.FullPath);

            if (TryGetManifestPath(sourcePath, file.FullPath, out var manifestPath))
            {
                candidates.Add(new SourceFile(file.FullPath, manifestPath, display, file.Length, file.LastWriteTimeUtc));
            }
            else
            {
                unsupportedNames.Add(display);
                leftOut.Add(file.FullPath);
            }
        }

        HashSet<string> emptyDirectories = new(StringComparer.Ordinal);
        List<string> unsupportedDirectories = [];

        foreach (var directory in scan.EmptyDirectories)
        {
            if (TryGetManifestPath(sourcePath, directory, out var manifestPath))
            {
                _ = emptyDirectories.Add(manifestPath);
            }
            else
            {
                unsupportedDirectories.Add(DisplayPath(sourcePath, directory));
                leftOut.Add(directory);
            }
        }

        unsupportedNames.Sort(StringComparer.Ordinal);
        unsupportedDirectories.Sort(StringComparer.Ordinal);
        errors.AddRange(
            unsupportedNames
                .Concat(unsupportedDirectories)
                .Select(static name => new LocalizableMessage(
                    MessageCode.FileBackupErrorFormat,
                    name,
                    new LocalizableMessage(MessageCode.ReasonNameNotSupported)
                ))
        );

        candidates.Sort(
            static (left, right) =>
            {
                var byManifestPath = string.CompareOrdinal(left.RelativePath, right.RelativePath);
                return byManifestPath is not 0
                    ? byManifestPath
                    : string.CompareOrdinal(left.DisplayPath, right.DisplayPath);
            }
        );

        List<SourceFile> files = [];
        List<NameCollision> collisions = [];

        foreach (var candidate in candidates)
        {
            if (
                files.Count > 0
                && string.Equals(files[^1].RelativePath, candidate.RelativePath, StringComparison.Ordinal)
            )
            {
                collisions.Add(new NameCollision(candidate.DisplayPath, files[^1].DisplayPath));
                errors.Add(
                    new LocalizableMessage(
                        MessageCode.NameCollisionFormat,
                        candidate.DisplayPath,
                        files[^1].DisplayPath
                    )
                );
                continue;
            }

            files.Add(candidate);
        }

        List<string> skippedLinks =
        [
            .. scan
                .SkippedLinks.Select(link => DisplayPath(sourcePath, link))
                .Order(StringComparer.Ordinal),
        ];

        return new SourceSnapshot(
            files,
            [.. emptyDirectories.Order(StringComparer.Ordinal)],
            inaccessibleDirectories,
            skippedLinks,
            collisions,
            unsupportedNames,
            unsupportedDirectories,
            [
                .. leftOut
                    .Select(path => FindRecordableParent(sourcePath, path))
                    .OfType<string>()
                    .Distinct(StringComparer.Ordinal),
            ],
            errors
        );
    }

    /// <summary>
    /// Converts a path under the source into its canonical manifest form and checks its structure and that the
    /// path reaches the entry.
    /// </summary>
    /// <param name="sourcePath">The source folder.</param>
    /// <param name="fullPath">The entry below the source folder.</param>
    /// <param name="manifestPath">The canonical manifest path when the name can be recorded.</param>
    /// <returns><see langword="true"/> when the entry can be read and recorded in a manifest.</returns>
    private static bool TryGetManifestPath(
        string sourcePath,
        string fullPath,
        out string manifestPath
    )
    {
        manifestPath = string.Empty;

        if (!HostFileName.IsReachable(Path.GetFileName(fullPath)))
        {
            return false;
        }

        try
        {
            string candidate = ManifestPathPolicy.ToManifestPath(MakeRelative(sourcePath, fullPath));
            ManifestPathPolicy.ValidateRelative(candidate);
            manifestPath = candidate;
            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    /// <summary>
    /// Expresses an entry relative to the source, keeping its name exactly as listed.
    /// </summary>
    /// <remarks>
    /// <see cref="Path.GetRelativePath(string, string)"/> resolves both paths first, which drops the spaces and
    /// dots a name ends with on Windows, so it only serves for an entry that is not below the source.
    /// </remarks>
    /// <param name="sourcePath">The source folder.</param>
    /// <param name="fullPath">The entry.</param>
    /// <returns>The relative path.</returns>
    private static string MakeRelative(string sourcePath, string fullPath)
    {
        string prefix = Path.EndsInDirectorySeparator(sourcePath) ? sourcePath : sourcePath + Path.DirectorySeparatorChar;

        return fullPath.Length > prefix.Length && fullPath.StartsWith(prefix, StringComparison.Ordinal)
            ? fullPath[prefix.Length..]
            : Path.GetRelativePath(sourcePath, fullPath);
    }

    /// <summary>
    /// Finds the nearest folder above an entry that a manifest can record.
    /// </summary>
    /// <param name="sourcePath">The source folder.</param>
    /// <param name="fullPath">The entry below the source folder.</param>
    /// <returns>
    /// The folder's canonical manifest path, or <see langword="null"/> when there is none below the source
    /// folder.
    /// </returns>
    private static string? FindRecordableParent(string sourcePath, string fullPath)
    {
        var directory = Path.GetDirectoryName(fullPath);

        while (directory is not null && directory.Length > sourcePath.Length)
        {
            if (TryGetManifestPath(sourcePath, directory, out var manifestPath))
            {
                return manifestPath;
            }

            directory = Path.GetDirectoryName(directory);
        }

        return null;
    }

    /// <summary>
    /// Expresses an entry below the source relative to it, as the user reads it in messages.
    /// </summary>
    /// <param name="sourcePath">The source folder.</param>
    /// <param name="fullPath">The entry below the source folder.</param>
    /// <returns>The relative path, or the full path when it cannot be made relative.</returns>
    private static string DisplayPath(
        string sourcePath,
        string fullPath
    )
    {
        try
        {
            return MakeRelative(sourcePath, fullPath);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException)
        {
            return fullPath;
        }
    }
}

/// <summary>
/// One regular file below the source folder that can be recorded in a manifest.
/// </summary>
/// <param name="FullPath">The file's full path.</param>
/// <param name="RelativePath">The canonical manifest path.</param>
/// <param name="DisplayPath">The path relative to the source, as the user reads it.</param>
/// <param name="Length">The file size the directory listing reported, used only for estimates.</param>
/// <param name="LastWriteTimeUtc">The modification time the directory listing reported, in UTC, used only for estimates.</param>
internal sealed record class SourceFile(
    string FullPath,
    string RelativePath,
    string DisplayPath,
    long Length = 0,
    DateTime LastWriteTimeUtc = default
);

/// <summary>
/// A file left out because its name only differs from another file's in its Unicode form.
/// </summary>
/// <param name="SkippedPath">The path of the file left out.</param>
/// <param name="KeptPath">The path of the file kept under the shared name.</param>
internal sealed record class NameCollision(string SkippedPath, string KeptPath);

/// <summary>
/// What a create or update works from after walking the source folder.
/// </summary>
/// <param name="Files">The files to back up, ordered by canonical manifest path.</param>
/// <param name="EmptyDirectories">The canonical paths of the empty folders to recreate.</param>
/// <param name="InaccessibleDirectories">The relative paths of the folders that could not be read.</param>
/// <param name="SkippedLinks">The relative paths of the links that were not followed.</param>
/// <param name="Collisions">The files left out because of a name collision.</param>
/// <param name="UnsupportedNames">The relative paths of the files whose names cannot be opened or recorded.</param>
/// <param name="UnsupportedDirectories">The relative paths of the empty folders whose names cannot be recorded.</param>
/// <param name="IncompleteDirectories">
/// The canonical paths of the folders the walk left something out of, which have to be recreated even
/// when nothing in them is backed up.
/// </param>
/// <param name="Errors">The per-folder and per-file problems found while walking, ready to report.</param>
internal sealed record class SourceSnapshot(
    IReadOnlyList<SourceFile> Files,
    IReadOnlyList<string> EmptyDirectories,
    IReadOnlyList<string> InaccessibleDirectories,
    IReadOnlyList<string> SkippedLinks,
    IReadOnlyList<NameCollision> Collisions,
    IReadOnlyList<string> UnsupportedNames,
    IReadOnlyList<string> UnsupportedDirectories,
    IReadOnlyList<string> IncompleteDirectories,
    IReadOnlyList<LocalizableMessage> Errors
)
{
    /// <summary>
    /// Gets the warning that reports the links left out, or <see langword="null"/> when there are none.
    /// </summary>
    public LocalizableMessage? LinksWarning =>
        this.SkippedLinks.Count is 0
            ? null
            : new LocalizableMessage(
                MessageCode.SourceLinksSkippedFormat,
                this.SkippedLinks.Count,
                PathSample.Of(this.SkippedLinks)
            );

    /// <summary>
    /// Gets the total size of the files to back up as the directory listing reported it, saturating
    /// at <see cref="long.MaxValue"/> instead of overflowing. It only feeds estimates such as progress
    /// totals and free-space warnings.
    /// </summary>
    public long TotalLength =>
        this.Files.Aggregate(
            0L,
            static (total, file) => file.Length > long.MaxValue - total ? long.MaxValue : total + Math.Max(file.Length, 0)
        );

    /// <summary>
    /// Determines whether a recorded file missing from <see cref="Files"/> may still be in the source: it lies
    /// inside a folder the walk could not read, or the walk found it but its name keeps it from being read.
    /// </summary>
    /// <param name="manifestPath">The canonical manifest path to test.</param>
    /// <returns><see langword="true"/> when nothing says that the file was deleted.</returns>
    public bool MayStillExist(string manifestPath)
    {
        ArgumentNullException.ThrowIfNull(manifestPath);

        return this.IsInsideInaccessibleDirectory(manifestPath)
            || this.UnsupportedNames.Any(name => IsRecordedAs(manifestPath, name));
    }

    /// <summary>
    /// Determines whether a manifest path lies inside a folder the walk could not read, which means
    /// its absence from the source says nothing about whether it still exists.
    /// </summary>
    /// <remarks>
    /// A folder whose name a manifest cannot record, such as one that is not valid Unicode, cannot
    /// hold a manifest path either, so it is passed over.
    /// </remarks>
    /// <param name="manifestPath">The canonical manifest path to test.</param>
    /// <returns><see langword="true"/> when the path is below an unreadable folder.</returns>
    public bool IsInsideInaccessibleDirectory(string manifestPath)
    {
        ArgumentNullException.ThrowIfNull(manifestPath);

        return this.InaccessibleDirectories.Any(directory => IsBelow(manifestPath, directory));
    }

    /// <summary>
    /// Determines whether a manifest path is the one a file given relative to the source is recorded under.
    /// </summary>
    /// <param name="manifestPath">The canonical manifest path to test.</param>
    /// <param name="file">The file, relative to the source, with host separators.</param>
    /// <returns><see langword="true"/> when the path names the file.</returns>
    private static bool IsRecordedAs(string manifestPath, string file)
    {
        try
        {
            return string.Equals(manifestPath, ManifestPathPolicy.ToManifestPath(file), StringComparison.Ordinal);
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    /// <summary>
    /// Determines whether a manifest path lies below a folder given relative to the source.
    /// </summary>
    /// <param name="manifestPath">The canonical manifest path to test.</param>
    /// <param name="directory">The folder, relative to the source, with host separators.</param>
    /// <returns><see langword="true"/> when the path is below the folder.</returns>
    private static bool IsBelow(string manifestPath, string directory)
    {
        try
        {
            return manifestPath.StartsWith(
                ManifestPathPolicy.ToManifestPath(directory) + "/",
                PathNormalizationHelper.PathComparer
            );
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }
}
