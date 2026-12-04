namespace BackupZCrypt.Application.Engine;

/// <summary>
/// The resources one create or update shares between its files: the slots bounding how many chunks
/// are processed at once, and the pack writer that records the pack files the run wrote.
/// </summary>
/// <param name="maximumChunksInFlight">The number of chunks processed at once.</param>
/// <param name="packs">The writer every stored chunk of the run is appended to, owned by the context.</param>
internal sealed class ChunkWriteContext(int maximumChunksInFlight, PackWriter packs) : IDisposable
{
    /// <summary>
    /// Gets the slots a chunk takes while it is compressed, encrypted, and appended to a pack.
    /// </summary>
    public SemaphoreSlim ChunkSlots { get; } = new(maximumChunksInFlight, maximumChunksInFlight);

    /// <summary>
    /// Gets the writer every stored chunk of the run is appended to.
    /// </summary>
    public PackWriter Packs { get; } = packs;

    /// <summary>
    /// Releases the chunk slots and the pack writer.
    /// </summary>
    public void Dispose()
    {
        this.ChunkSlots.Dispose();
        this.Packs.Dispose();
    }
}
