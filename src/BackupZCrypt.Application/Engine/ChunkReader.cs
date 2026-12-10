using System.Security.Cryptography;

using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Engine;

/// <summary>
/// Reads the chunks of one opened backup back into the files they make up, authenticating every
/// chunk and checking it against its hash before any of it is handed over.
/// </summary>
/// <remarks>
/// Packs are read through a <see cref="PackFileCache"/>, so the chunks of a pack share one open
/// handle and one measurement of its length, and every read carries its own offset, so chunks are
/// read and decrypted concurrently. Dispose of the reader to close the packs it holds open.
/// </remarks>
/// <param name="fileOperationsService">The service used to open pack files.</param>
/// <param name="chunksDirectory">The directory holding the pack files.</param>
/// <param name="cipher">The archive's chunk sealer.</param>
internal sealed class ChunkReader(
    IFileOperationsService fileOperationsService,
    string chunksDirectory,
    ChunkCipherSet cipher
) : IDisposable
{
    /// <summary>
    /// The number of packs no read uses that the reader keeps open.
    /// </summary>
    internal const int IdlePackCapacity = 32;

    /// <summary>
    /// The packs the reader keeps open.
    /// </summary>
    private readonly PackFileCache packs = new(fileOperationsService, chunksDirectory, IdlePackCapacity);

    /// <summary>
    /// Opens every chunk of a file into <paramref name="destination"/>, in order, while the chunks
    /// that follow are already being read and decrypted.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Each chunk takes room for its size in <paramref name="budget"/> before it is read, and gives it
    /// back once its plaintext has been written, so the plaintext waiting to be written stays bounded
    /// however many files are restored at once. A file holding room never waits for more: it writes
    /// the chunk at the head of its queue first, so files sharing a budget cannot block one another.
    /// </para>
    /// <para>
    /// Every chunk is authenticated and checked against its size and hash before any of it reaches
    /// <paramref name="destination"/>, so the reassembled file is the one backed up. When a chunk
    /// fails, the chunks already started are awaited and wiped before the failure propagates.
    /// </para>
    /// </remarks>
    /// <param name="fileEntry">The manifest entry describing the file and its chunks.</param>
    /// <param name="destination">The stream the reconstructed plaintext is written to.</param>
    /// <param name="tracker">The progress tracker that is told about every chunk written.</param>
    /// <param name="budget">The budget the chunks of every file of the run share.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task that completes when every chunk has been verified and written to <paramref name="destination"/>.</returns>
    /// <exception cref="MissingChunkException">A chunk's pack is missing.</exception>
    /// <exception cref="InvalidDataException">
    /// The entry path is malformed, a chunk has an impossible length or lies past the end of its
    /// pack, or a chunk decompresses beyond the declared size.
    /// </exception>
    /// <exception cref="CryptographicException">
    /// A recorded hash is malformed, a chunk fails authentication, or a chunk's size or hash does not
    /// match the manifest.
    /// </exception>
    internal async Task ReadFileAsync(
        ChunkManifestFileEntry fileEntry,
        Stream destination,
        ProgressTracker tracker,
        MemoryBudget budget,
        CancellationToken cancellationToken
    )
    {
        ManifestPathPolicy.ValidateRelative(fileEntry.OriginalPath);

        Queue<PendingChunk> window = new();

        try
        {
            foreach (var chunkRef in fileEntry.Chunks)
            {
                await AcquireRoomAsync(window, chunkRef.Size, destination, tracker, budget, cancellationToken)
                    .ConfigureAwait(false);

                window.Enqueue(
                    new PendingChunk(
                        chunkRef.Size,
                        Task.Run(() => this.OpenChunkAsync(chunkRef, null, cancellationToken), CancellationToken.None)
                    )
                );
            }

            while (window.Count > 0)
            {
                await WriteNextAsync(window, destination, tracker, budget, cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            await DiscardAsync(window, budget).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Reads one chunk from its pack, authenticates and decrypts it, and checks it against its size and
    /// hash.
    /// </summary>
    /// <remarks>
    /// A chunk whose recorded length is impossible for the size the manifest declares is refused
    /// before anything is read, and so is one that reaches past the end of its pack. A chunk in a pack
    /// verification set aside is still read from there: authentication tells its undamaged chunks
    /// from the damaged ones. The chunk's decoded hash and stored bytes are wiped once it is opened.
    /// </remarks>
    /// <param name="chunkRef">The chunk's reference, with its location.</param>
    /// <param name="onDamagedChunk">
    /// Told about a chunk whose stored bytes are unusable, because they lie past the end of their
    /// pack or fail authentication or decode to the wrong content, with the path of its pack under
    /// its own name and the chunk's hash, if not <see langword="null"/>.
    /// </param>
    /// <param name="cancellationToken">A token to cancel the read.</param>
    /// <returns>The verified plaintext of the chunk, which the caller owns and must dispose of.</returns>
    /// <exception cref="MissingChunkException">The chunk's pack is missing.</exception>
    /// <exception cref="InvalidDataException">The chunk has an impossible length, lies past the end of its pack, or decompresses beyond its size.</exception>
    /// <exception cref="CryptographicException">The hash is malformed, the chunk fails authentication, or its size or hash does not match.</exception>
    /// <exception cref="EndOfStreamException">The pack ended while the chunk was being read.</exception>
    internal async Task<PooledBuffer> OpenChunkAsync(
        ChunkManifestChunkRef chunkRef,
        Action<string, string>? onDamagedChunk,
        CancellationToken cancellationToken
    )
    {
        byte[]? chunkHash = null;
        string? packPath = null;

        try
        {
            chunkHash = ManifestEntries.DecodeBase64FixedLength(
                chunkRef.Hash,
                EncryptionConstants.ChunkHashSize,
                "Invalid chunk hash."
            );

            if (!cipher.Sealer.IsPlausibleStoredSize(chunkRef.Length, chunkRef.Size, chunkRef.Compressed))
            {
                throw new InvalidDataException("Stored chunk size is invalid.");
            }

            packPath = BackupLayout.PackFilePath(chunksDirectory, chunkRef.Pack);

            using var storedChunk = await this.ReadStoredChunkAsync(chunkRef, cancellationToken).ConfigureAwait(false);

            return cipher.Sealer.Open(storedChunk.Span, chunkHash, chunkRef.Size, chunkRef.Compressed);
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
        }
    }

    /// <summary>
    /// Closes every pack the reader holds open.
    /// </summary>
    public void Dispose()
    {
        this.packs.Dispose();
    }

    /// <summary>
    /// Takes room in the budget for the next chunk of a file, writing the chunks the file already
    /// holds room for while there is not enough, and waiting in line only once it holds none.
    /// </summary>
    /// <param name="window">The file's chunks being read, in file order.</param>
    /// <param name="size">The plaintext size of the next chunk.</param>
    /// <param name="destination">The stream the file is written to.</param>
    /// <param name="tracker">The progress tracker of the run.</param>
    /// <param name="budget">The budget the chunks of the run share.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task that completes once the room has been taken.</returns>
    private static async Task AcquireRoomAsync(
        Queue<PendingChunk> window,
        int size,
        Stream destination,
        ProgressTracker tracker,
        MemoryBudget budget,
        CancellationToken cancellationToken
    )
    {
        while (!budget.TryAcquire(size))
        {
            if (window.Count is 0)
            {
                await budget.AcquireAsync(size, cancellationToken).ConfigureAwait(false);
                return;
            }

            await WriteNextAsync(window, destination, tracker, budget, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Writes the chunk at the head of a file's queue once it has been opened, then wipes it and gives
    /// its room back.
    /// </summary>
    /// <param name="window">The file's chunks being read, in file order.</param>
    /// <param name="destination">The stream the file is written to.</param>
    /// <param name="tracker">The progress tracker of the run.</param>
    /// <param name="budget">The budget the chunks of the run share.</param>
    /// <param name="cancellationToken">A token to cancel the write.</param>
    /// <returns>A task that completes once the chunk has been written.</returns>
    private static async Task WriteNextAsync(
        Queue<PendingChunk> window,
        Stream destination,
        ProgressTracker tracker,
        MemoryBudget budget,
        CancellationToken cancellationToken
    )
    {
        var next = window.Dequeue();

        try
        {
            using var plaintext = await next.Plaintext.ConfigureAwait(false);

            await destination.WriteAsync(plaintext.Memory, cancellationToken).ConfigureAwait(false);
            tracker.AddBytes(next.Size);
        }
        finally
        {
            budget.Release(next.Size);
        }
    }

    /// <summary>
    /// Waits for the chunks a failed file had started, wipes those that opened, and gives back the
    /// room every one of them held.
    /// </summary>
    /// <param name="window">The chunks still queued.</param>
    /// <param name="budget">The budget the chunks of the run share.</param>
    /// <returns>A task that completes once every queued chunk has been discarded.</returns>
    private static async Task DiscardAsync(Queue<PendingChunk> window, MemoryBudget budget)
    {
        while (window.TryDequeue(out var pending))
        {
            try
            {
                using var plaintext = await pending.Plaintext.ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                continue;
            }
            finally
            {
                budget.Release(pending.Size);
            }
        }
    }

    /// <summary>
    /// Reads a chunk's stored bytes from its pack.
    /// </summary>
    /// <param name="chunkRef">The chunk's reference, with its location in the pack.</param>
    /// <param name="cancellationToken">A token to cancel the read.</param>
    /// <returns>The stored bytes, which the caller owns and must dispose of.</returns>
    /// <exception cref="MissingChunkException">Neither the pack nor a set-aside copy of it exists.</exception>
    /// <exception cref="InvalidDataException">The chunk lies past the end of the pack.</exception>
    /// <exception cref="EndOfStreamException">The pack ended while the chunk was being read.</exception>
    private async Task<PooledBuffer> ReadStoredChunkAsync(
        ChunkManifestChunkRef chunkRef,
        CancellationToken cancellationToken
    )
    {
        using var pack = this.packs.Acquire(chunkRef.Pack);

        if (pack.Length < (long)chunkRef.Offset + chunkRef.Length)
        {
            throw new InvalidDataException("Stored chunk lies past the end of its pack.");
        }

        var storedChunk = PooledBuffer.Rent(chunkRef.Length);

        try
        {
            var read = 0;

            while (read < storedChunk.Length)
            {
                var count = await pack.File
                    .ReadAsync(chunkRef.Offset + (long)read, storedChunk.Memory[read..], cancellationToken)
                    .ConfigureAwait(false);

                if (count is 0)
                {
                    throw new EndOfStreamException("The pack ended before the chunk did.");
                }

                read += count;
            }

            return storedChunk;
        }
        catch
        {
            storedChunk.Dispose();
            throw;
        }
    }

    /// <summary>
    /// A chunk of a file being read, with the room it holds in the budget.
    /// </summary>
    /// <param name="Size">The chunk's plaintext size, which is the room it holds.</param>
    /// <param name="Plaintext">The read that opens the chunk.</param>
    private sealed record class PendingChunk(int Size, Task<PooledBuffer> Plaintext);
}
