namespace BackupZCrypt.Domain.Algorithms;

/// <summary>
/// A symmetric key of one cipher, created by that cipher's strategy and kept in memory the strategy
/// manages: whoever holds it can encrypt and decrypt with it and dispose of it, but never reads its
/// bytes. Disposing of the key wipes it.
/// </summary>
public interface IEncryptionKey : IDisposable
{
    /// <summary>
    /// Gets the cipher the key was created for, the only one that accepts it.
    /// </summary>
    public EncryptionAlgorithm Algorithm { get; }
}
