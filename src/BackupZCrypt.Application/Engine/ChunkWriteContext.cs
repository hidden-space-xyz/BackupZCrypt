namespace BackupZCrypt.Application.Engine;

/// <summary>
/// The resources one create or update shares between its files: the budget bounding the chunks
/// processed at once, and the pack writer that records the pack files the run wrote.
/// </summary>
/// <remarks>
/// An update holds a second one for the packs it rewrites, so a failure to write those deletes them
/// without touching the packs that hold the files of the run.
/// </remarks>
/// <param name="chunks">The budget a chunk takes room in while it is compressed, encrypted, and appended to a pack.</param>
/// <param name="packs">The writer every stored chunk of the run is appended to, owned by the context.</param>
internal sealed class ChunkWriteContext(MemoryBudget chunks, PackWriter packs) : IDisposable
{
    /// <summary>
    /// Gets the budget a chunk takes room in, for its plaintext size, while it is compressed,
    /// encrypted, and appended to a pack.
    /// </summary>
    public MemoryBudget Chunks { get; } = chunks;

    /// <summary>
    /// Gets the writer every stored chunk of the run is appended to.
    /// </summary>
    public PackWriter Packs { get; } = packs;

    /// <summary>
    /// Releases the pack writer.
    /// </summary>
    public void Dispose()
    {
        this.Packs.Dispose();
    }
}
