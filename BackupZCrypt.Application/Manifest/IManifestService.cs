using BackupZCrypt.Application.Common;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Manifest;

/// <summary>
/// Reads, writes, and decrypts backup manifests, which store the metadata required to restore a backup.
/// </summary>
/// <remarks>
/// A backup holds its manifest twice: <see cref="BackupConstants.ManifestFileName"/> and its mirror,
/// <see cref="BackupConstants.ManifestMirrorFileName"/>, each encrypted under its own nonce. The
/// manifest is what publishes a backup; the mirror is written after it and read only when the
/// manifest cannot be.
/// </remarks>
internal interface IManifestService
{
    /// <summary>
    /// Classifies the location a user picked as a backup folder.
    /// </summary>
    /// <param name="backupPath">The path the user picked as the backup folder.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The detected manifest kind.</returns>
    public Task<ManifestKind> DetectManifestKindAsync(
        string backupPath,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Inspects the manifest and the mirror of an existing backup folder without decrypting them.
    /// </summary>
    /// <param name="backupRoot">The backup folder.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>
    /// Whether the more usable of the two is missing, damaged, unsupported, or ready to be opened.
    /// </returns>
    public Task<ManifestKind> InspectManifestAsync(
        string backupRoot,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Reads the unencrypted preambles of the manifest and of its mirror, exposing the parameters
    /// needed to derive keys.
    /// </summary>
    /// <param name="sourceRoot">The backup root directory containing the manifest.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>
    /// The preamble of the manifest and then that of the mirror, leaving out either when it is
    /// missing or malformed.
    /// </returns>
    public Task<IReadOnlyList<ManifestPreamble>> ReadChunkManifestPreamblesAsync(
        string sourceRoot,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Decrypts and validates a chunked manifest payload using the derived manifest key.
    /// </summary>
    /// <param name="preamble">The manifest preamble previously read from disk.</param>
    /// <param name="encryptionKey">The derived manifest encryption key.</param>
    /// <returns>The decrypted manifest data, or <see langword="null"/> if decryption or validation failed.</returns>
    public ChunkManifestData? DecryptChunkManifest(ManifestPreamble preamble, IEncryptionKey encryptionKey);

    /// <summary>
    /// Encrypts and writes the manifest atomically to the destination root, which publishes the backup.
    /// </summary>
    /// <param name="manifestData">The manifest contents to encode and encrypt.</param>
    /// <param name="destinationRoot">The backup root directory the manifest is written into.</param>
    /// <param name="keys">The archive's keys, whose manifest sub-key and key check value the manifest is written with.</param>
    /// <param name="algorithm">The encryption algorithm used to protect the manifest.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>Localizable errors if the write failed; empty on success.</returns>
    public Task<IReadOnlyList<LocalizableMessage>> SaveChunkManifestAsync(
        ChunkManifestData manifestData,
        string destinationRoot,
        ArchiveKeys keys,
        EncryptionAlgorithm algorithm,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Encrypts and writes the mirror of a manifest atomically to the destination root, once the
    /// manifest itself has been saved.
    /// </summary>
    /// <param name="manifestData">The manifest contents the manifest was saved with.</param>
    /// <param name="destinationRoot">The backup root directory the mirror is written into.</param>
    /// <param name="keys">The archive's keys, whose manifest sub-key and key check value the mirror is written with.</param>
    /// <param name="algorithm">The encryption algorithm used to protect the mirror.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>
    /// Localizable errors if the write failed, after the previous mirror has been removed where it
    /// could be; empty on success.
    /// </returns>
    public Task<IReadOnlyList<LocalizableMessage>> SaveChunkManifestMirrorAsync(
        ChunkManifestData manifestData,
        string destinationRoot,
        ArchiveKeys keys,
        EncryptionAlgorithm algorithm,
        CancellationToken cancellationToken
    );
}
