using BackupZCrypt.Domain.Algorithms;

using Key = NSec.Cryptography.Key;

namespace BackupZCrypt.Infrastructure.Algorithms.Hashing;

/// <summary>
/// A chunk hash key held by libsodium, through NSec, in memory it allocates apart from the managed
/// heap and wipes when the key is disposed of. The key cannot be exported, so its bytes never leave
/// that memory.
/// </summary>
/// <param name="key">The NSec key, whose ownership passes to this instance.</param>
internal sealed class NSecChunkHashKey(Key key) : IChunkHashKey
{
    /// <summary>
    /// Gets the NSec key chunks are hashed with.
    /// </summary>
    internal Key Key { get; } = key;

    /// <summary>
    /// Wipes and releases the key.
    /// </summary>
    public void Dispose()
    {
        this.Key.Dispose();
    }
}
