namespace BackupZCrypt.Application.FileSystem;

/// <summary>
/// A regular file found while walking a source directory tree, with the size and modification time
/// the directory listing reported for it.
/// </summary>
/// <remarks>
/// The listing hands these values over with the name at no extra cost, so they serve every estimate
/// made before a file is read: progress totals, free space, and how much an update will read. They
/// can lag behind a file another program holds open for writing, so whether a file changed since the
/// last backup is still decided from its metadata read on its own.
/// </remarks>
/// <param name="FullPath">The full path of the file.</param>
/// <param name="Length">The size of the file in bytes, as listed.</param>
/// <param name="LastWriteTimeUtc">The last modification time of the file, in UTC, as listed.</param>
public sealed record class ScannedFile(string FullPath, long Length, DateTime LastWriteTimeUtc);
