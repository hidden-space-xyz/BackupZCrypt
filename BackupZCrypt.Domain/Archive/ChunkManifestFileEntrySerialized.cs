using System.Text.Json.Serialization;

namespace BackupZCrypt.Domain.Archive;

/// <summary>
/// The JSON-serializable on-disk shape of a single backed-up file entry.
/// </summary>
/// <param name="OriginalPath">The file's path relative to the backup root.</param>
/// <param name="TotalSize">The original file size in bytes.</param>
/// <param name="LastWriteTimeUtc">The file's modification time in UTC.</param>
/// <param name="Chunks">The ordered chunk references that reconstruct the file, empty for an empty file.</param>
/// <param name="Attributes">The portable attributes recorded for the file, when any were.</param>
/// <param name="UnixMode">The Unix permission bits, when the file came from a Unix system.</param>
internal sealed record class ChunkManifestFileEntrySerialized(
    string OriginalPath,
    long TotalSize,
    DateTime LastWriteTimeUtc,
    List<ChunkManifestChunkRef> Chunks,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ManifestFileAttributes? Attributes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? UnixMode = null
);
