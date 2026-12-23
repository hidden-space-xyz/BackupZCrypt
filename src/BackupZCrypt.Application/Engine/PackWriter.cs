using System.Security.Cryptography;

using BackupZCrypt.Application.FileSystem;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Application.Engine;

/// <summary>
/// Gathers the stored chunks of one create or update into pack files: each chunk is appended to the
/// open pack, and a pack that cannot take the next chunk is padded and written while the next one
/// fills.
/// </summary>
/// <remarks>
/// <para>
/// Writing chunks in packs keeps the number of files in a backup folder small, and leaves someone
/// reading that folder only the padded sizes of packs to look at, never the exact size of a chunk.
/// The padding is random bytes, which cannot be told apart from the ciphertext they follow.
/// </para>
/// <para>
/// One pack is written at a time, in the background, so sealing goes on while a pack is flushed to
/// disk; a pack that fills before the previous one is written waits for it. Two pack buffers take
/// turns: the open pack fills one while the other is written, and a closed pack is padded in place
/// and written straight from its buffer, so no pack is ever copied or allocated again. A failed pack
/// write holds chunks of many files, so it is reported as an <see cref="InvalidOperationException"/>,
/// which the engine treats as fatal for everything the writer took, the whole run or only the packs an
/// update rewrites, rather than as a failure of whichever file came next, and every later call that
/// closes a pack or completes the run reports it again. Pack writes are never cancelled half-way:
/// cancellation is observed between packs, and <see cref="SettleAsync"/> lets a run that stops wait for
/// the write in flight before it deletes what it wrote.
/// </para>
/// </remarks>
/// <param name="fileOperationsService">The service pack files are written with.</param>
/// <param name="chunksDirectory">The directory pack files are written into.</param>
internal sealed class PackWriter(IFileOperationsService fileOperationsService, string chunksDirectory) : IDisposable
{
    /// <summary>
    /// Serializes access to the open pack.
    /// </summary>
    private readonly SemaphoreSlim gate = new(1, 1);

    /// <summary>
    /// The paths of the pack files whose write this run has started.
    /// </summary>
    private readonly List<string> writtenPacks = [];

    /// <summary>
    /// The contents of the open pack, allocated when the first chunk is appended.
    /// </summary>
    private byte[]? buffer;

    /// <summary>
    /// The buffer of the pack written last, which the next pack fills once that write has finished, or
    /// <see langword="null"/> until the first pack is closed.
    /// </summary>
    private byte[]? spareBuffer;

    /// <summary>
    /// The number of bytes the open pack holds; zero when no pack is open.
    /// </summary>
    private int length;

    /// <summary>
    /// The name of the open pack.
    /// </summary>
    private string packName = string.Empty;

    /// <summary>
    /// The write of the last pack closed, which may still be in flight.
    /// </summary>
    private Task pendingWrite = Task.CompletedTask;

    /// <summary>
    /// Gets the paths of the pack files this run has written or started to write.
    /// </summary>
    /// <remarks>
    /// Read it only once no chunk is being appended, as the engine does when a run ends.
    /// </remarks>
    public IReadOnlyList<string> WrittenPacks => this.writtenPacks;

    /// <summary>
    /// Appends a stored chunk to the open pack, first closing that pack if the chunk would take it
    /// past <see cref="BackupConstants.MaximumPackSize"/>.
    /// </summary>
    /// <param name="storedChunk">The stored chunk, copied into the pack.</param>
    /// <param name="cancellationToken">A token to cancel waiting for the pack.</param>
    /// <returns>The name of the pack the chunk was appended to and its offset there.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The chunk is larger than a pack can hold.</exception>
    /// <exception cref="InvalidOperationException">A pack this run closed could not be written.</exception>
    public async Task<(string Pack, int Offset)> AppendAsync(
        ReadOnlyMemory<byte> storedChunk,
        CancellationToken cancellationToken
    )
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(storedChunk.Length, BackupConstants.MaximumPackSize);

        await this.gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            if (this.length > 0 && this.length + storedChunk.Length > BackupConstants.MaximumPackSize)
            {
                await this.ClosePackAsync().ConfigureAwait(false);
            }

            if (this.length is 0)
            {
                this.buffer ??= GC.AllocateUninitializedArray<byte>(BackupConstants.MaximumPackSize);
                this.packName = BackupLayout.NewPackName();
            }

            storedChunk.Span.CopyTo(this.buffer.AsSpan(this.length));
            var offset = this.length;
            this.length += storedChunk.Length;

            return (this.packName, offset);
        }
        finally
        {
            _ = this.gate.Release();
        }
    }

    /// <summary>
    /// Closes the open pack, if any, and waits until every pack of the run is on disk.
    /// </summary>
    /// <remarks>
    /// Chunks may still be appended afterwards; they start a new pack.
    /// </remarks>
    /// <param name="cancellationToken">A token to cancel waiting for the open pack.</param>
    /// <returns>A task that completes once every pack written so far is durable.</returns>
    /// <exception cref="InvalidOperationException">A pack could not be written.</exception>
    public async Task CompleteAsync(CancellationToken cancellationToken)
    {
        await this.gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            if (this.length > 0)
            {
                await this.ClosePackAsync().ConfigureAwait(false);
            }

            await this.AwaitPendingWriteAsync().ConfigureAwait(false);
        }
        finally
        {
            _ = this.gate.Release();
        }
    }

    /// <summary>
    /// Waits for the pack write in flight, if any, whatever its outcome, so a run that stops can
    /// delete every pack it wrote without one being renamed into place afterwards.
    /// </summary>
    /// <returns>A task that completes once no pack write is in flight.</returns>
    public async Task SettleAsync()
    {
        try
        {
            await this.pendingWrite.ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return;
        }
    }

    /// <summary>
    /// Releases the gate.
    /// </summary>
    public void Dispose()
    {
        this.gate.Dispose();
    }

    /// <summary>
    /// Pads the open pack in place and starts writing it from its buffer on a pool thread once the
    /// previous pack is on disk, then hands the buffer that pack was written from to the next pack.
    /// </summary>
    /// <remarks>
    /// The flush to disk never runs on the thread that holds the gate. The buffer being written is not
    /// touched again until its write has finished, which the next close waits for before it reuses it.
    /// </remarks>
    /// <returns>A task that completes once the write has started.</returns>
    /// <exception cref="InvalidOperationException">The previous pack could not be written.</exception>
    private async Task ClosePackAsync()
    {
        await this.AwaitPendingWriteAsync().ConfigureAwait(false);

        var packFile = this.buffer;
        var paddedLength = LengthPadding.GetPaddedLength(this.length);
        RandomNumberGenerator.Fill(packFile.AsSpan(this.length, paddedLength - this.length));

        var packPath = BackupLayout.PackFilePath(chunksDirectory, this.packName);
        this.writtenPacks.Add(packPath);
        this.length = 0;
        this.buffer = this.spareBuffer;
        this.spareBuffer = packFile;
        this.pendingWrite = Task.Run(
            () =>
                fileOperationsService.WriteAllBytesAtomicallyAsync(
                    packPath,
                    packFile.AsMemory(0, paddedLength),
                    CancellationToken.None
                ),
            CancellationToken.None
        );
    }

    /// <summary>
    /// Waits for the pack write in flight, reporting its failure as fatal to the run.
    /// </summary>
    /// <returns>A task that completes once the write has succeeded.</returns>
    /// <exception cref="InvalidOperationException">The pack could not be written.</exception>
    private async Task AwaitPendingWriteAsync()
    {
        try
        {
            await this.pendingWrite.ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw new InvalidOperationException(exception.Message, exception);
        }
    }
}
