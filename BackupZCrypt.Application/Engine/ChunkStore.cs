using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Engine;

/// <summary>
/// The chunk store of a backup folder on the write side: it splits files into content-defined
/// chunks, compresses them as the archive's compression mode decides for each file, encrypts, and
/// appends each chunk once to the run's packs, deduplicating
/// identical content, rewrites packs that hold mostly chunks no file needs any more, and prunes or
/// deletes pack files a run no longer needs.
/// </summary>
/// <param name="fileOperationsService">The service used to read source files and pack files.</param>
/// <param name="chunkingStrategy">The strategy used to split file streams into content-defined chunks.</param>
internal sealed class ChunkStore(
    IFileOperationsService fileOperationsService,
    IChunkingStrategy chunkingStrategy
)
{
    /// <summary>
    /// The share of the bytes in a backup's packs that may be dead — taken by chunks no file references
    /// any more — before an update rewrites packs to reclaim them.
    /// </summary>
    internal const double RepackThreshold = 0.10;

    /// <summary>
    /// The share of dead bytes an update that rewrites packs brings the backup down to, so packs are
    /// rewritten in batches rather than a few on every update.
    /// </summary>
    internal const double RepackTarget = 0.05;

    /// <summary>
    /// Splits a file into content-defined chunks, appends each chunk encrypted to the run's packs,
    /// and returns the manifest entry that reconstructs it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The file is read in order, while its chunks are hashed, compressed, encrypted, and appended
    /// concurrently, each holding one of the run's chunk slots until it is in a pack. A large file
    /// therefore uses every processor instead of one, and the number of chunk buffers alive at once
    /// stays bounded however many files are processed in parallel.
    /// </para>
    /// <para>
    /// Chunks are deduplicated through the target's stored-chunk cache, so a chunk already being
    /// stored for this or another file is awaited instead of being encrypted and stored a second
    /// time, keeping the compression the file that stored it first chose. The entry records the bytes
    /// actually read, so a file that grows or shrinks while it is read is captured consistently rather
    /// than failing the run.
    /// </para>
    /// </remarks>
    /// <param name="filePath">The absolute path of the file to read.</param>
    /// <param name="relativePath">The file's path relative to the backup root, as recorded in the manifest.</param>
    /// <param name="metadata">The file's metadata, read before its content and recorded in the entry.</param>
    /// <param name="target">The chunks directory, cipher, and deduplication cache of the run.</param>
    /// <param name="context">The run's chunk slots and pack writer.</param>
    /// <param name="tracker">The progress tracker that is told about every chunk read.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The manifest entry describing the file and its ordered chunk references.</returns>
    internal async Task<ChunkManifestFileEntry> ChunkAndEncryptFileAsync(
        string filePath,
        string relativePath,
        FileMetadata metadata,
        ChunkTarget target,
        ChunkWriteContext context,
        ProgressTracker tracker,
        CancellationToken cancellationToken
    )
    {
        ManifestPathPolicy.ValidateRelative(relativePath);
        List<Task<ChunkManifestChunkRef>> pending = [];
        var compression = CompressionPolicy.ForFile(target.Compression, relativePath);

        try
        {
            await using var fileStream = fileOperationsService.OpenReadStream(
                filePath,
                StreamConstants.CopyBufferSize
            );

            long actualFileSize = 0;
            await foreach (
                var chunkData in chunkingStrategy
                    .ChunkAsync(fileStream, cancellationToken)
                    .ConfigureAwait(false)
            )
            {
                actualFileSize = checked(actualFileSize + chunkData.Length);

                try
                {
                    await context.ChunkSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    ZeroChunk(chunkData, null);
                    throw;
                }

                pending.Add(
                    Task.Run(
                        () => StoreChunkAsync(chunkData, compression, target, context, cancellationToken),
                        CancellationToken.None
                    )
                );

                tracker.AddBytes(chunkData.Length);
            }

            List<ChunkManifestChunkRef> chunkRefs = new(pending.Count);
            foreach (var chunk in pending)
            {
                chunkRefs.Add(await chunk.ConfigureAwait(false));
            }

            return ManifestEntries.WithMetadata(
                new ChunkManifestFileEntry(
                    relativePath,
                    actualFileSize,
                    chunkRefs,
                    metadata.LastWriteTimeUtc
                ),
                metadata
            );
        }
        catch
        {
            await AwaitQuietlyAsync(pending).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Hashes one chunk and stores it, or joins the store already under way for identical content,
    /// then releases the chunk's slot and wipes its plaintext once the chunk is in a pack.
    /// </summary>
    /// <remarks>
    /// The chunk hash is computed here, on a pool thread, rather than by the reader, so a large file
    /// is read and chunked at the speed of the chunker alone while hashing, compression, and
    /// encryption of its chunks run in parallel.
    /// </remarks>
    /// <param name="chunkData">The plaintext bytes of the chunk, owned by this call.</param>
    /// <param name="compression">Whether the chunk is compressed before it is encrypted, should it be stored.</param>
    /// <param name="target">The chunks directory, cipher, and deduplication cache of the run.</param>
    /// <param name="context">The run's chunk slots and pack writer.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The chunk's reference, with the location of its stored bytes.</returns>
    private static async Task<ChunkManifestChunkRef> StoreChunkAsync(
        ReadOnlyMemory<byte> chunkData,
        ChunkCompression compression,
        ChunkTarget target,
        ChunkWriteContext context,
        CancellationToken cancellationToken
    )
    {
        byte[]? chunkHash = null;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            chunkHash = SHA256.HashData(chunkData.Span);
            var chunkHashB64 = Convert.ToBase64String(chunkHash);
            var ownedHash = chunkHash;

            var chunkOperation = new Lazy<Task<ChunkManifestChunkRef>>(
                () =>
                    SealAndAppendChunkAsync(
                        chunkData,
                        ownedHash,
                        chunkHashB64,
                        compression,
                        target.Cipher.Sealer,
                        context.Packs,
                        cancellationToken
                    ),
                LazyThreadSafetyMode.ExecutionAndPublication
            );

            var storedChunk = target.StoredChunks.GetOrAdd(chunkHashB64, chunkOperation);

            return await AwaitStoredChunkAsync(chunkHashB64, storedChunk, chunkOperation, target.StoredChunks)
                .ConfigureAwait(false);
        }
        finally
        {
            ZeroChunk(chunkData, chunkHash);
            _ = context.ChunkSlots.Release();
        }
    }

    /// <summary>
    /// Waits for every chunk store a failed file had started, ignoring their outcome, so none keeps
    /// running against the file's buffers or faults unobserved.
    /// </summary>
    /// <param name="pending">The chunk stores started for the file.</param>
    /// <returns>A task that completes once every store has finished.</returns>
    private static async Task AwaitQuietlyAsync(List<Task<ChunkManifestChunkRef>> pending)
    {
        foreach (var chunk in pending)
        {
            try
            {
                _ = await chunk.ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                continue;
            }
        }
    }

    /// <summary>
    /// Wipes a chunk's plaintext and, when it was computed, its content hash.
    /// </summary>
    /// <param name="chunkData">The chunk's plaintext.</param>
    /// <param name="chunkHash">The chunk's content hash, or <see langword="null"/>.</param>
    private static void ZeroChunk(ReadOnlyMemory<byte> chunkData, byte[]? chunkHash)
    {
        if (chunkHash is not null)
        {
            CryptographicOperations.ZeroMemory(chunkHash);
        }

        if (MemoryMarshal.TryGetArray(chunkData, out var chunkSegment))
        {
            CryptographicOperations.ZeroMemory(
                chunkSegment.Array!.AsSpan(chunkSegment.Offset, chunkSegment.Count)
            );
        }
    }

    /// <summary>
    /// Seals a chunk and appends the stored bytes to the run's open pack.
    /// </summary>
    /// <remarks>
    /// The stored bytes are zeroed once they are copied into the pack; the plaintext and the chunk
    /// hash are owned by the caller.
    /// </remarks>
    /// <param name="chunkData">The plaintext bytes of the chunk.</param>
    /// <param name="chunkHash">The SHA-256 content hash of the chunk.</param>
    /// <param name="chunkHashB64">The Base64 form of <paramref name="chunkHash"/> the manifest records.</param>
    /// <param name="compression">Whether the chunk is compressed before it is encrypted.</param>
    /// <param name="sealer">The sealer that turns the chunk into its stored bytes.</param>
    /// <param name="packs">The pack writer of the run.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The chunk's reference, with the location of its stored bytes and whether they are compressed.</returns>
    private static async Task<ChunkManifestChunkRef> SealAndAppendChunkAsync(
        ReadOnlyMemory<byte> chunkData,
        byte[] chunkHash,
        string chunkHashB64,
        ChunkCompression compression,
        ChunkSealer sealer,
        PackWriter packs,
        CancellationToken cancellationToken
    )
    {
        var (storedChunk, compressed) = await sealer
            .SealAsync(chunkData, chunkHash, compression, cancellationToken)
            .ConfigureAwait(false);

        try
        {
            var (pack, offset) = await packs.AppendAsync(storedChunk, cancellationToken).ConfigureAwait(false);

            return new ChunkManifestChunkRef(
                chunkHashB64,
                chunkData.Length,
                pack,
                offset,
                storedChunk.Length,
                compressed
            );
        }
        finally
        {
            CryptographicOperations.ZeroMemory(storedChunk);
        }
    }

    /// <summary>
    /// Builds the deduplication cache of an update, holding one completed store operation for every
    /// chunk the existing manifest references.
    /// </summary>
    /// <remarks>
    /// The entries are shared with the write path, so a chunk the backup already holds is never
    /// encrypted or stored again, and every file that has it records the location it already has.
    /// </remarks>
    /// <param name="manifestFiles">The manifest entries whose chunk references are indexed.</param>
    /// <returns>A cache keyed by Base64 chunk hash.</returns>
    internal static ConcurrentDictionary<string, Lazy<Task<ChunkManifestChunkRef>>> BuildStoredChunkCache(
        IReadOnlyList<ChunkManifestFileEntry> manifestFiles
    )
    {
        ConcurrentDictionary<string, Lazy<Task<ChunkManifestChunkRef>>> storedChunks = new(StringComparer.Ordinal);

        foreach (var chunk in manifestFiles.SelectMany(static file => file.Chunks))
        {
            _ = storedChunks.GetOrAdd(
                chunk.Hash,
                static (_, stored) => new Lazy<Task<ChunkManifestChunkRef>>(Task.FromResult(stored)),
                chunk
            );
        }

        return storedChunks;
    }

    /// <summary>
    /// Removes preloaded deduplication entries whose pack is absent, set aside, linked, or too short
    /// to hold them, or whose recorded length is impossible, so an update regenerates them from the
    /// source.
    /// </summary>
    /// <remarks>
    /// Each pack is looked up once, however many chunks it holds.
    /// </remarks>
    /// <param name="storedChunks">The preloaded deduplication cache to filter.</param>
    /// <param name="manifestFiles">The existing manifest entries that describe stored chunks.</param>
    /// <param name="chunksDir">The archive directory that should contain the pack files.</param>
    /// <param name="cipher">The archive's chunk sealer.</param>
    internal void RemoveUnavailableStoredChunks(
        ConcurrentDictionary<string, Lazy<Task<ChunkManifestChunkRef>>> storedChunks,
        IReadOnlyList<ChunkManifestFileEntry> manifestFiles,
        string chunksDir,
        ChunkCipherSet cipher
    )
    {
        HashSet<string> inspectedHashes = new(StringComparer.Ordinal);
        Dictionary<string, long> packSizes = new(StringComparer.Ordinal);

        foreach (
            var chunk in manifestFiles
                .SelectMany(static file => file.Chunks)
                .Where(chunk =>
                    inspectedHashes.Add(chunk.Hash)
                    && !this.IsStoredChunkAvailable(chunk, chunksDir, cipher, packSizes)
                )
        )
        {
            _ = storedChunks.TryRemove(chunk.Hash, out _);
        }
    }

    /// <summary>
    /// Points every chunk of an entry at the location the run's deduplication cache holds for it, so
    /// a recorded entry carried into a new manifest agrees with the chunks the run stored again.
    /// </summary>
    /// <remarks>
    /// A chunk an update found unavailable and then stored afresh for another file has a new
    /// location; an entry kept from the previous manifest, such as one whose file could not be read,
    /// still names the old one. Rewriting it keeps every reference to a chunk at one location. A chunk
    /// the cache does not hold keeps the location it has.
    /// </remarks>
    /// <param name="entry">The entry to update.</param>
    /// <param name="storedChunks">The run's deduplication cache.</param>
    /// <returns>The entry with its chunk locations taken from the cache, or the entry itself when none differ.</returns>
    internal static ChunkManifestFileEntry WithStoredLocations(
        ChunkManifestFileEntry entry,
        ConcurrentDictionary<string, Lazy<Task<ChunkManifestChunkRef>>> storedChunks
    )
    {
        List<ChunkManifestChunkRef>? updated = null;

        for (var index = 0; index < entry.Chunks.Count; index++)
        {
            var chunk = entry.Chunks[index];

            if (
                storedChunks.TryGetValue(chunk.Hash, out var stored)
                && stored.IsValueCreated
                && stored.Value.IsCompletedSuccessfully
                && stored.Value.Result != chunk
            )
            {
                updated ??= [.. entry.Chunks];
                updated[index] = stored.Value.Result;
            }
        }

        return updated is null ? entry : entry with { Chunks = updated };
    }

    /// <summary>
    /// Rewrites the packs that hold the most dead bytes when too much of the backup is dead, moving
    /// their live chunks into the run's packs and pointing the entries at the new locations.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A pack holding no live chunk at all is simply deleted by <see cref="TryPruneBackupAsync"/>.
    /// Only packs the backup held before this run are considered, and only once their dead bytes pass
    /// <see cref="RepackThreshold"/> of their size; packs are then rewritten, most wasteful first,
    /// until the dead bytes fall to <see cref="RepackTarget"/>. Every moved chunk is sealed again
    /// under a fresh nonce, so a moved chunk cannot be matched between the old pack and the new one.
    /// </para>
    /// <para>
    /// A pack that cannot be read, or one of whose chunks fails authentication, is left as it is:
    /// none of its chunks moves, and verification reports the damage.
    /// </para>
    /// </remarks>
    /// <param name="entries">The entries of the manifest about to be written.</param>
    /// <param name="previousPacks">The names of the packs the backup's previous manifest referenced.</param>
    /// <param name="target">The chunks directory and cipher of the run.</param>
    /// <param name="packs">The pack writer moved chunks are appended to.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The entries, with the chunks that moved pointing at their new locations.</returns>
    /// <exception cref="InvalidOperationException">A pack of the run could not be written.</exception>
    internal async Task<IReadOnlyList<ChunkManifestFileEntry>> RepackAsync(
        IReadOnlyList<ChunkManifestFileEntry> entries,
        IReadOnlySet<string> previousPacks,
        ChunkTarget target,
        PackWriter packs,
        CancellationToken cancellationToken
    )
    {
        var candidates = entries
            .SelectMany(static entry => entry.Chunks)
            .Where(chunk => previousPacks.Contains(chunk.Pack))
            .DistinctBy(static chunk => chunk.Hash, StringComparer.Ordinal)
            .GroupBy(static chunk => chunk.Pack, StringComparer.Ordinal)
            .Select(group => new PackUsage(
                group.Key,
                [.. group.OrderBy(static chunk => chunk.Offset)],
                group.Sum(static chunk => (long)chunk.Length),
                this.GetAvailablePackSize(target.ChunksDir, group.Key)
            ))
            .Where(static pack => pack.FileSize > 0)
            .ToList();

        var totalBytes = candidates.Sum(static pack => pack.FileSize);
        var deadBytes = candidates.Sum(static pack => pack.DeadBytes);

        if (deadBytes <= totalBytes * RepackThreshold)
        {
            return entries;
        }

        Dictionary<string, ChunkManifestChunkRef> moved = new(StringComparer.Ordinal);

        foreach (var pack in candidates.OrderByDescending(static pack => (double)pack.DeadBytes / pack.FileSize))
        {
            if (deadBytes <= totalBytes * RepackTarget)
            {
                break;
            }

            if (await this.TryRepackAsync(pack, target, packs, moved, cancellationToken).ConfigureAwait(false))
            {
                deadBytes -= pack.DeadBytes;
            }
        }

        return moved.Count is 0
            ? entries
            :
            [
                .. entries.Select(entry =>
                    entry.Chunks.Any(chunk => moved.ContainsKey(chunk.Hash))
                        ? entry with { Chunks = [.. entry.Chunks.Select(chunk => moved.GetValueOrDefault(chunk.Hash, chunk))] }
                        : entry
                ),
            ];
    }

    /// <summary>
    /// Reads one pack, seals each of its live chunks again, and appends them to the run's packs,
    /// recording where each one moved; nothing moves unless every chunk of the pack opens.
    /// </summary>
    /// <param name="pack">The pack to rewrite and the live chunks it holds, in pack order.</param>
    /// <param name="target">The chunks directory and cipher of the run.</param>
    /// <param name="packs">The pack writer moved chunks are appended to.</param>
    /// <param name="moved">The new reference of every chunk moved so far, keyed by chunk hash.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns><see langword="true"/> when the pack's chunks moved.</returns>
    /// <exception cref="InvalidOperationException">A pack of the run could not be written.</exception>
    private async Task<bool> TryRepackAsync(
        PackUsage pack,
        ChunkTarget target,
        PackWriter packs,
        Dictionary<string, ChunkManifestChunkRef> moved,
        CancellationToken cancellationToken
    )
    {
        List<(ChunkManifestChunkRef Chunk, byte[] StoredChunk)> resealed = new(pack.Chunks.Count);

        try
        {
            var packFile = await fileOperationsService
                .ReadAllBytesBoundedAsync(
                    BackupLayout.PackFilePath(target.ChunksDir, pack.Name),
                    BackupConstants.MaximumPackSize,
                    cancellationToken
                )
                .ConfigureAwait(false);

            foreach (var chunk in pack.Chunks)
            {
                if ((long)chunk.Offset + chunk.Length > packFile.Length)
                {
                    return false;
                }

                var chunkHash = ManifestEntries.DecodeBase64FixedLength(
                    chunk.Hash,
                    SHA256.HashSizeInBytes,
                    "Invalid chunk hash."
                );

                try
                {
                    resealed.Add((chunk, target.Cipher.Sealer.Reseal(packFile.AsSpan(chunk.Offset, chunk.Length), chunkHash)));
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(chunkHash);
                }
            }
        }
        catch (Exception exception)
            when (exception is CryptographicException || FileFailures.IsConfinedToOneFile(exception))
        {
            return false;
        }

        foreach (var (chunk, storedChunk) in resealed)
        {
            var (packName, offset) = await packs.AppendAsync(storedChunk, cancellationToken).ConfigureAwait(false);
            moved[chunk.Hash] = chunk with { Pack = packName, Offset = offset };
        }

        return true;
    }

    /// <summary>
    /// Checks whether one stored chunk can safely be reused without reading it into memory.
    /// </summary>
    /// <param name="chunk">The manifest reference describing the chunk and its location.</param>
    /// <param name="chunksDir">The directory expected to contain its pack.</param>
    /// <param name="cipher">The archive's chunk sealer.</param>
    /// <param name="packSizes">The size of every pack looked up so far, or -1 for one that is unavailable.</param>
    /// <returns><see langword="true"/> when the chunk's pack is a regular file long enough to hold it and its length is plausible.</returns>
    private bool IsStoredChunkAvailable(
        ChunkManifestChunkRef chunk,
        string chunksDir,
        ChunkCipherSet cipher,
        Dictionary<string, long> packSizes
    )
    {
        if (!packSizes.TryGetValue(chunk.Pack, out var packSize))
        {
            packSize = this.GetAvailablePackSize(chunksDir, chunk.Pack);
            packSizes.Add(chunk.Pack, packSize);
        }

        return packSize >= (long)chunk.Offset + chunk.Length
            && cipher.Sealer.IsPlausibleStoredSize(chunk.Length, chunk.Size, chunk.Compressed);
    }

    /// <summary>
    /// Returns the size of a pack that can be read in place: present under its own name, not set
    /// aside, and not a link.
    /// </summary>
    /// <param name="chunksDir">The directory holding the pack files.</param>
    /// <param name="packName">The pack's name.</param>
    /// <returns>The pack's size in bytes, or -1 when it is unavailable.</returns>
    private long GetAvailablePackSize(string chunksDir, string packName)
    {
        try
        {
            var packPath = BackupLayout.PackFilePath(chunksDir, packName);

            return fileOperationsService.FileExists(packPath) && !fileOperationsService.IsReparsePoint(packPath)
                ? fileOperationsService.GetFileSize(packPath)
                : -1;
        }
        catch (Exception exception) when (FileFailures.IsConfinedToOneFile(exception))
        {
            return -1;
        }
    }

    /// <summary>
    /// Awaits the store operation for a chunk, evicting a failed operation from the cache so a later
    /// file re-attempts it instead of reusing a permanently faulted task.
    /// </summary>
    /// <remarks>
    /// Only the operation this caller published is evicted, identified by reference, so an entry a
    /// concurrent caller won the race with is never removed. The failure is always rethrown.
    /// </remarks>
    /// <param name="chunkHashB64">The Base64-encoded content hash keying the chunk in the cache.</param>
    /// <param name="storedChunk">The operation actually held in the cache, which may belong to another caller.</param>
    /// <param name="candidateChunk">The operation this caller offered when adding the entry.</param>
    /// <param name="storedChunks">The shared cache of chunk store operations.</param>
    /// <returns>The chunk's reference, once the chunk is stored.</returns>
    private static async Task<ChunkManifestChunkRef> AwaitStoredChunkAsync(
        string chunkHashB64,
        Lazy<Task<ChunkManifestChunkRef>> storedChunk,
        Lazy<Task<ChunkManifestChunkRef>> candidateChunk,
        ConcurrentDictionary<string, Lazy<Task<ChunkManifestChunkRef>>> storedChunks
    )
    {
        try
        {
            return await storedChunk.Value.ConfigureAwait(false);
        }
        catch
        {
            if (ReferenceEquals(storedChunk, candidateChunk))
            {
                _ = storedChunks.TryRemove(
                    new KeyValuePair<string, Lazy<Task<ChunkManifestChunkRef>>>(chunkHashB64, candidateChunk)
                );
            }

            throw;
        }
    }

    /// <summary>
    /// Deletes what a published backup no longer needs: pack files the new manifest does not
    /// reference — including every pack of a backup a create has just replaced — packs set aside by
    /// verification that no entry still reads, and temporary files a crashed run left behind.
    /// </summary>
    /// <remarks>
    /// Pruning is best-effort cleanup that runs only after the manifest has been written, under the
    /// backup's exclusive lock, so nothing it does can lose data: a file that cannot be removed is
    /// left behind as a harmless orphan rather than failing an operation that has already completed.
    /// A pack set aside by verification is kept while the manifest still references it, because its
    /// undamaged chunks remain readable. Only names this program produces are touched, so files a
    /// user placed in the backup folder are never deleted.
    /// </remarks>
    /// <param name="backupRoot">The backup folder holding the manifest.</param>
    /// <param name="chunksDir">The directory holding the pack files.</param>
    /// <param name="referencedPacks">The names of the packs the new manifest references.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>
    /// <see langword="true"/> if every unneeded file was removed; <see langword="false"/> if one or
    /// more were left behind.
    /// </returns>
    internal async Task<bool> TryPruneBackupAsync(
        string backupRoot,
        string chunksDir,
        IEnumerable<string> referencedPacks,
        CancellationToken cancellationToken
    )
    {
        try
        {
            HashSet<string> expectedFileNames = new(
                referencedPacks.Select(static pack => pack + BackupConstants.AppFileExtension),
                StringComparer.OrdinalIgnoreCase
            );

            var pruned = true;

            foreach (
                var name in fileOperationsService
                    .GetDirectoryEntryNames(backupRoot)
                    .Where(BackupLayout.IsTemporaryFileName)
            )
            {
                pruned &= fileOperationsService.TryDeleteFile(Path.Join(backupRoot, name));
            }

            if (!fileOperationsService.DirectoryExists(chunksDir))
            {
                return pruned;
            }

            var existingFiles = await fileOperationsService
                .GetFilesAsync(chunksDir, "*", cancellationToken)
                .ConfigureAwait(false);

            foreach (var file in existingFiles)
            {
                var fileName = Path.GetFileName(file);
                var unneeded =
                    (BackupLayout.IsPackFileName(fileName) && !expectedFileNames.Contains(fileName))
                    || (
                        BackupLayout.IsQuarantinedPackFileName(fileName)
                        && !expectedFileNames.Contains(fileName[..^BackupConstants.QuarantineExtension.Length])
                    )
                    || BackupLayout.IsTemporaryFileName(fileName);

                if (unneeded)
                {
                    pruned &= fileOperationsService.TryDeleteFile(file);
                }
            }

            return pruned;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return false;
        }
    }

    /// <summary>
    /// Creates the backup folder and its chunks directory, refusing a chunks directory reached
    /// through a link.
    /// </summary>
    /// <param name="destinationPath">The backup folder.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The full path of the chunks directory.</returns>
    internal async Task<string> PrepareChunksDirectoryAsync(
        string destinationPath,
        CancellationToken cancellationToken
    )
    {
        await fileOperationsService
            .CreateDirectoryAsync(destinationPath, cancellationToken)
            .ConfigureAwait(false);

        var chunksDir = Path.Join(
            destinationPath,
            BackupConstants.ChunksDirectoryName
        );

        RestorePathGuard.EnsureNoReparsePointDescendants(
            fileOperationsService,
            destinationPath,
            chunksDir
        );
        await fileOperationsService
            .CreateDirectoryAsync(chunksDir, cancellationToken)
            .ConfigureAwait(false);
        RestorePathGuard.EnsureNoReparsePointDescendants(
            fileOperationsService,
            destinationPath,
            chunksDir
        );

        return chunksDir;
    }

    /// <summary>
    /// Deletes every pack file a run wrote, after the run failed or was cancelled before its manifest
    /// was published, and removes the chunks directory again when that leaves it empty.
    /// </summary>
    /// <remarks>
    /// The pack write still in flight is awaited first, so none is renamed into place afterwards.
    /// Every pack a run writes is new, under a random name, so none of them is a pack the previous
    /// manifest can still read. Cleanup is best-effort: a file that cannot be deleted stays behind
    /// as an orphan the next successful run prunes.
    /// </remarks>
    /// <param name="context">The run's pack writer, which records the pack files it wrote.</param>
    /// <param name="chunksDir">The chunks directory.</param>
    /// <returns>A task that completes once cleanup has finished.</returns>
    internal async Task DeleteWrittenPacksAsync(ChunkWriteContext context, string chunksDir)
    {
        await context.Packs.SettleAsync().ConfigureAwait(false);

        foreach (var packFile in context.Packs.WrittenPacks)
        {
            _ = fileOperationsService.TryDeleteFile(packFile);
        }

        try
        {
            if (
                fileOperationsService.DirectoryExists(chunksDir)
                && fileOperationsService.GetDirectoryEntryNames(chunksDir).Count is 0
            )
            {
                fileOperationsService.DeleteEmptyDirectory(chunksDir);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return;
        }
    }

    /// <summary>
    /// A pack the backup already held, with the live chunks an update's manifest still reads from it.
    /// </summary>
    /// <param name="Name">The pack's name.</param>
    /// <param name="Chunks">The live chunks the pack holds, ordered by offset.</param>
    /// <param name="LiveBytes">The number of bytes those chunks take up.</param>
    /// <param name="FileSize">The size of the pack file, padding included.</param>
    private sealed record class PackUsage(
        string Name,
        List<ChunkManifestChunkRef> Chunks,
        long LiveBytes,
        long FileSize
    )
    {
        /// <summary>
        /// Gets the number of bytes rewriting the pack would reclaim: its size less the padded size of
        /// its live chunks. Padding alone is never counted, so a pack whose chunks are all live is
        /// never rewritten however much padding it carries.
        /// </summary>
        public long DeadBytes =>
            Math.Max(
                this.FileSize
                    - PackPadding.GetPaddedLength((int)Math.Min(this.LiveBytes, BackupConstants.MaximumPackSize)),
                0
            );
    }
}
