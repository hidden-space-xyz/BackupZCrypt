using System.Security.Cryptography;
using System.Text;

using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.Test.Common;

/// <summary>
/// A chunk hash strategy that only expands keys, for tests of who owns a key schedule: it records the
/// master key and the context of every expansion, hands out keys that record their disposal, and can
/// be told to fail.
/// </summary>
/// <param name="fails">Whether every expansion throws.</param>
internal sealed class RecordingChunkHashStrategy(bool fails = false) : IChunkHashStrategy
{
    /// <summary>
    /// Gets every expansion that succeeded: a copy of the master key, the context, and the key handed out.
    /// </summary>
    public List<(byte[] MasterKey, string Context, RecordingChunkHashKey Key)> Expansions { get; } = [];

    /// <summary>
    /// Records the expansion and hands out a key that records its disposal, or throws when the
    /// strategy was told to fail.
    /// </summary>
    /// <param name="masterKey">The master key.</param>
    /// <param name="context">The context label.</param>
    /// <returns>The key.</returns>
    /// <exception cref="CryptographicException">The strategy was told to fail.</exception>
    public IChunkHashKey ExpandKey(ReadOnlySpan<byte> masterKey, ReadOnlySpan<byte> context)
    {
        if (fails)
        {
            throw new CryptographicException("injected failure");
        }

        RecordingChunkHashKey key = new();
        this.Expansions.Add(([.. masterKey], Encoding.UTF8.GetString(context), key));
        return key;
    }

    /// <summary>
    /// Not supported: the strategy only expands keys.
    /// </summary>
    /// <param name="chunk">The chunk.</param>
    /// <param name="key">The key.</param>
    /// <param name="destination">The destination.</param>
    /// <exception cref="NotSupportedException">Always.</exception>
    public void ComputeHash(ReadOnlySpan<byte> chunk, IChunkHashKey key, Span<byte> destination)
    {
        throw new NotSupportedException();
    }
}

