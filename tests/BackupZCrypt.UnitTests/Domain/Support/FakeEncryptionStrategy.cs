using System.Text;

using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.UnitTests.Domain.Support;

/// <summary>
/// A cipher strategy that records every key expansion and hands out keys that record their disposal,
/// optionally failing on a chosen expansion. It encrypts nothing.
/// </summary>
/// <param name="id">The algorithm the strategy claims to implement.</param>
/// <param name="failOnExpansion">The one-based expansion that throws, or zero to never throw.</param>
internal sealed class FakeEncryptionStrategy(EncryptionAlgorithm id, int failOnExpansion = 0) : IEncryptionAlgorithmStrategy
{
    public EncryptionAlgorithm Id { get; } = id;

    internal InvalidOperationException ExpansionFailure { get; } = new("Expansion failed.");

    internal List<(byte[] MasterKey, string Context)> Expansions { get; } = [];

    internal List<FakeEncryptionKey> CreatedKeys { get; } = [];

    public IEncryptionKey ExpandKey(ReadOnlySpan<byte> masterKey, ReadOnlySpan<byte> context)
    {
        this.Expansions.Add((masterKey.ToArray(), Encoding.UTF8.GetString(context)));

        if (this.Expansions.Count == failOnExpansion)
        {
            throw this.ExpansionFailure;
        }

        var key = new FakeEncryptionKey(this.Id);
        this.CreatedKeys.Add(key);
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
/// An encryption key that only records whether it was disposed of.
/// </summary>
/// <param name="algorithm">The cipher the key claims to belong to.</param>
internal sealed class FakeEncryptionKey(EncryptionAlgorithm algorithm) : IEncryptionKey
{
    public EncryptionAlgorithm Algorithm { get; } = algorithm;

    internal bool IsDisposed { get; private set; }

    public void Dispose()
    {
        this.IsDisposed = true;
    }
}
