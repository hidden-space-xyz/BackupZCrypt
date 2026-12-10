using BackupZCrypt.Domain.Algorithms;

using MacAlgorithm = NSec.Cryptography.MacAlgorithm;
using NSecKeyDerivationAlgorithm = NSec.Cryptography.KeyDerivationAlgorithm;

namespace BackupZCrypt.Infrastructure.Algorithms.Hashing;

/// <summary>
/// Chunk hash strategy using keyed BLAKE2b with a 256-bit output (libsodium, through NSec). The key
/// is expanded with HKDF-SHA256 straight into libsodium-held memory and never exported, and the hash
/// is written straight into the caller's buffer.
/// </summary>
internal sealed class Blake2bChunkHashStrategy : IChunkHashStrategy
{
    /// <summary>
    /// Gets the NSec algorithm that computes the hash.
    /// </summary>
    private static MacAlgorithm Algorithm => MacAlgorithm.Blake2b_256;

    /// <summary>
    /// Expands the hash key from a master key with HKDF-Expand over SHA-256, writing it straight into
    /// memory libsodium allocates for a key that cannot be exported.
    /// </summary>
    /// <param name="masterKey">The pseudorandom key to expand, at least 32 bytes long.</param>
    /// <param name="context">The label binding the key to its purpose.</param>
    /// <returns>The key, owned and disposed of by the caller.</returns>
    /// <exception cref="ArgumentException"><paramref name="masterKey"/> is shorter than 32 bytes.</exception>
    public IChunkHashKey ExpandKey(ReadOnlySpan<byte> masterKey, ReadOnlySpan<byte> context)
    {
        return new NSecChunkHashKey(NSecKeyDerivationAlgorithm.HkdfSha256.ExpandKey(masterKey, context, Algorithm));
    }

    /// <summary>
    /// Computes the keyed BLAKE2b-256 hash of a chunk into <paramref name="destination"/>.
    /// </summary>
    /// <param name="chunk">The plaintext of the chunk.</param>
    /// <param name="key">The hash key, created by this strategy.</param>
    /// <param name="destination">The buffer that receives the hash, exactly 32 bytes long.</param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="destination"/> is not 32 bytes long, or <paramref name="key"/> was not created
    /// by this strategy.
    /// </exception>
    /// <exception cref="ObjectDisposedException"><paramref name="key"/> has been disposed of.</exception>
    public void ComputeHash(ReadOnlySpan<byte> chunk, IChunkHashKey key, Span<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (key is not NSecChunkHashKey nsecKey)
        {
            throw new ArgumentException("The key was not created for chunk hashing.", nameof(key));
        }

        if (destination.Length != Algorithm.MacSize)
        {
            throw new ArgumentException("The destination must be exactly as long as the hash.", nameof(destination));
        }

        Algorithm.Mac(nsecKey.Key, chunk, destination);
    }
}
