namespace BackupZCrypt.Application.Engine;

/// <summary>
/// Chunks of one pack a verification reads at once, in offset order.
/// </summary>
/// <param name="Pack">The name of the pack the chunks are stored in.</param>
/// <param name="Offset">The position in the pack of the first stored chunk.</param>
/// <param name="Length">The number of bytes from there to the end of the last stored chunk.</param>
/// <param name="LargestChunk">The plaintext size of the largest chunk.</param>
/// <param name="Chunks">The indexes of the chunks in the <see cref="VerificationPlan"/>.</param>
internal sealed record class ChunkRun(string Pack, int Offset, int Length, int LargestChunk, IReadOnlyList<int> Chunks)
{
    /// <summary>
    /// Gets the room the run takes in the chunk budget for as long as it is read and checked.
    /// </summary>
    /// <remarks>
    /// The budget counts the plaintext bytes of chunks, and each one stands for up to three bytes of
    /// memory, because a chunk is also held sealed and compressed while it is processed. A run holds
    /// everything read from the pack and, one chunk after another, its compressed form and its
    /// plaintext, so it takes a third of the most those add up to. A run of one chunk takes about the
    /// size of the chunk, as every chunk a restore reads does.
    /// </remarks>
    internal long Room => (this.Length + (2L * this.LargestChunk) + 2) / 3;
}
