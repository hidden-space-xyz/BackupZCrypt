using System.Buffers;
using System.Collections.Concurrent;
using System.Security.Cryptography;

using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Engine;

/// <summary>
/// The chunk store of a backup folder on the write side: it splits files into content-defined
/// chunks, compresses them as the archive's compression mode decides for each file, encrypts, and
/// appends each chunk once to the run's packs, deduplicating identical content, rewrites the packs
/// that waste the most space on chunks no file needs any more, and prunes or deletes pack files a
/// run no longer needs.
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
    /// The share of dead bytes at which an update that rewrites packs stops, unless
    /// <see cref="RepackBudget"/> stops it first, so packs are rewritten in batches rather than a few on
    /// every update.
    /// </summary>
    internal const double RepackTarget = 0.05;

    /// <summary>
    /// The live bytes one update may move out of the packs it rewrites, as a share of the bytes in the
    /// backup's packs.
    /// </summary>
    /// <remarks>
    /// Dead chunks are usually spread over many packs, so reclaiming them all at once would copy a large
    /// part of the backup and need that much free space. The budget keeps every update short instead, at
    /// the price of giving the space of a big deletion back over several updates, each of which rewrites
    /// packs only while more than <see cref="RepackThreshold"/> of the backup is still dead.
    /// </remarks>
    internal const double RepackBudget = 0.10;

    /// <summary>
    /// Splits a file into content-defined chunks, appends each chunk encrypted to the run's packs,
    /// and returns the manifest entry that reconstructs it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The file is read in order, while its chunks are hashed, compressed, encrypted, and appended
    /// concurrently, each holding room for its size in the run's chunk budget until it is in a pack.
    /// A large file therefore uses every processor instead of one, and the chunk memory alive at once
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
    /// <param name="context">The run's chunk budget and pack writer.</param>
    /// <param name="tracker">The progress tracker that is told about every chunk read.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The manifest entry describing the file and its ordered chunk references.</returns>
    /// <exception cref="InvalidOperationException">A pack of the run could not be written.</exception>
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
                bufferSize: 0
            );

            await foreach (
                var chunk in chunkingStrategy
                    .ChunkAsync(fileStream, cancellationToken)
                    .ConfigureAwait(false)
            )
            {
                var chunkLength = chunk.Memory.Length;

                try
                {
                    await context.Chunks.AcquireAsync(chunkLength, cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    chunk.Dispose();
                    throw;
                }

                pending.Add(
                    Task.Run(
                        () => StoreChunkAsync(chunk, compression, target, context, cancellationToken),
                        CancellationToken.None
                    )
                );

                tracker.AddBytes(chunkLength);
            }

            var chunkRefs = new List<ChunkManifestChunkRef>(pending.Count);
            foreach (var chunk in pending)
            {
                chunkRefs.Add(await chunk.ConfigureAwait(false));
            }

            return ManifestEntries.WithMetadata(
                new ChunkManifestFileEntry(
                    relativePath,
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
    /// then gives back the chunk's room in the budget and wipes its plaintext once the chunk is in a
    /// pack.
    /// </summary>
    /// <remarks>
    /// The chunk hash is computed here, on a pool thread, rather than by the reader, so a large file
    /// is read and chunked at the speed of the chunker alone while hashing, compression, and
    /// encryption of its chunks run in parallel.
    /// </remarks>
    /// <param name="chunk">The plaintext of the chunk, owned by this call, which disposes of it.</param>
    /// <param name="compression">Whether the chunk is compressed before it is encrypted, should it be stored.</param>
    /// <param name="target">The chunks directory, cipher, and deduplication cache of the run.</param>
    /// <param name="context">The run's chunk budget and pack writer.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The chunk's reference, with the location of its stored bytes.</returns>
    private static async Task<ChunkManifestChunkRef> StoreChunkAsync(
        IMemoryOwner<byte> chunk,
        ChunkCompression compression,
        ChunkTarget target,
        ChunkWriteContext context,
        CancellationToken cancellationToken
    )
    {
        var chunkData = chunk.Memory;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            var chunkHash = target.Cipher.Hash(chunkData.Span);
            var hash = ChunkHash.FromBytes(chunkHash);

            var chunkOperation = new Lazy<Task<ChunkManifestChunkRef>>(
                () =>
                    SealAndAppendChunkAsync(
                        chunkData,
                        chunkHash,
                        hash,
                        compression,
                        target.Cipher,
                        context.Packs,
                        cancellationToken
                    ),
                LazyThreadSafetyMode.ExecutionAndPublication
            );

            var storedChunk = target.StoredChunks.GetOrAdd(hash, chunkOperation);

            return await AwaitStoredChunkAsync(hash, storedChunk, chunkOperation, target.StoredChunks)
                .ConfigureAwait(false);
        }
        finally
        {
            chunk.Dispose();
            context.Chunks.Release(chunkData.Length);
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
    /// Seals a chunk and appends the stored bytes to the run's open pack.
    /// </summary>
    /// <remarks>
    /// The chunk is sealed into a pooled buffer that is wiped once it is copied into the pack; the
    /// plaintext and the chunk hash are owned by the caller and are only read before the first
    /// asynchronous wait, while sealing.
    /// </remarks>
    /// <param name="chunkData">The plaintext bytes of the chunk.</param>
    /// <param name="chunkHash">The keyed hash of the chunk.</param>
    /// <param name="hash">The value of <paramref name="chunkHash"/> the chunk reference records.</param>
    /// <param name="compression">Whether the chunk is compressed before it is encrypted.</param>
    /// <param name="sealer">The sealer that turns the chunk into its stored bytes.</param>
    /// <param name="packs">The pack writer of the run.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The chunk's reference, with the location of its stored bytes and whether they are compressed.</returns>
    private static async Task<ChunkManifestChunkRef> SealAndAppendChunkAsync(
        ReadOnlyMemory<byte> chunkData,
        byte[] chunkHash,
        ChunkHash hash,
        ChunkCompression compression,
        ChunkSealer sealer,
        PackWriter packs,
        CancellationToken cancellationToken
    )
    {
        var (storedChunk, compressed) = sealer.Seal(chunkData.Span, chunkHash, compression);

        using (storedChunk)
        {
            var (pack, offset) = await packs.AppendAsync(storedChunk.Memory, cancellationToken).ConfigureAwait(false);

            return new ChunkManifestChunkRef(
                hash,
                chunkData.Length,
                pack,
                offset,
                storedChunk.Length,
                compressed
            );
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
    /// <returns>A cache keyed by chunk hash.</returns>
    internal static ConcurrentDictionary<ChunkHash, Lazy<Task<ChunkManifestChunkRef>>> BuildStoredChunkCache(
        IReadOnlyList<ChunkManifestFileEntry> manifestFiles
    )
    {
        var storedChunks = new ConcurrentDictionary<ChunkHash, Lazy<Task<ChunkManifestChunkRef>>>();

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
        ConcurrentDictionary<ChunkHash, Lazy<Task<ChunkManifestChunkRef>>> storedChunks,
        IReadOnlyList<ChunkManifestFileEntry> manifestFiles,
        string chunksDir,
        ChunkSealer cipher
    )
    {
        HashSet<ChunkHash> inspectedHashes = [];
        var packSizes = new Dictionary<string, long>(StringComparer.Ordinal);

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
        ConcurrentDictionary<ChunkHash, Lazy<Task<ChunkManifestChunkRef>>> storedChunks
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
    /// their live chunks into new packs and pointing the entries at the new locations.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A pack holding no live chunk at all is simply deleted by <see cref="TryPruneBackupAsync"/>.
    /// Only packs the backup held before this run are considered, and only once their dead bytes pass
    /// <see cref="RepackThreshold"/> of their size; packs are then rewritten, most wasteful first,
    /// until the dead bytes fall to <see cref="RepackTarget"/> or the next pack would take the live bytes
    /// moved past <see cref="RepackBudget"/>, in which case a later update goes on. The first pack is
    /// rewritten whatever it holds, so every update that starts reclaims something. Every moved chunk is
    /// sealed again under a fresh nonce, so a moved chunk cannot be matched between the old pack and the
    /// new one.
    /// </para>
    /// <para>
    /// A pack that cannot be read, or one of whose chunks fails authentication, is left as it is:
    /// none of its chunks moves, and verification reports the damage.
    /// </para>
    /// <para>
    /// Every pack read stays on disk, so the entries passed in remain valid until the returned ones are
    /// published. A caller that cannot write the new packs deletes them and keeps the entries it had.
    /// </para>
    /// </remarks>
    /// <param name="entries">The entries of the manifest about to be written.</param>
    /// <param name="previousPacks">The names of the packs the backup's previous manifest referenced.</param>
    /// <param name="target">The chunks directory and cipher of the run.</param>
    /// <param name="packs">The pack writer moved chunks are appended to, which takes no other chunk.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The entries, with the chunks that moved pointing at their new locations.</returns>
    /// <exception cref="InvalidOperationException">A new pack could not be written.</exception>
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
            .DistinctBy(static chunk => chunk.Hash)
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

        Dictionary<ChunkHash, ChunkManifestChunkRef> moved = [];
        var movedBytes = 0L;

        foreach (var pack in candidates.OrderByDescending(static pack => (double)pack.DeadBytes / pack.FileSize))
        {
            if (
                deadBytes <= totalBytes * RepackTarget
                || (movedBytes > 0 && movedBytes + pack.LiveBytes > totalBytes * RepackBudget)
            )
            {
                break;
            }

            if (await this.TryRepackAsync(pack, target, packs, moved, cancellationToken).ConfigureAwait(false))
            {
                deadBytes -= pack.DeadBytes;
                movedBytes += pack.LiveBytes;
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
    /// Reads one pack, seals each of its live chunks again, and appends them to the new packs,
    /// recording where each one moved; nothing moves unless every chunk of the pack opens.
    /// </summary>
    /// <param name="pack">The pack to rewrite and the live chunks it holds, in pack order.</param>
    /// <param name="target">The chunks directory and cipher of the run.</param>
    /// <param name="packs">The pack writer moved chunks are appended to.</param>
    /// <param name="moved">The new reference of every chunk moved so far, keyed by chunk hash.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns><see langword="true"/> when the pack's chunks moved.</returns>
    /// <exception cref="InvalidOperationException">A new pack could not be written.</exception>
    private async Task<bool> TryRepackAsync(
        PackUsage pack,
        ChunkTarget target,
        PackWriter packs,
        Dictionary<ChunkHash, ChunkManifestChunkRef> moved,
        CancellationToken cancellationToken
    )
    {
        var resealed = new List<(ChunkManifestChunkRef Chunk, PooledBuffer StoredChunk)>(pack.Chunks.Count);

        try
        {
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

                    resealed.Add((chunk, target.Cipher.Reseal(packFile.AsSpan(chunk.Offset, chunk.Length), chunk.Hash.ToArray())));
                }
            }
            catch (Exception exception)
                when (exception is CryptographicException || FileFailures.IsConfinedToOneFile(exception))
            {
                return false;
            }

            foreach (var (chunk, storedChunk) in resealed)
            {
                var (packName, offset) = await packs
                    .AppendAsync(storedChunk.Memory, cancellationToken)
                    .ConfigureAwait(false);
                moved[chunk.Hash] = chunk with { Pack = packName, Offset = offset };
            }

            return true;
        }
        finally
        {
            foreach (var (_, storedChunk) in resealed)
            {
                storedChunk.Dispose();
            }
        }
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
        ChunkSealer cipher,
        Dictionary<string, long> packSizes
    )
    {
        if (!packSizes.TryGetValue(chunk.Pack, out var packSize))
        {
            packSize = this.GetAvailablePackSize(chunksDir, chunk.Pack);
            packSizes.Add(chunk.Pack, packSize);
        }

        return packSize >= (long)chunk.Offset + chunk.Length
            && cipher.IsPlausibleStoredSize(chunk.Length, chunk.Size, chunk.Compressed);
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
    /// <param name="hash">The keyed hash keying the chunk in the cache.</param>
    /// <param name="storedChunk">The operation actually held in the cache, which may belong to another caller.</param>
    /// <param name="candidateChunk">The operation this caller offered when adding the entry.</param>
    /// <param name="storedChunks">The shared cache of chunk store operations.</param>
    /// <returns>The chunk's reference, once the chunk is stored.</returns>
    private static async Task<ChunkManifestChunkRef> AwaitStoredChunkAsync(
        ChunkHash hash,
        Lazy<Task<ChunkManifestChunkRef>> storedChunk,
        Lazy<Task<ChunkManifestChunkRef>> candidateChunk,
        ConcurrentDictionary<ChunkHash, Lazy<Task<ChunkManifestChunkRef>>> storedChunks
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
                    new KeyValuePair<ChunkHash, Lazy<Task<ChunkManifestChunkRef>>>(hash, candidateChunk)
                );
            }

            throw;
        }
    }

    /// <summary>
    /// Deletes what the backup in a folder does not need: pack files its manifest does not reference —
    /// including every pack of a backup a create has just replaced and those of a run that crashed —
    /// packs set aside by verification that no entry still reads, and temporary files a crashed run left
    /// behind.
    /// </summary>
    /// <remarks>
    /// Pruning is best-effort cleanup that runs under the backup's exclusive lock, against the manifest
    /// the folder holds at that moment: before a run writes anything, so what a crashed run left does
    /// not take up the space the next one needs, and again once the run has published its manifest. It
    /// can therefore lose no data, and a file that cannot be removed is left behind as a harmless orphan
    /// rather than failing the operation. A pack set aside by verification is kept while the manifest
    /// still references it, because its undamaged chunks remain readable. Only names this program
    /// produces are touched, so files a user placed in the backup folder are never deleted.
    /// </remarks>
    /// <param name="backupRoot">The backup folder holding the manifest.</param>
    /// <param name="chunksDir">The directory holding the pack files.</param>
    /// <param name="referencedPacks">The names of the packs the manifest references, or none when the folder holds no manifest.</param>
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
            var expectedFileNames = new HashSet<string>(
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
                .GetFilesAsync(chunksDir, cancellationToken)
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
    /// <exception cref="InvalidDataException">The chunks directory is a link.</exception>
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
    /// was published, or those an update rewrote when one of them could not be written, and removes the
    /// chunks directory again when that leaves it empty.
    /// </summary>
    /// <remarks>
    /// The pack write still in flight is awaited first, so none is renamed into place afterwards.
    /// Every pack a run writes is new, under a random name, so none of them is a pack the previous
    /// manifest can still read. Cleanup is best-effort: a file that cannot be deleted stays behind
    /// as an orphan the next update prunes before it writes, as does a create when the folder holds no
    /// manifest.
    /// </remarks>
    /// <param name="context">The context whose pack writer records the pack files to delete.</param>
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
                    - LengthPadding.GetPaddedLength((int)Math.Min(this.LiveBytes, BackupConstants.MaximumPackSize)),
                0
            );
    }
}
