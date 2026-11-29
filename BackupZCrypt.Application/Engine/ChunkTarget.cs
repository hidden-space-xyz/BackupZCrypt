using System.Collections.Concurrent;

namespace BackupZCrypt.Application.Engine;

/// <summary>
/// Where and how the chunks of one create or update are stored: the chunks directory, the archive's
/// chunk sealer and naming sub-key, and the deduplication cache every file of the run shares.
/// </summary>
/// <param name="ChunksDir">The directory encrypted chunk files are written into.</param>
/// <param name="Cipher">The archive's chunk sealer and naming sub-key.</param>
/// <param name="StoredChunks">The shared cache mapping a chunk hash to its in-flight or completed store operation.</param>
internal sealed record class ChunkTarget(
    string ChunksDir,
    ChunkCipherSet Cipher,
    ConcurrentDictionary<string, Lazy<Task>> StoredChunks
);
