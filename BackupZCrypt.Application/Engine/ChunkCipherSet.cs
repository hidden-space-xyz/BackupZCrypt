using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Engine;

/// <summary>
/// Carries what the chunks of one archive are stored and read with: the sealer that turns a chunk
/// into its stored bytes and back.
/// </summary>
/// <remarks>
/// The set holds the very key array <see cref="ArchiveKeys"/> owns rather than a copy of it, so it
/// neither extends the lifetime of the key nor changes when it is wiped: the operation's
/// <see cref="ArchiveKeys"/> is still the only owner and still zeroes it on dispose. It is only built
/// by <see cref="For"/>, so the sealer always comes from the archive's key schedule.
/// </remarks>
internal sealed class ChunkCipherSet
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ChunkCipherSet"/> class.
    /// </summary>
    /// <param name="sealer">The sealer chunks are stored and read with.</param>
    private ChunkCipherSet(ChunkSealer sealer)
    {
        this.Sealer = sealer;
    }

    /// <summary>
    /// Gets the sealer chunks are stored and read with.
    /// </summary>
    public ChunkSealer Sealer { get; }

    /// <summary>
    /// Builds the set for an archive from its key schedule and the strategies its manifest names.
    /// </summary>
    /// <param name="keys">The archive's keys, which stay owned by the caller.</param>
    /// <param name="encryptionStrategy">The cipher the archive's chunks are encrypted with.</param>
    /// <param name="compressionStrategy">The compression applied before encryption, or <see langword="null"/> when disabled.</param>
    /// <returns>The set sharing the caller's key array.</returns>
    public static ChunkCipherSet For(
        ArchiveKeys keys,
        IEncryptionAlgorithmStrategy encryptionStrategy,
        ICompressionStrategy? compressionStrategy
    )
    {
        ArgumentNullException.ThrowIfNull(keys);

        return new(new ChunkSealer(keys.ChunkEncryptionKey, encryptionStrategy, compressionStrategy));
    }
}
