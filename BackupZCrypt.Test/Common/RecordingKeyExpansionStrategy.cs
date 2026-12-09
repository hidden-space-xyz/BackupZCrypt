using System.Security.Cryptography;
using System.Text;

using BackupZCrypt.Domain.Algorithms;

namespace BackupZCrypt.Test.Common;

/// <summary>
/// An encryption strategy that only expands keys, for tests of who owns a key schedule: it records
/// the master key and the context of every expansion, hands out keys that record their disposal,
/// and can be told to fail one expansion.
/// </summary>
/// <param name="failingExpansion">The zero-based expansion that throws, or <see langword="null"/> when none does.</param>
/// <param name="id">The cipher the strategy stands in for.</param>
internal sealed class RecordingKeyExpansionStrategy(
    int? failingExpansion = null,
    EncryptionAlgorithm id = EncryptionAlgorithm.Aegis256
) : IEncryptionAlgorithmStrategy
{
    /// <summary>
    /// Gets the cipher the strategy stands in for.
    /// </summary>
    public EncryptionAlgorithm Id => id;

    /// <summary>
    /// Gets every expansion that succeeded: a copy of the master key, the context, and the key handed out.
    /// </summary>
    public List<(byte[] MasterKey, string Context, RecordingEncryptionKey Key)> Expansions { get; } = [];

    /// <summary>
    /// Records the expansion and hands out a key that records its disposal, or throws when this is
    /// the expansion told to fail.
    /// </summary>
    /// <param name="masterKey">The master key.</param>
    /// <param name="context">The context label.</param>
    /// <returns>The key.</returns>
    /// <exception cref="CryptographicException">This is the expansion told to fail.</exception>
    public IEncryptionKey ExpandKey(ReadOnlySpan<byte> masterKey, ReadOnlySpan<byte> context)
    {
        if (this.Expansions.Count == failingExpansion)
        {
            throw new CryptographicException("injected failure");
        }

        RecordingEncryptionKey key = new(this.Id);
        this.Expansions.Add(([.. masterKey], Encoding.UTF8.GetString(context), key));
        return key;
    }

    /// <summary>
    /// Not supported: the strategy only expands keys.
    /// </summary>
    /// <param name="plaintext">The plaintext.</param>
    /// <param name="key">The key.</param>
    /// <param name="nonce">The nonce.</param>
    /// <param name="associatedData">The associated data.</param>
    /// <param name="destination">The destination.</param>
    /// <exception cref="NotSupportedException">Always.</exception>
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

    /// <summary>
    /// Not supported: the strategy only expands keys.
    /// </summary>
    /// <param name="ciphertext">The ciphertext.</param>
    /// <param name="key">The key.</param>
    /// <param name="nonce">The nonce.</param>
    /// <param name="associatedData">The associated data.</param>
    /// <param name="destination">The plaintext buffer.</param>
    /// <exception cref="NotSupportedException">Always.</exception>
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
