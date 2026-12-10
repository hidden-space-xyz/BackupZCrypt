using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.Test.Common;

/// <summary>
/// A chunk hash key without key material that records whether it was disposed of, handed out by
/// <see cref="RecordingChunkHashStrategy"/>.
/// </summary>
internal sealed class RecordingChunkHashKey : IChunkHashKey
{
    /// <summary>
    /// Gets a value indicating whether the key was disposed of.
    /// </summary>
    public bool IsDisposed { get; private set; }

    /// <summary>
    /// Records the disposal.
    /// </summary>
    public void Dispose()
    {
        this.IsDisposed = true;
    }
}
