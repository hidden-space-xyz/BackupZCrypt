using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.Test.Common;

/// <summary>
/// A key without key material that records whether it was disposed of, handed out by
/// <see cref="RecordingKeyExpansionStrategy"/>.
/// </summary>
/// <param name="algorithm">The cipher the key claims to be for.</param>
internal sealed class RecordingEncryptionKey(EncryptionAlgorithm algorithm) : IEncryptionKey
{
    /// <summary>
    /// Gets the cipher the key claims to be for.
    /// </summary>
    public EncryptionAlgorithm Algorithm { get; } = algorithm;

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
