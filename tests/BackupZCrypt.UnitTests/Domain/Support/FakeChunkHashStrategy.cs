using System.Text;

using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.UnitTests.Domain.Support;

/// <summary>
/// A chunk hash strategy that records every key expansion and hands out keys that record their
/// disposal, optionally failing every expansion. It hashes nothing.
/// </summary>
/// <param name="fail">Whether every expansion throws.</param>
internal sealed class FakeChunkHashStrategy(bool fail = false) : IChunkHashStrategy
{
    internal InvalidOperationException ExpansionFailure { get; } = new("Expansion failed.");

    internal List<(byte[] MasterKey, string Context)> Expansions { get; } = [];

    internal List<FakeChunkHashKey> CreatedKeys { get; } = [];

    public IChunkHashKey ExpandKey(ReadOnlySpan<byte> masterKey, ReadOnlySpan<byte> context)
    {
        this.Expansions.Add((masterKey.ToArray(), Encoding.UTF8.GetString(context)));

        if (fail)
        {
            throw this.ExpansionFailure;
        }

        var key = new FakeChunkHashKey();
        this.CreatedKeys.Add(key);
        return key;
    }

    public void ComputeHash(ReadOnlySpan<byte> chunk, IChunkHashKey key, Span<byte> destination)
    {
        throw new NotSupportedException();
    }
}

/// <summary>
/// A chunk hash key that only records whether it was disposed of.
/// </summary>
internal sealed class FakeChunkHashKey : IChunkHashKey
{
    internal bool IsDisposed { get; private set; }

    public void Dispose()
    {
        this.IsDisposed = true;
    }
}
