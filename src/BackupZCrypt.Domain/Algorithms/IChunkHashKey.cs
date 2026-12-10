namespace BackupZCrypt.Domain.Algorithms;

/// <summary>
/// The key chunk hashes are computed under, created by the chunk hash strategy and kept in memory the
/// strategy manages: whoever holds it can hash chunks with it and dispose of it, but never reads its
/// bytes. Disposing of the key wipes it.
/// </summary>
public interface IChunkHashKey : IDisposable;
