using System.Security.Cryptography;

using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Manifest;

/// <summary>
/// Reads, writes, decrypts, and classifies the manifests of backup folders. The byte layout of the
/// manifest is <see cref="ManifestCodec"/>'s; this service adds the file access, writing each file
/// atomically via a temporary file and rename, keeps the manifest and its mirror, and turns failures
/// into results the caller reports.
/// </summary>
/// <param name="fileOperationsService">The service used to read and write manifest files.</param>
/// <param name="encryptionStrategies">The registered encryption strategies, looked up by algorithm.</param>
internal sealed class ManifestService(
    IFileOperationsService fileOperationsService,
    IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy> encryptionStrategies
) : IManifestService
{
    /// <summary>
    /// The file names a backup holds its manifest under, in the order they are read: the manifest and
    /// then its mirror.
    /// </summary>
    private static readonly string[] ManifestFileNames =
    [
        BackupConstants.ManifestFileName,
        BackupConstants.ManifestMirrorFileName,
    ];

    /// <summary>
    /// Classifies the location a user picked as a backup: a missing path, a file instead of the backup
    /// folder, a folder without a manifest, or a folder whose manifest is readable, damaged, or names an
    /// algorithm this version does not support.
    /// </summary>
    /// <param name="backupPath">The path the user picked as the backup folder.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The detected manifest kind.</returns>
    /// <exception cref="ArgumentException"><paramref name="backupPath"/> is <see langword="null"/> or whitespace.</exception>
    public async Task<ManifestKind> DetectManifestKindAsync(
        string backupPath,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);

        try
        {
            if (!fileOperationsService.DirectoryExists(backupPath))
            {
                return fileOperationsService.FileExists(backupPath)
                    ? ManifestKind.NotADirectory
                    : ManifestKind.PathNotFound;
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ManifestKind.PathNotFound;
        }

        return await this.InspectManifestAsync(backupPath, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Inspects the manifest in a backup folder, and its mirror when the manifest cannot be opened,
    /// without decrypting either: their presence, the signature, format version, and algorithm
    /// identifiers of their preambles, and whether they are long enough to hold the nonce and
    /// authentication tag of the cipher they name.
    /// </summary>
    /// <param name="backupRoot">The backup folder.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>
    /// <see cref="ManifestKind.Encrypted"/> when either can be opened with a password, or otherwise
    /// the kind describing why the more usable of the two cannot.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="backupRoot"/> is <see langword="null"/> or whitespace.</exception>
    public async Task<ManifestKind> InspectManifestAsync(
        string backupRoot,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupRoot);

        var manifest = await this.InspectManifestFileAsync(
                Path.Join(backupRoot, BackupConstants.ManifestFileName),
                cancellationToken
            )
            .ConfigureAwait(false);

        if (manifest is ManifestKind.Encrypted)
        {
            return manifest;
        }

        var mirror = await this.InspectManifestFileAsync(
                Path.Join(backupRoot, BackupConstants.ManifestMirrorFileName),
                cancellationToken
            )
            .ConfigureAwait(false);

        return Usability(mirror) > Usability(manifest) ? mirror : manifest;
    }

    /// <summary>
    /// Reads and parses the unencrypted preambles of the manifest and its mirror, validating their
    /// signature, format version, and algorithm identifiers.
    /// </summary>
    /// <param name="sourceRoot">The backup root directory containing the manifest.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>
    /// The preamble of the manifest and then that of the mirror, leaving out either when it is
    /// missing, malformed, or unreadable.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="sourceRoot"/> is <see langword="null"/> or whitespace.</exception>
    public async Task<IReadOnlyList<ManifestPreamble>> ReadChunkManifestPreamblesAsync(
        string sourceRoot,
        CancellationToken cancellationToken
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceRoot);

        List<ManifestPreamble> preambles = [];

        foreach (var fileName in ManifestFileNames)
        {
            if (
                await this.ReadPreambleAsync(Path.Join(sourceRoot, fileName), cancellationToken)
                    .ConfigureAwait(false) is { } preamble
            )
            {
                preambles.Add(preamble);
            }
        }

        return preambles;
    }

    /// <summary>
    /// Decrypts a chunked manifest payload with the strategy its preamble names.
    /// </summary>
    /// <param name="preamble">The manifest preamble previously read from disk.</param>
    /// <param name="encryptionKey">The derived manifest encryption key.</param>
    /// <returns>The decrypted manifest data, or <see langword="null"/> if decryption or validation failed.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="preamble"/> or <paramref name="encryptionKey"/> is <see langword="null"/>.
    /// </exception>
    public ChunkManifestData? DecryptChunkManifest(ManifestPreamble preamble, IEncryptionKey encryptionKey)
    {
        ArgumentNullException.ThrowIfNull(preamble);
        ArgumentNullException.ThrowIfNull(encryptionKey);

        IEncryptionAlgorithmStrategy encryption;

        try
        {
            encryption = encryptionStrategies.Resolve(preamble.Algorithm);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }

        return ManifestCodec.Decrypt(preamble, encryptionKey, encryption);
    }

    /// <summary>
    /// Encrypts and atomically writes the manifest, which publishes the backup.
    /// </summary>
    /// <param name="manifestData">The manifest contents to encode and encrypt.</param>
    /// <param name="destinationRoot">The backup root directory the manifest is written into.</param>
    /// <param name="keys">The archive's keys, whose manifest sub-key and key check value the manifest is written with.</param>
    /// <param name="algorithm">The encryption algorithm used to protect the manifest.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>Localizable errors if the write failed; empty on success.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="manifestData"/> or <paramref name="keys"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException"><paramref name="destinationRoot"/> is <see langword="null"/> or whitespace.</exception>
    public Task<IReadOnlyList<LocalizableMessage>> SaveChunkManifestAsync(
        ChunkManifestData manifestData,
        string destinationRoot,
        ArchiveKeys keys,
        EncryptionAlgorithm algorithm,
        CancellationToken cancellationToken
    )
    {
        return this.SaveAsync(
            manifestData,
            destinationRoot,
            BackupConstants.ManifestFileName,
            MessageCode.ManifestWriteFailedFormat,
            keys,
            algorithm,
            cancellationToken
        );
    }

    /// <summary>
    /// Encrypts the manifest again under a fresh nonce and atomically writes it as the mirror. When the
    /// write fails, the previous mirror is deleted where it can be, so a mirror left behind never
    /// describes an older backup than the manifest.
    /// </summary>
    /// <param name="manifestData">The manifest contents the manifest was saved with.</param>
    /// <param name="destinationRoot">The backup root directory the mirror is written into.</param>
    /// <param name="keys">The archive's keys, whose manifest sub-key and key check value the mirror is written with.</param>
    /// <param name="algorithm">The encryption algorithm used to protect the mirror.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>Localizable errors if the write failed; empty on success.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="manifestData"/> or <paramref name="keys"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException"><paramref name="destinationRoot"/> is <see langword="null"/> or whitespace.</exception>
    public async Task<IReadOnlyList<LocalizableMessage>> SaveChunkManifestMirrorAsync(
        ChunkManifestData manifestData,
        string destinationRoot,
        ArchiveKeys keys,
        EncryptionAlgorithm algorithm,
        CancellationToken cancellationToken
    )
    {
        var errors = await this.SaveAsync(
                manifestData,
                destinationRoot,
                BackupConstants.ManifestMirrorFileName,
                MessageCode.ManifestMirrorWriteFailedFormat,
                keys,
                algorithm,
                cancellationToken
            )
            .ConfigureAwait(false);

        if (errors.Count > 0)
        {
            _ = fileOperationsService.TryDeleteFile(Path.Join(destinationRoot, BackupConstants.ManifestMirrorFileName));
        }

        return errors;
    }

    /// <summary>
    /// Ranks what was found where a manifest belongs by how much it lets the user do: one that opens
    /// with a password, then one written by another version, then a damaged one, then none.
    /// </summary>
    /// <param name="kind">The kind found.</param>
    /// <returns>A rank, higher for a more usable kind.</returns>
    private static int Usability(ManifestKind kind)
    {
        return kind switch
        {
            ManifestKind.Encrypted => 3,
            ManifestKind.Unsupported => 2,
            ManifestKind.Damaged => 1,
            _ => 0,
        };
    }

    /// <summary>
    /// Inspects one manifest file without decrypting it.
    /// </summary>
    /// <param name="manifestPath">The path of the manifest file.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>
    /// <see cref="ManifestKind.Encrypted"/> for a manifest that can be opened with a password, or the
    /// kind describing why it cannot.
    /// </returns>
    private async Task<ManifestKind> InspectManifestFileAsync(
        string manifestPath,
        CancellationToken cancellationToken
    )
    {
        try
        {
            if (!fileOperationsService.FileExists(manifestPath))
            {
                return ManifestKind.Missing;
            }

            await using var stream = fileOperationsService.OpenReadStream(
                manifestPath,
                bufferSize: 16
            );

            var identification = new byte[ManifestCodec.IdentificationSize];

            if (stream.Length < identification.Length)
            {
                return ManifestKind.Damaged;
            }

            await stream.ReadExactlyAsync(identification, cancellationToken).ConfigureAwait(false);

            if (!ManifestCodec.TryIdentify(identification, out var algorithm))
            {
                return ManifestKind.Unsupported;
            }

            return stream.Length < ManifestCodec.GetMinimumManifestSize(algorithm)
                ? ManifestKind.Damaged
                : ManifestKind.Encrypted;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ManifestKind.Damaged;
        }
    }

    /// <summary>
    /// Reads and parses the unencrypted preamble of one manifest file.
    /// </summary>
    /// <param name="manifestPath">The path of the manifest file.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The parsed preamble, or <see langword="null"/> if the file is missing, malformed, or unreadable.</returns>
    private async Task<ManifestPreamble?> ReadPreambleAsync(
        string manifestPath,
        CancellationToken cancellationToken
    )
    {
        byte[]? rawFile = null;

        try
        {
            if (!fileOperationsService.FileExists(manifestPath))
            {
                return null;
            }

            rawFile = await fileOperationsService
                .ReadAllBytesBoundedAsync(manifestPath, Array.MaxLength, cancellationToken)
                .ConfigureAwait(false);

            return ManifestCodec.ReadPreamble(rawFile);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }
        finally
        {
            if (rawFile is not null)
            {
                CryptographicOperations.ZeroMemory(rawFile);
            }
        }
    }

    /// <summary>
    /// Encodes, encrypts, and atomically writes a manifest file.
    /// </summary>
    /// <remarks>
    /// The master salt is decoded with <see cref="Convert.TryFromBase64String"/> rather than parsed,
    /// so a malformed value becomes a reported rejection carrying its own message code. Parsing would
    /// raise a <see cref="FormatException"/> that the backup operations could only surface as an
    /// untranslated .NET string spliced into a localized sentence.
    /// </remarks>
    /// <param name="manifestData">The manifest contents to encode and encrypt.</param>
    /// <param name="destinationRoot">The backup root directory the file is written into.</param>
    /// <param name="fileName">The name of the file inside the backup root.</param>
    /// <param name="failureCode">The message reported, with the system's description, when the write fails.</param>
    /// <param name="keys">The archive's keys, whose manifest sub-key and key check value the file is written with.</param>
    /// <param name="algorithm">The encryption algorithm used to protect the file.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>Localizable errors if the write failed; empty on success.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="manifestData"/> or <paramref name="keys"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException"><paramref name="destinationRoot"/> is <see langword="null"/> or whitespace.</exception>
    private async Task<IReadOnlyList<LocalizableMessage>> SaveAsync(
        ChunkManifestData manifestData,
        string destinationRoot,
        string fileName,
        MessageCode failureCode,
        ArchiveKeys keys,
        EncryptionAlgorithm algorithm,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(manifestData);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationRoot);
        ArgumentNullException.ThrowIfNull(keys);

        List<LocalizableMessage> errors = [];
        byte[]? manifestFile = null;

        try
        {
            var masterSalt = new byte[EncryptionConstants.SaltSize];
            if (
                !Convert.TryFromBase64String(manifestData.MasterSalt, masterSalt, out var saltLength)
                || saltLength != EncryptionConstants.SaltSize
            )
            {
                errors.Add(new LocalizableMessage(MessageCode.ManifestInvalidMasterSalt));
                return errors;
            }

            if (
                !Enum.IsDefined(algorithm)
                || !Enum.IsDefined(manifestData.Header.KeyDerivationAlgorithm)
                || !Enum.IsDefined(manifestData.Header.Compression)
            )
            {
                errors.Add(new LocalizableMessage(MessageCode.ManifestUnsupportedAlgorithm));
                return errors;
            }

            manifestFile = ManifestCodec.Encrypt(
                manifestData,
                masterSalt,
                keys,
                algorithm,
                encryptionStrategies.Resolve(algorithm)
            );

            await fileOperationsService
                .WriteAllBytesAtomicallyAsync(Path.Join(destinationRoot, fileName), manifestFile, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            errors.Add(new LocalizableMessage(failureCode, ex.Message));
        }
        finally
        {
            if (manifestFile is not null)
            {
                CryptographicOperations.ZeroMemory(manifestFile);
            }
        }

        return errors;
    }
}
