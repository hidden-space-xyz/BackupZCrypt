namespace BackupZCrypt.Domain.Archive;

/// <summary>
/// Well-known names and extensions used by the backup file format and layout.
/// </summary>
public static class BackupConstants
{
    /// <summary>
    /// The maximum plaintext size of one content-defined chunk (4 MiB). This is part of the
    /// on-disk format: readers use it to reject impossible manifest entries and oversized chunk
    /// files before allocating memory for them.
    /// </summary>
    public const int MaximumChunkSize = 4 * 1024 * 1024;

    /// <summary>
    /// The largest size of a pack file (16 MiB), the unit stored chunks are written to disk in. A pack
    /// is closed before the next stored chunk would take it past this size and is then padded, so no
    /// pack, padding included, ever exceeds it. This is part of the on-disk format: readers reject a
    /// chunk location that reaches beyond it.
    /// </summary>
    public const int MaximumPackSize = 16 * 1024 * 1024;

    /// <summary>
    /// The file extension used for backup artifacts produced by this tool.
    /// </summary>
    public const string AppFileExtension = ".bzc";

    /// <summary>
    /// The file name of the encrypted manifest that stores restore metadata.
    /// </summary>
    public const string ManifestFileName = "manifest" + AppFileExtension;

    /// <summary>
    /// The file name of the mirror of the manifest: the same manifest encrypted again under its own
    /// nonce, written after the manifest so a backup still opens when one of the two is damaged.
    /// </summary>
    public const string ManifestMirrorFileName = "manifest-mirror" + AppFileExtension;

    /// <summary>
    /// The name of the directory that holds the pack files the encrypted chunks are stored in.
    /// </summary>
    public const string ChunksDirectoryName = "chunks";

    /// <summary>
    /// The name of the lock file a create or update holds open in the backup folder, so a second
    /// operation on the same backup is refused instead of interleaving its writes.
    /// </summary>
    public const string LockFileName = "backup.lock";

    /// <summary>
    /// The extension of the randomly named temporary files written next to their final path and
    /// renamed into place once complete.
    /// </summary>
    public const string TemporaryFileExtension = ".tmp";

    /// <summary>
    /// The extension appended to a pack file holding a chunk that failed authentication during
    /// verification, which sets it aside so the next update regenerates its chunks from the source.
    /// </summary>
    public const string QuarantineExtension = ".corrupt";
}
