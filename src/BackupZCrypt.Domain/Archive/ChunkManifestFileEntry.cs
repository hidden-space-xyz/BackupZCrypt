namespace BackupZCrypt.Domain.Archive;

/// <summary>
/// A single backed-up file within a chunked manifest, including the chunks that reconstruct it.
/// </summary>
/// <remarks>
/// The file's content is identified by its ordered chunk references alone: every chunk is checked
/// against its hash when it is read back, so a reassembled file matches the one backed up without a
/// separate hash of the whole file.
/// </remarks>
/// <param name="OriginalPath">The file's path relative to the backup root.</param>
/// <param name="Chunks">The ordered chunk references that reconstruct the file.</param>
/// <param name="LastWriteTimeUtc">
/// The file's modification time in UTC. An update also compares it with the source to skip unchanged
/// files without reading them.
/// </param>
/// <param name="Attributes">The portable attributes recorded for the file, or <see langword="null"/> when none were.</param>
/// <param name="UnixMode">The Unix permission bits, or <see langword="null"/> when the file came from Windows.</param>
public sealed record class ChunkManifestFileEntry(
    string OriginalPath,
    IReadOnlyList<ChunkManifestChunkRef> Chunks,
    DateTime LastWriteTimeUtc,
    ManifestFileAttributes? Attributes = null,
    int? UnixMode = null
)
{
    /// <summary>
    /// Gets the original file size in bytes: the sum of the plaintext sizes of its chunks, which the
    /// manifest does not record separately so the two can never disagree.
    /// </summary>
    public long TotalSize => this.Chunks.Sum(static chunk => (long)chunk.Size);
}
