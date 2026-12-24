using System.IO.Enumeration;

using BackupZCrypt.Application.FileSystem;

namespace BackupZCrypt.Infrastructure.FileSystem;

/// <summary>
/// File-system implementation of <see cref="IDirectoryScanService"/> backed by <see cref="System.IO"/>.
/// </summary>
internal sealed class DirectoryScanService : IDirectoryScanService
{
    /// <summary>
    /// Walks the tree under <paramref name="directoryPath"/> on a background thread, one folder at a
    /// time, so a folder that cannot be listed is recorded and skipped instead of hiding the rest of
    /// the tree or failing the whole walk. Only a failure to list the root itself propagates.
    /// </summary>
    /// <remarks>
    /// Only symbolic links and junctions are left out. Other reparse points — cloud placeholders,
    /// deduplicated or compacted files — hold the file's own data and are walked like any other entry.
    /// A reparse point whose link target cannot be read is treated as a link and left out. A folder whose
    /// path does not reach it, as <see cref="HostFileName.IsReachable"/> tells, is recorded as one that cannot
    /// be listed, because listing that path would list another folder or none.
    /// </remarks>
    /// <param name="directoryPath">The root directory to walk.</param>
    /// <param name="cancellationToken">A token to cancel the walk.</param>
    /// <returns>The files and folders found and the entries that were skipped.</returns>
    /// <exception cref="UnauthorizedAccessException">The root directory itself cannot be listed.</exception>
    /// <exception cref="IOException">The root directory cannot be opened.</exception>
    public Task<DirectoryScan> ScanDirectoryAsync(
        string directoryPath,
        CancellationToken cancellationToken = default
    )
    {
        return Task.Run(() => ScanDirectory(directoryPath, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Walks the tree depth-first with an explicit stack, listing one folder at a time.
    /// </summary>
    /// <param name="root">The root directory to walk.</param>
    /// <param name="cancellationToken">A token to cancel the walk.</param>
    /// <returns>The files and folders found and the entries that were skipped.</returns>
    private static DirectoryScan ScanDirectory(string root, CancellationToken cancellationToken)
    {
        List<ScannedFile> files = [];
        List<string> emptyDirectories = [];
        List<InaccessibleDirectory> inaccessibleDirectories = [];
        List<string> skippedLinks = [];
        var pending = new Stack<string>();

        AddEntries(root, ListDirectory(root), isRoot: true);

        while (pending.TryPop(out var directory))
        {
            cancellationToken.ThrowIfCancellationRequested();

            List<ScannedEntry> entries;
            try
            {
                entries = ListDirectory(directory);
            }
            catch (Exception exception)
                when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                inaccessibleDirectories.Add(new InaccessibleDirectory(directory, exception));
                continue;
            }

            AddEntries(directory, entries, isRoot: false);
        }

        return new DirectoryScan(files, emptyDirectories, inaccessibleDirectories, skippedLinks);

        void AddEntries(string directory, List<ScannedEntry> entries, bool isRoot)
        {
            var keptEntries = 0;

            foreach (var entry in entries)
            {
                if (entry.IsLink)
                {
                    skippedLinks.Add(entry.FullPath);
                }
                else if (entry.IsDirectory)
                {
                    if (HostFileName.IsReachable(Path.GetFileName(entry.FullPath)))
                    {
                        pending.Push(entry.FullPath);
                    }
                    else
                    {
                        inaccessibleDirectories.Add(new InaccessibleDirectory(entry.FullPath, new UnreachableNameException()));
                    }

                    keptEntries++;
                }
                else
                {
                    files.Add(new ScannedFile(entry.FullPath, entry.Length, entry.LastWriteTimeUtc));
                    keptEntries++;
                }
            }

            if (!isRoot && keptEntries is 0)
            {
                emptyDirectories.Add(directory);
            }
        }
    }

    /// <summary>
    /// Lists the immediate entries of one folder, surfacing any failure to open or read it.
    /// </summary>
    /// <param name="directory">The folder to list.</param>
    /// <returns>The folder's entries.</returns>
    private static List<ScannedEntry> ListDirectory(string directory)
    {
        var enumerable = new FileSystemEnumerable<ScannedEntry>(
            directory,
            static (ref entry) =>
            {
                var fullPath = entry.ToFullPath();
                var isLink =
                    entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && IsLinkReparsePoint(fullPath, entry.IsDirectory);

                return entry.IsDirectory || isLink
                    ? new ScannedEntry(fullPath, entry.IsDirectory, isLink, 0, default)
                    : new ScannedEntry(fullPath, false, false, entry.Length, ModificationTime.Read(ref entry));
            },
            new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = false,
                AttributesToSkip = FileAttributes.None,
                ReturnSpecialDirectories = false,
            }
        );

        return [.. enumerable];
    }

    /// <summary>
    /// Determines whether a reparse point is a symbolic link or junction rather than a file whose data
    /// merely lives behind a filter, such as a cloud placeholder.
    /// </summary>
    /// <param name="fullPath">The full path of the reparse point.</param>
    /// <param name="isDirectory">Whether the entry is a folder.</param>
    /// <returns><see langword="true"/> when the entry links to another location.</returns>
    private static bool IsLinkReparsePoint(string fullPath, bool isDirectory)
    {
        try
        {
            FileSystemInfo info = isDirectory ? new DirectoryInfo(fullPath) : new FileInfo(fullPath);
            return info.LinkTarget is not null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>
    /// One entry found while walking a folder.
    /// </summary>
    /// <param name="FullPath">The entry's full path.</param>
    /// <param name="IsDirectory">Whether the entry is a folder.</param>
    /// <param name="IsLink">Whether the entry is a symbolic link or junction.</param>
    /// <param name="Length">The size of a regular file as listed, or zero for anything else.</param>
    /// <param name="LastWriteTimeUtc">The last modification time of a regular file as listed, in UTC.</param>
    private readonly record struct ScannedEntry(
        string FullPath,
        bool IsDirectory,
        bool IsLink,
        long Length,
        DateTime LastWriteTimeUtc
    );
}
