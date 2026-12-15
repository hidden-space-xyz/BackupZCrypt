using System.Collections.Concurrent;

using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Engine;

/// <summary>
/// Where and how the chunks of one create or update are stored: the chunks directory, the archive's
/// chunk sealer and compression mode, and the deduplication cache every file of the run shares.
/// </summary>
/// <param name="ChunksDir">The directory pack files are written into.</param>
/// <param name="Cipher">The archive's chunk sealer.</param>
/// <param name="Compression">The compression mode the archive's new chunks are written with.</param>
/// <param name="StoredChunks">
/// The shared cache mapping a chunk hash to its in-flight or completed store operation, which resolves
/// to the chunk's reference and location.
/// </param>
internal sealed record class ChunkTarget(
    string ChunksDir,
    ChunkCipherSet Cipher,
    CompressionMode Compression,
    ConcurrentDictionary<ChunkHash, Lazy<Task<ChunkManifestChunkRef>>> StoredChunks
);
