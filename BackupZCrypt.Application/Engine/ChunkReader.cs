using System.Security.Cryptography;

using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Engine;

/// <summary>
/// Reads the chunks of one opened backup back into the files they make up, authenticating every
/// chunk and checking it against its hash and each file against its manifest entry.
/// </summary>
/// <param name="fileOperationsService">The service used to read pack files.</param>
/// <param name="chunksDirectory">The directory holding the pack files.</param>
/// <param name="cipher">The archive's chunk sealer.</param>
internal sealed class ChunkReader(
    IFileOperationsService fileOperationsService,
    string chunksDirectory,
    ChunkCipherSet cipher
)
{
    /// <summary>
    /// Opens every chunk of a file into <paramref name="destination"/>, then checks the reassembled
    /// size against the manifest.
    /// </summary>
    /// <remarks>
    /// A chunk whose recorded length is impossible for the size the manifest declares is refused
    /// before anything is read, and so is one that reaches past the end of its pack.
    /// <see cref="ChunkSealer.OpenAsync"/> authenticates each chunk before any of it reaches
    /// <paramref name="destination"/> and checks its plaintext against the chunk's hash, so the
    /// reassembled file is the one backed up. A chunk in a pack verification set aside is still read
    /// from there: authentication tells its undamaged chunks from the damaged ones. Verification
    /// passes <see cref="Stream.Null"/> as the destination to discard the plaintext. Each chunk's
    /// decoded hash and stored bytes are zeroed once the chunk has been written.
    /// </remarks>
    /// <param name="fileEntry">The manifest entry describing the file and its chunks.</param>
    /// <param name="destination">The stream the reconstructed plaintext is written to.</param>
    /// <param name="tracker">The progress tracker that is told about every chunk processed.</param>
    /// <param name="onDamagedChunk">
    /// Told about a chunk whose stored bytes are unusable, because they lie past the end of their
    /// pack or fail authentication or decode to the wrong content, with the path of its pack under
    /// its own name and the chunk's hash, if not <see langword="null"/>.
    /// </param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task that completes when every chunk has been verified and written to <paramref name="destination"/>.</returns>
    /// <exception cref="MissingChunkException">A chunk's pack is missing.</exception>
    /// <exception cref="InvalidDataException">
    /// The entry path is malformed, a chunk has an impossible length or lies past the end of its
    /// pack, or a chunk decompresses beyond the declared size.
    /// </exception>
    /// <exception cref="CryptographicException">
    /// A recorded hash is malformed, a chunk fails authentication, or a chunk's or the file's size,
    /// or a chunk's hash, does not match the manifest.
    /// </exception>
    internal async Task ReadFileAsync(
        ChunkManifestFileEntry fileEntry,
        Stream destination,
        ProgressTracker tracker,
        Action<string, string>? onDamagedChunk,
        CancellationToken cancellationToken
    )
    {
        ManifestPathPolicy.ValidateRelative(fileEntry.OriginalPath);

        long processedBytes = 0;

        foreach (var chunkRef in fileEntry.Chunks)
        {
            byte[]? chunkHash = null;
            byte[]? storedChunk = null;
            string? packPath = null;

            try
            {
                chunkHash = ManifestEntries.DecodeBase64FixedLength(
                    chunkRef.Hash,
                    SHA256.HashSizeInBytes,
                    "Invalid chunk hash."
                );

                if (!cipher.Sealer.IsPlausibleStoredSize(chunkRef.Length, chunkRef.Size, chunkRef.Compressed))
                {
                    throw new InvalidDataException("Stored chunk size is invalid.");
                }

                packPath = BackupLayout.PackFilePath(chunksDirectory, chunkRef.Pack);
                storedChunk = await this.ReadStoredChunkAsync(packPath, chunkRef, cancellationToken)
                    .ConfigureAwait(false);

                var openedBytes = await cipher.Sealer
                    .OpenAsync(
                        storedChunk,
                        chunkHash,
                        chunkRef.Size,
                        chunkRef.Compressed,
                        destination,
                        cancellationToken
                    )
                    .ConfigureAwait(false);

                processedBytes = checked(processedBytes + openedBytes);
                tracker.AddBytes(chunkRef.Size);
            }
            catch (Exception exception)
                when (packPath is not null
                    && exception is CryptographicException or InvalidDataException)
            {
                onDamagedChunk?.Invoke(packPath, chunkRef.Hash);
                throw;
            }
            finally
            {
                if (chunkHash is not null)
                {
                    CryptographicOperations.ZeroMemory(chunkHash);
                }

                if (storedChunk is not null)
                {
                    CryptographicOperations.ZeroMemory(storedChunk);
                }
            }
        }

        if (processedBytes != fileEntry.TotalSize)
        {
            throw new CryptographicException("File size does not match the manifest.");
        }
    }

    /// <summary>
    /// Reads a chunk's stored bytes from its pack, or from the pack verification set aside under
    /// that name when the pack itself is gone.
    /// </summary>
    /// <param name="packPath">The path of the chunk's pack under its own name.</param>
    /// <param name="chunkRef">The chunk's reference, with its location in the pack.</param>
    /// <param name="cancellationToken">A token to cancel the read.</param>
    /// <returns>The stored bytes, which the caller owns and must zero.</returns>
    /// <exception cref="MissingChunkException">Neither the pack nor a set-aside copy of it exists.</exception>
    /// <exception cref="InvalidDataException">The chunk lies past the end of the pack.</exception>
    private async Task<byte[]> ReadStoredChunkAsync(
        string packPath,
        ChunkManifestChunkRef chunkRef,
        CancellationToken cancellationToken
    )
    {
        var quarantinedPath = packPath + BackupConstants.QuarantineExtension;
        var readPath =
            fileOperationsService.FileExists(packPath) ? packPath
            : fileOperationsService.FileExists(quarantinedPath) ? quarantinedPath
            : throw new MissingChunkException();

        if (fileOperationsService.GetFileSize(readPath) < (long)chunkRef.Offset + chunkRef.Length)
        {
            throw new InvalidDataException("Stored chunk lies past the end of its pack.");
        }

        var storedChunk = new byte[chunkRef.Length];

        try
        {
            await using var stream = fileOperationsService.OpenReadStream(readPath, bufferSize: 1);
            stream.Position = chunkRef.Offset;
            await stream.ReadExactlyAsync(storedChunk, cancellationToken).ConfigureAwait(false);

            return storedChunk;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(storedChunk);
            throw;
        }
    }
}
