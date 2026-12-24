using System.Collections.Concurrent;

using BackupZCrypt.Domain.Algorithms;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.UnitTests.Application.Support;

/// <summary>
/// Archive keys whose sub-keys record when they are disposed of, so a test can tell whether whoever owns
/// them wiped them, and strategies that expand such keys for code that derives them itself.
/// </summary>
internal static class TrackedKeys
{
    public static ArchiveKeys Create(EncryptionAlgorithm algorithm = EncryptionAlgorithm.Aegis256)
    {
        return ArchiveKeys.FromMasterKey(new byte[32], new EncryptionStrategy(algorithm), new ChunkHashStrategy());
    }

    public static bool IsWiped(ArchiveKeys keys)
    {
        ArgumentNullException.ThrowIfNull(keys);

        return ((Key)keys.ChunkEncryptionKey).IsDisposed
            && ((Key)keys.ManifestEncryptionKey).IsDisposed
            && ((Key)keys.ChunkHashKey).IsDisposed;
    }

    public static bool IsUntouched(ArchiveKeys keys)
    {
        ArgumentNullException.ThrowIfNull(keys);

        return !((Key)keys.ChunkEncryptionKey).IsDisposed
            && !((Key)keys.ManifestEncryptionKey).IsDisposed
            && !((Key)keys.ChunkHashKey).IsDisposed;
    }

    /// <summary>
    /// A sub-key without key material that records whether it was disposed of.
    /// </summary>
    internal sealed class Key : IEncryptionKey, IChunkHashKey
    {
        private int disposed;

        public bool IsDisposed => Volatile.Read(ref this.disposed) is not 0;

        public void Dispose()
        {
            _ = Interlocked.Exchange(ref this.disposed, 1);
        }
    }

    /// <summary>
    /// A cipher that encrypts nothing and only expands tracked keys, listed in the order they were asked for.
    /// </summary>
    /// <param name="id">The algorithm this strategy stands in for.</param>
    internal sealed class EncryptionStrategy(EncryptionAlgorithm id) : IEncryptionAlgorithmStrategy
    {
        private readonly ConcurrentQueue<Key> expanded = new();

        public EncryptionAlgorithm Id { get; } = id;

        public IReadOnlyList<Key> Expanded => [.. this.expanded];

        public IEncryptionKey ExpandKey(ReadOnlySpan<byte> masterKey, ReadOnlySpan<byte> context)
        {
            var key = new Key();
            this.expanded.Enqueue(key);
            return key;
        }

        public void EncryptChunk(
            ReadOnlySpan<byte> plaintext,
            IEncryptionKey key,
            ReadOnlySpan<byte> nonce,
            ReadOnlySpan<byte> associatedData,
            Span<byte> destination
        )
        {
            throw new NotSupportedException();
        }

        public void DecryptChunk(
            ReadOnlySpan<byte> ciphertext,
            IEncryptionKey key,
            ReadOnlySpan<byte> nonce,
            ReadOnlySpan<byte> associatedData,
            Span<byte> destination
        )
        {
            throw new NotSupportedException();
        }
    }

    /// <summary>
    /// A chunk hash that hashes nothing and only expands tracked keys, listed in the order they were asked for.
    /// </summary>
    internal sealed class ChunkHashStrategy : IChunkHashStrategy
    {
        private readonly ConcurrentQueue<Key> expanded = new();

        public IReadOnlyList<Key> Expanded => [.. this.expanded];

        public IChunkHashKey ExpandKey(ReadOnlySpan<byte> masterKey, ReadOnlySpan<byte> context)
        {
            var key = new Key();
            this.expanded.Enqueue(key);
            return key;
        }

        public void ComputeHash(ReadOnlySpan<byte> chunk, IChunkHashKey key, Span<byte> destination)
        {
            throw new NotSupportedException();
        }
    }
}
