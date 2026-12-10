using BackupZCrypt.Domain.Algorithms;

using Key = NSec.Cryptography.Key;

namespace BackupZCrypt.Infrastructure.Algorithms.Encryption;

/// <summary>
/// An encryption key held by libsodium, through NSec, in memory it allocates apart from the managed
/// heap and wipes when the key is disposed of. The key cannot be exported, so its bytes never leave
/// that memory.
/// </summary>
/// <param name="algorithm">The cipher the key was created for.</param>
/// <param name="key">The NSec key, whose ownership passes to this instance.</param>
internal sealed class NSecEncryptionKey(EncryptionAlgorithm algorithm, Key key) : IEncryptionKey
{
    /// <summary>
    /// Gets the cipher the key was created for.
    /// </summary>
    public EncryptionAlgorithm Algorithm { get; } = algorithm;

    /// <summary>
    /// Gets the NSec key the cipher encrypts and decrypts with.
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
