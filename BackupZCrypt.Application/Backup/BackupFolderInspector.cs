using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Backup;

/// <summary>
/// Inspects a folder through the file-system port to tell one holding a backup written by this
/// program from one holding user data, using the names <see cref="BackupLayout"/> recognizes.
/// </summary>
internal static class BackupFolderInspector
{
    /// <summary>
    /// Determines whether a folder holds nothing but a backup written by this program: its manifest
    /// and the mirror of it, its chunks directory with pack files only, its lock file, and leftover
    /// temporary files.
    /// </summary>
    /// <param name="fileOperationsService">The service used to list the folder.</param>
    /// <param name="directoryPath">The folder to inspect.</param>
    /// <param name="containsManifest">Receives whether the folder holds a manifest or its mirror.</param>
    /// <returns><see langword="true"/> when every entry belongs to a backup.</returns>
    internal static bool ContainsOnlyBackupFiles(
        this IFileOperationsService fileOperationsService,
        string directoryPath,
        out bool containsManifest
    )
    {
        ArgumentNullException.ThrowIfNull(fileOperationsService);

        containsManifest = false;

        foreach (var name in fileOperationsService.GetDirectoryEntryNames(directoryPath))
        {
            var fullPath = Path.Join(directoryPath, name);

            if ((string.Equals(name, BackupConstants.ManifestFileName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, BackupConstants.ManifestMirrorFileName, StringComparison.OrdinalIgnoreCase))
                && fileOperationsService.FileExists(fullPath))
            {
                containsManifest = true;
                continue;
            }

            if (string.Equals(name, BackupConstants.ChunksDirectoryName, StringComparison.OrdinalIgnoreCase)
                && fileOperationsService.DirectoryExists(fullPath)
                && !fileOperationsService.IsReparsePoint(fullPath)
                && ContainsOnlyPackFiles(fileOperationsService, fullPath))
            {
                continue;
            }

            if ((string.Equals(name, BackupConstants.LockFileName, StringComparison.OrdinalIgnoreCase)
                    || BackupLayout.IsTemporaryFileName(name))
                && fileOperationsService.FileExists(fullPath)
                && !fileOperationsService.IsReparsePoint(fullPath))
            {
                continue;
            }

            return false;
        }

        return true;
    }

    /// <summary>
    /// Determines whether a chunks directory holds only pack, quarantined pack, and temporary files.
    /// </summary>
    /// <param name="fileOperationsService">The service used to list the folder.</param>
    /// <param name="chunksDirectory">The chunks directory to inspect.</param>
    /// <returns><see langword="true"/> when every entry is a file this program writes there.</returns>
    private static bool ContainsOnlyPackFiles(
        IFileOperationsService fileOperationsService,
        string chunksDirectory
    )
    {
        return fileOperationsService
            .GetDirectoryEntryNames(chunksDirectory)
            .All(static name =>
                BackupLayout.IsPackFileName(name)
                || BackupLayout.IsQuarantinedPackFileName(name)
                || BackupLayout.IsTemporaryFileName(name)
            );
    }
}
