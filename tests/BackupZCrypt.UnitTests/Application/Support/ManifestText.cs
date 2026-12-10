using System.Globalization;

using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.UnitTests.Application.Support;

/// <summary>
/// Writes manifest entries as text holding every recorded value, so two manifests decrypted separately
/// compare by content rather than by the identity of their chunk lists.
/// </summary>
internal static class ManifestText
{
    public static IReadOnlyList<string> Describe(IEnumerable<ChunkManifestFileEntry> entries)
    {
        return [.. entries.Select(Describe)];
    }

    public static string Describe(ChunkManifestFileEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return string.Join(
            " ",
            entry.OriginalPath,
            entry.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture),
            entry.Attributes?.ToString() ?? "-",
            entry.UnixMode?.ToString(CultureInfo.InvariantCulture) ?? "-",
            string.Join(
                ";",
                entry.Chunks.Select(static chunk => string.Create(
                    CultureInfo.InvariantCulture,
                    $"{chunk.Hash}|{chunk.Size}|{chunk.Pack}|{chunk.Offset}|{chunk.Length}|{chunk.Compressed}"
                ))
            )
        );
    }
}
