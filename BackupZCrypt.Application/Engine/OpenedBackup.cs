using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Engine;

/// <summary>
/// An existing backup whose manifest has been decrypted, holding the keys that opened it until it
/// is disposed, unless an <see cref="OperationScope"/> owns them.
/// </summary>
/// <param name="preamble">The manifest preamble read from disk.</param>
/// <param name="keys">The keys derived for the backup.</param>
/// <param name="manifest">The decrypted manifest.</param>
/// <param name="ownsKeys">Whether this instance wipes <paramref name="keys"/> when disposed, rather than the scope that keeps them.</param>
internal sealed class OpenedBackup(
    ManifestPreamble preamble,
    ArchiveKeys keys,
    ChunkManifestData manifest,
    bool ownsKeys = true
) : IDisposable
{
    /// <summary>
    /// Gets the manifest preamble read from disk.
    /// </summary>
    public ManifestPreamble Preamble { get; } = preamble;

    /// <summary>
    /// Gets the keys derived for the backup.
    /// </summary>
    public ArchiveKeys Keys { get; } = keys;

    /// <summary>
    /// Gets the decrypted manifest.
    /// </summary>
    public ChunkManifestData Manifest { get; } = manifest;

    /// <summary>
    /// Gets a value indicating whether disposing of this instance wipes <see cref="Keys"/>.
    /// </summary>
    public bool OwnsKeys { get; } = ownsKeys;

    /// <summary>
    /// Wipes the keys, when this instance owns them.
    /// </summary>
    public void Dispose()
    {
        if (this.OwnsKeys)
        {
            this.Keys.Dispose();
        }
    }
}
