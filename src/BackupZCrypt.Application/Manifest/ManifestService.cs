using System.Security.Cryptography;

using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.Common;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Manifest;

/// <summary>
/// Reads, writes, decrypts, and classifies the manifests of backup folders. The byte layout of the
/// manifest is <see cref="ManifestCodec"/>'s; this service adds the file access, writing the file
/// atomically via a temporary file and rename, and turns failures into results the caller reports.
/// </summary>
/// <param name="fileOperationsService">The service used to read and write manifest files.</param>
/// <param name="encryptionStrategies">The registered encryption strategies, looked up by algorithm.</param>
/// <param name="compressionStrategy">The compressor the manifest document is compressed with.</param>
internal sealed class ManifestService(
    IFileOperationsService fileOperationsService,
    IStrategyRegistry<EncryptionAlgorithm, IEncryptionAlgorithmStrategy> encryptionStrategies,
    ICompressionStrategy compressionStrategy
) : IManifestService
{
    /// <summary>
    /// Classifies the location a user picked as a backup: a missing path, a file instead of the backup
    /// folder, a folder without a manifest, or a folder whose manifest is ready to be opened, damaged,
    /// impossible to read at the moment, or in a format or with an algorithm this version does not support.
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
    /// Inspects the manifest in a backup folder without decrypting it: its presence, the signature,
    /// format version, algorithm identifiers, and key derivation cost parameters of its preamble, and
    /// whether it is long enough for the cipher it names.
    /// </summary>
    /// <param name="backupRoot">The backup folder.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>
    /// <see cref="ManifestKind.Encrypted"/> for a manifest that can be opened with a password, or the
    /// kind describing why it cannot.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="backupRoot"/> is <see langword="null"/> or whitespace.</exception>
    public async Task<ManifestKind> InspectManifestAsync(
        string backupRoot,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupRoot);

        try
        {
            var manifestPath = Path.Join(
                backupRoot,
                BackupConstants.ManifestFileName
            );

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
        catch (Exception exception) when (IsUnreadable(exception))
        {
            return ManifestKind.Unreadable;
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or OutOfMemoryException))
        {
            return ManifestKind.Damaged;
        }
    }

    /// <summary>
    /// Reads and parses the unencrypted preamble of a chunked manifest, validating its signature,
    /// format version, algorithm identifiers, and key derivation cost parameters.
    /// </summary>
    /// <param name="sourceRoot">The backup root directory containing the manifest.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>
    /// The parsed preamble, or <see langword="null"/> if the manifest is missing, malformed, or not supported
    /// by this version.
    /// </returns>
    /// <exception cref="IOException">The manifest could not be read, for example because another program holds it.</exception>
    /// <exception cref="UnauthorizedAccessException">Access to the manifest is denied.</exception>
    /// <exception cref="ArgumentException"><paramref name="sourceRoot"/> is <see langword="null"/> or whitespace.</exception>
    public async Task<ManifestPreamble?> ReadChunkManifestPreambleAsync(
        string sourceRoot,
        CancellationToken cancellationToken
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceRoot);

        byte[]? rawFile = null;

        try
        {
            var manifestPath = Path.Join(sourceRoot, BackupConstants.ManifestFileName);
            if (!fileOperationsService.FileExists(manifestPath))
            {
                return null;
            }

            rawFile = await fileOperationsService
                .ReadAllBytesBoundedAsync(manifestPath, Array.MaxLength, cancellationToken)
                .ConfigureAwait(false);

            return ManifestCodec.ReadPreamble(rawFile);
        }
        catch (Exception exception)
            when (!IsUnreadable(exception) && exception is not (OperationCanceledException or OutOfMemoryException))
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
    /// Determines whether a manifest could not be read at all, as opposed to one that was read and does not
    /// hold what a manifest must, which includes one that ends too soon.
    /// </summary>
    /// <param name="exception">The exception reading the manifest failed with.</param>
    /// <returns><see langword="true"/> when the failure says nothing about the manifest's content.</returns>
    private static bool IsUnreadable(Exception exception)
    {
        return exception is UnauthorizedAccessException or (IOException and not EndOfStreamException);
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

        return ManifestCodec.Decrypt(preamble, encryptionKey, encryption, compressionStrategy);
    }

    /// <summary>
    /// Serializes, encrypts with the cipher the manifest header names, and atomically writes a
    /// chunked manifest.
    /// </summary>
    /// <param name="manifestData">The manifest contents to serialize and encrypt.</param>
    /// <param name="destinationRoot">The backup root directory the manifest is written into.</param>
    /// <param name="encryptionKey">The derived manifest encryption key.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>Localizable errors if the write failed; empty on success.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="manifestData"/> or <paramref name="encryptionKey"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException"><paramref name="destinationRoot"/> is <see langword="null"/> or whitespace.</exception>
    public async Task<IReadOnlyList<LocalizableMessage>> SaveChunkManifestAsync(
        ChunkManifestData manifestData,
        string destinationRoot,
        IEncryptionKey encryptionKey,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(manifestData);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationRoot);
        ArgumentNullException.ThrowIfNull(encryptionKey);

        List<LocalizableMessage> errors = [];
        byte[]? manifestFile = null;

        try
        {
            manifestFile = ManifestCodec.Encrypt(
                manifestData,
                encryptionKey,
                encryptionStrategies.Resolve(manifestData.Header.EncryptionAlgorithm),
                compressionStrategy
            );

            var manifestPath = Path.Join(destinationRoot, BackupConstants.ManifestFileName);
            await fileOperationsService
                .WriteAllBytesAtomicallyAsync(manifestPath, manifestFile, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            errors.Add(new LocalizableMessage(MessageCode.ManifestWriteFailedFormat, ex.Message));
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
