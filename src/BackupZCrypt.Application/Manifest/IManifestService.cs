using BackupZCrypt.Application.Common;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Manifest;

/// <summary>
/// Reads, writes, and decrypts backup manifests, which store the metadata required to restore a backup.
/// </summary>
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
    /// Inspects the manifest of an existing backup folder without decrypting it.
    /// </summary>
    /// <param name="backupRoot">The backup folder.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>Whether the manifest is missing, damaged, unsupported, unreadable, or ready to be opened.</returns>
    public Task<ManifestKind> InspectManifestAsync(
        string backupRoot,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Reads the unencrypted preamble of a chunked manifest, exposing the parameters needed to derive keys.
    /// </summary>
    /// <param name="sourceRoot">The backup root directory containing the manifest.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>
    /// The parsed preamble, or <see langword="null"/> if the manifest is missing, malformed, or not supported
    /// by this version.
    /// </returns>
    /// <exception cref="IOException">The manifest could not be read, for example because another program holds it.</exception>
    /// <exception cref="UnauthorizedAccessException">Access to the manifest is denied.</exception>
    public Task<ManifestPreamble?> ReadChunkManifestPreambleAsync(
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
    /// Encrypts a chunked manifest with the cipher its header names and writes it atomically to the
    /// destination root.
    /// </summary>
    /// <param name="manifestData">The manifest contents to serialize and encrypt.</param>
    /// <param name="destinationRoot">The backup root directory the manifest is written into.</param>
    /// <param name="encryptionKey">The derived manifest encryption key.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>Localizable errors if the write failed; empty on success.</returns>
    public Task<IReadOnlyList<LocalizableMessage>> SaveChunkManifestAsync(
        ChunkManifestData manifestData,
        string destinationRoot,
        IEncryptionKey encryptionKey,
        CancellationToken cancellationToken
    );
}
