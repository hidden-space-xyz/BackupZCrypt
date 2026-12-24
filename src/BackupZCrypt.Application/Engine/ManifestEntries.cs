using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Engine;

/// <summary>
/// The checks and projections every operation applies to manifest entries: validating what a
/// manifest records before anything acts on it, and relating an entry to the file it describes.
/// </summary>
internal static class ManifestEntries
{
    /// <summary>
    /// Validates every entry path and chunk reference a manifest records, before any file is created,
    /// read, or overwritten.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This runs as one up-front sweep so a malformed or crafted manifest is rejected before a restore
    /// creates a directory, before a verify reads a chunk, and before an update rewrites the manifest.
    /// A chunk hash needs no check here: the manifest reader accepts only the canonical form of one.
    /// </para>
    /// <para>
    /// Paths are recorded in a single canonical form, so two entries are duplicates when their paths
    /// are identical. Paths that only differ in letter case are distinct files on the system that wrote
    /// them; a restore onto a system that ignores case reports the clash for the second file instead of
    /// rejecting the whole archive.
    /// </para>
    /// </remarks>
    /// <param name="manifestFiles">The manifest entries to validate.</param>
    /// <exception cref="InvalidDataException">
    /// An entry path is invalid or duplicated, a chunk size is impossible, a chunk names a malformed
    /// pack or lies outside a pack, or one chunk hash is recorded with two sizes or locations.
    /// </exception>
    internal static void Validate(
        IReadOnlyList<ChunkManifestFileEntry> manifestFiles
    )
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);
        Dictionary<ChunkHash, ChunkManifestChunkRef> chunks = [];

        foreach (var file in manifestFiles)
        {
            ManifestPathPolicy.ValidateRelative(file.OriginalPath);
            if (!paths.Add(file.OriginalPath))
            {
                throw new InvalidDataException("Manifest contains duplicate file paths.");
            }

            ValidateChunks(file, chunks);
        }
    }

    /// <summary>
    /// Validates the chunk references of one manifest entry against the references already recorded
    /// for the same chunks by other entries.
    /// </summary>
    /// <param name="file">The manifest entry whose chunks are validated.</param>
    /// <param name="chunks">The reference recorded for every chunk hash seen so far, extended with this entry's chunks.</param>
    /// <exception cref="InvalidDataException">
    /// A chunk size is impossible, a chunk names a malformed pack or lies outside a pack, or one chunk
    /// hash is recorded with two sizes or locations.
    /// </exception>
    private static void ValidateChunks(ChunkManifestFileEntry file, Dictionary<ChunkHash, ChunkManifestChunkRef> chunks)
    {
        foreach (var chunk in file.Chunks)
        {
            if (chunk.Size is <= 0 or > BackupConstants.MaximumChunkSize)
            {
                throw new InvalidDataException("Manifest chunk size is outside the supported range.");
            }

            if (!BackupLayout.IsPackName(chunk.Pack))
            {
                throw new InvalidDataException("Manifest chunk names a malformed pack.");
            }

            if (
                chunk.Offset < 0
                || chunk.Length <= 0
                || (long)chunk.Offset + chunk.Length > BackupConstants.MaximumPackSize
            )
            {
                throw new InvalidDataException("Manifest chunk lies outside the bounds of a pack.");
            }

            if (!chunks.TryAdd(chunk.Hash, chunk) && chunks[chunk.Hash] != chunk)
            {
                throw new InvalidDataException("One chunk hash has inconsistent size or location metadata.");
            }
        }
    }

    /// <summary>
    /// Determines whether a recorded entry still describes the file on disk, judged by its size and
    /// modification time, the way most backup tools detect changes without reading the file.
    /// </summary>
    /// <param name="entry">The recorded manifest entry.</param>
    /// <param name="metadata">The file's current metadata.</param>
    /// <returns><see langword="true"/> when the file can be carried over without being read.</returns>
    internal static bool IsUnchanged(ChunkManifestFileEntry entry, FileMetadata metadata)
    {
        return entry.TotalSize == metadata.Size
            && entry.LastWriteTimeUtc.ToUniversalTime().Ticks
                == metadata.LastWriteTimeUtc.ToUniversalTime().Ticks;
    }

    /// <summary>
    /// Attaches the metadata read from the source file to the entry that describes it.
    /// </summary>
    /// <param name="entry">The entry produced by chunking the file, or the recorded one an update carries over.</param>
    /// <param name="metadata">The file's metadata, read before its content.</param>
    /// <returns>The entry carrying the file's modification time and attributes.</returns>
    internal static ChunkManifestFileEntry WithMetadata(ChunkManifestFileEntry entry, FileMetadata metadata)
    {
        var attributes =
            (metadata.IsReadOnly ? ManifestFileAttributes.ReadOnly : ManifestFileAttributes.None)
            | (metadata.IsHidden ? ManifestFileAttributes.Hidden : ManifestFileAttributes.None);

        return entry with
        {
            LastWriteTimeUtc = DateTime.SpecifyKind(metadata.LastWriteTimeUtc, DateTimeKind.Utc),
            Attributes = attributes is ManifestFileAttributes.None ? null : attributes,
            UnixMode = metadata.UnixMode,
        };
    }
}
